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
    /// Scanning is lazy (first UI use or when an effect track needs a non-builtin id),
    /// so normal instrument playback never pays for effect probing.
    /// </summary>
    public class EffectManager {
        public const string BuiltinEqId = "builtin.fx.eq";
        public const string BuiltinCompId = "builtin.fx.comp";
        public const string BuiltinReverbId = "builtin.fx.reverb";

        public static EffectManager Inst { get; } = new EffectManager();

        private readonly List<EffectInfo> effects = new List<EffectInfo>();
        private bool scanned;
        private readonly object scanLock = new object();
        private static readonly ConcurrentDictionary<string, EffectInfo?> vst3ProbeCache =
            new ConcurrentDictionary<string, EffectInfo?>(StringComparer.OrdinalIgnoreCase);
        private const int ProbeTimeoutMs = 1500;

        public IReadOnlyList<EffectInfo> Effects {
            get {
                EnsureScanned();
                return effects;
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

        public void Refresh() {
            lock (scanLock) {
                scanned = false;
                vst3ProbeCache.Clear();
            }
        }

        private void EnsureScanned() {
            if (scanned) {
                return;
            }
            lock (scanLock) {
                if (scanned) {
                    return;
                }
                scanned = true;
                try {
                    ScanVst3();
                    ScanVst2();
                } catch (Exception e) {
                    Serilog.Log.Warning(e, "Effect scan failed");
                }
            }
        }

        public EffectInfo? Get(string id) {
            if (string.IsNullOrWhiteSpace(id)) {
                return null;
            }
            if (id.StartsWith("builtin.", StringComparison.Ordinal)) {
                return effects.FirstOrDefault(e => e.Id == id);
            }
            EnsureScanned();
            return effects.FirstOrDefault(e => e.Id == id);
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
                    // No moduleinfo: probe the factory class in the background with a
                    // hard timeout, exactly like the instrument scan.
                    EffectInfo? probed = ProbeVst3Effect(full, info, system);
                    if (probed != null) {
                        effects.Add(probed);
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
            effects.Add(new EffectInfo {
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
                        effects.Add(new EffectInfo {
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
