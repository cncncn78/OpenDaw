using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using OpenUtau.Core.Instruments;
using Vst3HostSharp;

namespace OpenUtau.Core.Effects {
    public enum EffectSource {
        Builtin,
        Vst3,
        Vst2,
    }

    /// <summary>A selectable effect: built-in OpenDaw DSP or a hosted VST3/VST2 effect.</summary>
    public sealed class EffectInfo {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Author { get; init; } = string.Empty;
        public EffectSource Source { get; init; }
        public string Path { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public bool IsSystemDetected { get; init; }
        public string DisplayName => $"{Name}  ·  {Category}";
    }

    /// <summary>
    /// Effect registry: the three built-in OpenDaw effects (EQ, compressor, reverb)
    /// plus VST3/VST2 effects found in the same instrument/system folders. The
    /// instrument picker remains instrument-only; effects are listed here instead.
    ///
    /// VST scanning is asynchronous and never runs on the UI thread: probing or
    /// loading third-party VSTs in-process can be slow, show hidden dialogs or
    /// crash the probe, and doing it synchronously while opening the Effect Track
    /// dialog froze/crashed the app. The built-in effects are always available
    /// immediately; VST effects are appended when the background scan finishes.
    /// </summary>
    public class EffectManager {
        public const string BuiltinEqId = "builtin.fx.eq";
        public const string BuiltinCompId = "builtin.fx.comp";
        public const string BuiltinReverbId = "builtin.fx.reverb";

        public static EffectManager Inst { get; } = new EffectManager();

        private readonly List<EffectInfo> effects = new List<EffectInfo>();
        private readonly object gate = new object();
        private Task? scanTask;
        private bool scanStarted;
        private static readonly ConcurrentDictionary<string, EffectInfo?> vst3ProbeCache =
            new ConcurrentDictionary<string, EffectInfo?>(StringComparer.OrdinalIgnoreCase);
        private const int ProbeTimeoutMs = 1500;

        /// <summary>Raised on a background thread when the asynchronous VST scan finishes.</summary>
        public event Action? Changed;

        public IReadOnlyList<EffectInfo> Effects {
            get {
                StartScan();
                lock (gate) {
                    return effects.ToList();
                }
            }
        }

        public bool IsScanComplete {
            get {
                lock (gate) {
                    return scanTask == null || scanTask.IsCompleted;
                }
            }
        }

        private EffectManager() {
            effects.Add(new EffectInfo {
                Id = BuiltinEqId,
                Name = "Built-in EQ",
                Author = "OpenDaw",
                Source = EffectSource.Builtin,
                Category = "Built-in Effect",
            });
            effects.Add(new EffectInfo {
                Id = BuiltinCompId,
                Name = "Built-in Compressor",
                Author = "OpenDaw",
                Source = EffectSource.Builtin,
                Category = "Built-in Effect",
            });
            effects.Add(new EffectInfo {
                Id = BuiltinReverbId,
                Name = "Built-in Reverb",
                Author = "OpenDaw",
                Source = EffectSource.Builtin,
                Category = "Built-in Effect",
            });
        }

        /// <summary>Starts the background VST effect scan once; safe to call repeatedly from any thread.</summary>
        public void StartScan() {
            lock (gate) {
                if (scanStarted) {
                    return;
                }
                scanStarted = true;
                scanTask = Task.Run(() => {
                    try {
                        ScanVst3();
                        ScanVst2();
                    } catch (Exception e) {
                        Serilog.Log.Warning(e, "Effect scan failed");
                    } finally {
                        try {
                            Changed?.Invoke();
                        } catch {
                        }
                    }
                });
            }
        }

        /// <summary>Re-scans VST effects in the background (built-ins stay available).</summary>
        public void Refresh() {
            lock (gate) {
                vst3ProbeCache.Clear();
                effects.RemoveAll(e => e.Source != EffectSource.Builtin);
                scanStarted = false;
                scanTask = null;
            }
            StartScan();
        }

        public EffectInfo? Get(string id) {
            if (string.IsNullOrWhiteSpace(id)) {
                return null;
            }
            if (id.StartsWith("builtin.", StringComparison.Ordinal)) {
                lock (gate) {
                    return effects.FirstOrDefault(e => e.Id == id);
                }
            }
            StartScan();
            EffectInfo? found;
            lock (gate) {
                found = effects.FirstOrDefault(e => e.Id == id);
            }
            if (found != null) {
                return found;
            }
            // Saved projects with a VST effect id may be opened before the background
            // scan has finished; wait briefly (never on the UI thread during dialog
            // creation, which only reads Effects and subscribes to Changed).
            Task? task;
            lock (gate) {
                task = scanTask;
            }
            try {
                task?.Wait(6000);
            } catch {
            }
            lock (gate) {
                return effects.FirstOrDefault(e => e.Id == id);
            }
        }

        private void AddEffect(EffectInfo effect) {
            lock (gate) {
                effects.Add(effect);
            }
        }

        private static string HashKey(string path) {
            using var sha = SHA1.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
            return Convert.ToHexString(bytes, 0, 6).ToLowerInvariant();
        }

        private static IEnumerable<string> EnumeratePlugins(string dir, string pattern, bool directories) {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) {
                yield break;
            }
            if (directories) {
                IEnumerable<string> entries;
                try {
                    entries = Directory.GetDirectories(dir, pattern, SearchOption.TopDirectoryOnly);
                } catch {
                    yield break;
                }
                foreach (var e in entries) {
                    yield return e;
                }
            } else {
                IEnumerable<string> entries;
                try {
                    entries = Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly);
                } catch {
                    yield break;
                }
                foreach (var e in entries) {
                    yield return e;
                }
            }
        }

        private void ScanVst3() {
            var manager = InstrumentManager.Inst;
            foreach (var root in manager.Vst3SearchPaths) {
                bool system = !string.Equals(root, PathManager.Inst.InstrumentsVst3Path, StringComparison.OrdinalIgnoreCase);
                foreach (var bundle in EnumeratePlugins(root, "*.vst3", directories: true)) {
                    string full = bundle;
                    var info = Vst3BundleInspector.Inspect(full);
                    if (!string.IsNullOrEmpty(info.Error) && string.IsNullOrEmpty(info.InnerPath)) {
                        continue;
                    }
                    if (info.HasModuleInfo) {
                        // Effects are Fx classes; instruments/ARA-only are excluded.
                        if (info.IsEffect && !info.IsInstrument) {
                            AddVst3Effect(full, info, system);
                        }
                        continue;
                    }
                    // No moduleinfo: probe the factory class in a background task with
                    // a hard timeout. Probe failures/crashes stay inside the probe
                    // process and never block the UI thread.
                    EffectInfo? probed = ProbeVst3Effect(full, info, system);
                    if (probed != null) {
                        AddEffect(probed);
                    }
                }
            }
        }

        private EffectInfo? ProbeVst3Effect(string full, Vst3BundleInfo info, bool system) {
            if (vst3ProbeCache.TryGetValue(full, out var cached)) {
                return cached;
            }
            EffectInfo? result = null;
            try {
                var task = Task.Run(() => {
                    try {
                        var probe = new Vst3PluginInfo(full);
                        bool isEffect = probe.PluginType == StructsAndEnums.VstType.VstEffect;
                        bool fxOnly = !string.IsNullOrEmpty(probe.SubCategories)
                            && probe.SubCategories.IndexOf("Fx", StringComparison.OrdinalIgnoreCase) >= 0
                            && probe.SubCategories.IndexOf("Instrument", StringComparison.OrdinalIgnoreCase) < 0;
                        if (!isEffect || !probe.CanLoadVst || !fxOnly) {
                            return null;
                        }
                        string name = !string.IsNullOrWhiteSpace(info.Name) && info.Name != Path.GetFileNameWithoutExtension(full)
                            ? info.Name
                            : (!string.IsNullOrWhiteSpace(probe.Name) ? probe.Name! : Path.GetFileNameWithoutExtension(full));
                        return new EffectInfo {
                            Id = (system ? "vst3fx:sys:" : "vst3fx:") + HashKey(full),
                            Name = name,
                            Author = !string.IsNullOrWhiteSpace(probe.Vendor) ? probe.Vendor! : "Third-party",
                            Source = EffectSource.Vst3,
                            Path = full,
                            Category = system ? "VST3 Effect (system)" : "VST3 Effect",
                            IsSystemDetected = system,
                        };
                    } catch {
                        return null;
                    }
                });
                if (task.Wait(ProbeTimeoutMs)) {
                    result = task.Result;
                }
            } catch {
                result = null;
            }
            vst3ProbeCache[full] = result;
            return result;
        }

        private void AddVst3Effect(string full, Vst3BundleInfo info, bool system) {
            AddEffect(new EffectInfo {
                Id = (system ? "vst3fx:sys:" : "vst3fx:") + HashKey(full),
                Name = !string.IsNullOrWhiteSpace(info.Name) ? info.Name : Path.GetFileNameWithoutExtension(full),
                Author = !string.IsNullOrWhiteSpace(info.Vendor) && info.Vendor != "Third-party" ? info.Vendor : "Third-party",
                Source = EffectSource.Vst3,
                Path = full,
                Category = system ? "VST3 Effect (system)" : "VST3 Effect",
                IsSystemDetected = system,
            });
        }

        private void ScanVst2() {
            var manager = InstrumentManager.Inst;
            foreach (var root in manager.Vst2SearchPaths) {
                bool system = !string.Equals(root, PathManager.Inst.InstrumentsVst2Path, StringComparison.OrdinalIgnoreCase);
                foreach (var dll in EnumeratePlugins(root, "*.dll", directories: false)) {
                    try {
                        var info = Vst2BundleInspector.Inspect(dll);
                        if (!info.IsOk || info.IsInstrument) {
                            continue;
                        }
                        AddEffect(new EffectInfo {
                            Id = (system ? "vst2fx:sys:" : "vst2fx:") + HashKey(dll),
                            Name = !string.IsNullOrWhiteSpace(info.Name) ? info.Name : Path.GetFileNameWithoutExtension(dll),
                            Author = "Third-party",
                            Source = EffectSource.Vst2,
                            Path = dll,
                            Category = system ? "VST2 Effect (system)" : "VST2 Effect",
                            IsSystemDetected = system,
                        });
                    } catch {
                        // ignore unreadable plug-ins
                    }
                }
            }
        }
    }
}
