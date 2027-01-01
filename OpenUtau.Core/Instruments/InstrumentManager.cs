using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using OpenUtau.Core.Util;
using Vst3HostSharp;
using System.Threading.Tasks;
using Serilog;

namespace OpenUtau.Core.Instruments {
    /// <summary>Outcome of copying user-supplied instrument files into the Instruments folder.</summary>
    public sealed class InstrumentInstallResult {
        public List<string> Vst3 { get; } = new List<string>();
        public List<string> Vst2 { get; } = new List<string>();
        public List<string> SoundFonts { get; } = new List<string>();
        public List<string> Skipped { get; } = new List<string>();
        public int Total => Vst3.Count + Vst2.Count + SoundFonts.Count;
    }

    /// <summary>
    /// The instrument library. Mirrors SingerManager's role for vocals: one place
    /// that knows every instrument, can refresh after a scan and resolves the id
    /// stored on a track.
    ///
    /// Built-in instruments are real synthesis engines. Plug-in entries are
    /// discovered from the regular VST3 / VST folders and carry their source type
    /// in the UI; audio hosting for third-party plug-ins is an optional bridge and
    /// is reported clearly instead of silently pretending to load one.
    /// </summary>
    public class InstrumentManager : SingletonBase<InstrumentManager> {
        public const string DefaultInstrumentId = "builtin.velvet-ep";

        private readonly List<UInstrument> instruments = new List<UInstrument>();
        private readonly Dictionary<string, UInstrument> byId = new Dictionary<string, UInstrument>();
        private readonly List<string> scanErrors = new List<string>();
        private readonly List<string> extraSystemRoots;
        private readonly bool scanSystemInstruments;
        private readonly bool includeStandardSystemRoots;

        public IReadOnlyList<UInstrument> Instruments => instruments;
        public IReadOnlyList<UInstrument> BuiltinInstruments => instruments.Where(i => i.SourceType == InstrumentSourceType.Builtin).ToList();
        public IReadOnlyList<UInstrument> PluginInstruments => instruments.Where(i => i.SourceType != InstrumentSourceType.Builtin).ToList();
        /// <summary>Instruments auto-detected in standard system folders (not copied into OpenDaw).</summary>
        public IReadOnlyList<UInstrument> SystemInstruments => instruments.Where(i => i.IsSystemDetected).ToList();
        public IReadOnlyList<string> ScanErrors => scanErrors;
        public DateTime LastScanTime { get; private set; } = DateTime.MinValue;

        public UInstrument Default => Get(DefaultInstrumentId) ?? instruments.First(i => i.IsPlayable);

        public InstrumentManager() : this(null, true, true) {
        }

        /// <summary>
        /// For tests/custom roots: scan the app's Instruments folder plus optional
        /// extra roots. Standard system folders can be disabled for isolation.
        /// </summary>
        public InstrumentManager(IEnumerable<string>? extraSystemRoots, bool scanSystemInstruments = true,
                bool includeStandardSystemRoots = true) {
            this.extraSystemRoots = (extraSystemRoots ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            this.scanSystemInstruments = scanSystemInstruments;
            this.includeStandardSystemRoots = includeStandardSystemRoots;
            Refresh();
        }

        public UInstrument? Get(string? id) {
            if (string.IsNullOrEmpty(id)) {
                return null;
            }
            return byId.TryGetValue(id, out var instrument) ? instrument : null;
        }

        public UInstrument GetOrDefault(string? id) {
            return Get(id) ?? Default;
        }

        /// <summary>Standard VST3 folders on this PC (64-bit locations; read-only detection).</summary>
        public static IEnumerable<string> StandardVst3Roots() {
            var roots = new List<string>();
            void Add(string? path) => AddRoot(roots, path);
            Add(Combine(Environment.SpecialFolder.CommonProgramFiles, "VST3"));
            Add(Combine(Environment.SpecialFolder.ApplicationData, "VST3"));
            Add(Combine(Environment.SpecialFolder.LocalApplicationData, "Programs", "Common", "VST3"));
            return roots;
        }

        /// <summary>Standard 64-bit VST2 folders on this PC (read-only detection).</summary>
        public static IEnumerable<string> StandardVst2Roots() {
            var roots = new List<string>();
            void Add(string? path) => AddRoot(roots, path);
            Add(Combine(Environment.SpecialFolder.CommonProgramFiles, "VST2"));
            Add(Combine(Environment.SpecialFolder.CommonProgramFiles, "VSTPlugins"));
            Add(Combine(Environment.SpecialFolder.CommonProgramFiles, "Steinberg", "VST2"));
            Add(Combine(Environment.SpecialFolder.CommonProgramFiles, "Steinberg", "VstPlugins"));
            Add(Combine(Environment.SpecialFolder.ProgramFiles, "VSTPlugins"));
            Add(Combine(Environment.SpecialFolder.ProgramFiles, "Steinberg", "VstPlugins"));
            Add(Combine(Environment.SpecialFolder.ProgramFiles, "Steinberg", "VSTPlugins"));
            Add(Combine(Environment.SpecialFolder.UserProfile, "VSTPlugins"));
            Add(Combine(Environment.SpecialFolder.ApplicationData, "VSTPlugins"));
            Add(Combine(Environment.SpecialFolder.LocalApplicationData, "Programs", "VSTPlugins"));
            return roots;
        }

        /// <summary>Standard SoundFont folders on this PC (read-only detection).</summary>
        public static IEnumerable<string> StandardSoundFontRoots() {
            var roots = new List<string>();
            void Add(string? path) => AddRoot(roots, path);
            Add(Combine(Environment.SpecialFolder.CommonProgramFiles, "SoundFonts"));
            Add(Combine(Environment.SpecialFolder.ProgramFiles, "SoundFonts"));
            Add(Combine(Environment.SpecialFolder.MyDocuments, "SoundFonts"));
            Add(Combine(Environment.SpecialFolder.CommonApplicationData, "SoundFonts"));
            Add(Combine(Environment.SpecialFolder.UserProfile, "Music", "SoundFonts"));
            Add(Combine(Environment.SpecialFolder.ApplicationData, "SoundFonts"));
            return roots;
        }

        private static string? Combine(Environment.SpecialFolder folder, params string[] parts) {
            string root = Environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(root)) {
                return null;
            }
            return Path.Combine(new[] { root }.Concat(parts).ToArray());
        }

        private static void AddRoot(List<string> roots, string? path) {
            if (!string.IsNullOrWhiteSpace(path) && !roots.Contains(path, StringComparer.OrdinalIgnoreCase)) {
                roots.Add(path);
            }
        }

        /// <summary>Extra directories from the constructor/tests and OPENDAW_SYSTEM_INSTRUMENT_ROOTS.</summary>
        private IEnumerable<string> ExtraSystemRoots() {
            if (!scanSystemInstruments) {
                yield break;
            }
            foreach (var root in extraSystemRoots) {
                yield return root;
            }
            string env = Environment.GetEnvironmentVariable("OPENDAW_SYSTEM_INSTRUMENT_ROOTS") ?? string.Empty;
            foreach (var raw in env.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
                string root = raw.Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(root)) {
                    yield return root;
                }
            }
        }

        private IEnumerable<string> SystemRoots(IEnumerable<string> standard) {
            if (!scanSystemInstruments) {
                return Array.Empty<string>();
            }
            var roots = new List<string>();
            if (includeStandardSystemRoots) {
                foreach (var root in standard) {
                    AddRoot(roots, root);
                }
            }
            foreach (var root in ExtraSystemRoots()) {
                AddRoot(roots, root);
            }
            return roots;
        }

        /// <summary>
        /// App-local Instruments folders are scanned first; then standard system
        /// VST3 / VST2 / SoundFont folders are auto-detected (read-only, no copy).
        /// </summary>
        public IEnumerable<string> Vst3SearchPaths {
            get {
                var paths = new List<string>();
                AddRoot(paths, PathManager.Inst.InstrumentsVst3Path);
                AddRoot(paths, PathManager.Inst.InstrumentsPath);
                foreach (var root in SystemRoots(StandardVst3Roots())) {
                    AddRoot(paths, root);
                }
                return paths;
            }
        }

        public IEnumerable<string> Vst2SearchPaths {
            get {
                var paths = new List<string>();
                AddRoot(paths, PathManager.Inst.InstrumentsVst2Path);
                foreach (var root in SystemRoots(StandardVst2Roots())) {
                    AddRoot(paths, root);
                }
                return paths;
            }
        }

        private static bool IsSystemPath(string fullPath) {
            string appRoot = Path.GetFullPath(PathManager.Inst.InstrumentsPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(fullPath);
            return !(full.Equals(appRoot, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(appRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }

        private static string SystemKey(string fullPath) => Path.GetFullPath(fullPath).Replace('\\', '/').ToLowerInvariant();

        public static void EnsureInstrumentFolders() {
            foreach (var dir in new[] {
                PathManager.Inst.InstrumentsPath,
                PathManager.Inst.InstrumentsVst3Path,
                PathManager.Inst.InstrumentsVst2Path,
                PathManager.Inst.InstrumentsSoundFontsPath,
            }) {
                try {
                    Directory.CreateDirectory(dir);
                } catch (Exception e) {
                    Log.Warning(e, "Could not create instruments folder {Dir}", dir);
                }
            }
        }

        /// <summary>Rebuilds the library. Call from the UI thread after installing plug-ins.</summary>
        public void Refresh() {
            instruments.Clear();
            byId.Clear();
            scanErrors.Clear();
            EnsureInstrumentFolders();
            foreach (var instrument in CreateBuiltins()) {
                Add(instrument);
            }
            ScanVst3();
            ScanVst2();
            ScanSoundFonts();
            // Built-ins first, then plug-ins grouped by format, then alphabetically.
            var ordered = instruments
                .OrderBy(i => i.SourceType == InstrumentSourceType.Builtin ? 0 : 1)
                .ThenBy(i => i.SourceType)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            instruments.Clear();
            instruments.AddRange(ordered);
            byId.Clear();
            foreach (var instrument in instruments) {
                byId[instrument.Id] = instrument;
            }
            LastScanTime = DateTime.Now;
        }

        private void Add(UInstrument instrument) {
            if (string.IsNullOrWhiteSpace(instrument.Id) || byId.ContainsKey(instrument.Id)) {
                return;
            }
            // The same file can be reachable through overlapping roots (or through
            // an app copy and a system folder); list each physical path once.
            if (!string.IsNullOrWhiteSpace(instrument.Path)
                && instruments.Any(i => string.Equals(i.Path, instrument.Path, StringComparison.OrdinalIgnoreCase))) {
                return;
            }
            byId[instrument.Id] = instrument;
            instruments.Add(instrument);
        }

        private sealed class Vst3AttributeResult {
            public bool IsInstrument { get; init; }
            public bool CanLoad { get; init; }
            public string Name { get; init; } = string.Empty;
            public string Vendor { get; init; } = string.Empty;
            public string Category { get; init; } = string.Empty;
            public string SubCategories { get; init; } = string.Empty;
            public string Error { get; init; } = string.Empty;
        }

        // Technical VST3 attribute probes (class category via the VST3 factory) for
        // bundles that ship no moduleinfo. Results are cached per path+stamp; probes
        // run in parallel and scanning waits at most ProbeTimeoutMs so a plug-in
        // that hangs while loading can never stall the instrument list.
        private const int Vst3ProbeTimeoutMs = 5000;
        private static readonly ConcurrentDictionary<string, Vst3AttributeResult> vst3AttributeCache =
            new ConcurrentDictionary<string, Vst3AttributeResult>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Task<Vst3AttributeResult>> vst3AttributeTasks =
            new ConcurrentDictionary<string, Task<Vst3AttributeResult>>(StringComparer.OrdinalIgnoreCase);

        private static string Vst3Stamp(string fullPath) {
            try {
                if (File.Exists(fullPath)) {
                    var fi = new FileInfo(fullPath);
                    return $"{fullPath}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
                }
                if (Directory.Exists(fullPath)) {
                    var di = new DirectoryInfo(fullPath);
                    return $"{fullPath}|{di.LastWriteTimeUtc.Ticks}";
                }
            } catch {
            }
            return fullPath;
        }

        private static Vst3AttributeResult ProbeVst3Attributes(string fullPath) {
            try {
                var info = new Vst3PluginInfo(fullPath);
                // PluginType is the VST3 factory class type: VstInstrument vs
                // VstEffect / VstUnknown / VstCrashedLoad. This is a technical
                // classification, not a name heuristic.
                bool instrument = info.PluginType == StructsAndEnums.VstType.VstInstrument;
                // A positively classified instrument must also report a loadable
                // factory and not be an Fx-only class.
                bool fxOnly = !string.IsNullOrEmpty(info.SubCategories)
                    && info.SubCategories.IndexOf("Fx", StringComparison.OrdinalIgnoreCase) >= 0
                    && info.SubCategories.IndexOf("Instrument", StringComparison.OrdinalIgnoreCase) < 0;
                return new Vst3AttributeResult {
                    IsInstrument = instrument && info.CanLoadVst && !fxOnly,
                    CanLoad = info.CanLoadVst,
                    Name = info.Name ?? string.Empty,
                    Vendor = info.Vendor ?? string.Empty,
                    Category = info.Category ?? string.Empty,
                    SubCategories = info.SubCategories ?? string.Empty,
                };
            } catch (Exception e) {
                return new Vst3AttributeResult { Error = e.Message };
            }
        }

        private void AddVst3Instrument(string fullPath, bool system, string relative, Vst3BundleInfo info,
                string? probeName = null, string? probeVendor = null) {
            string name = !string.IsNullOrWhiteSpace(info.Name)
                ? info.Name
                : (!string.IsNullOrWhiteSpace(probeName) ? probeName! : System.IO.Path.GetFileNameWithoutExtension(fullPath));
            string author = !string.IsNullOrWhiteSpace(info.Vendor) && info.Vendor != "Third-party"
                ? info.Vendor
                : (!string.IsNullOrWhiteSpace(probeVendor) ? probeVendor! : "Third-party");
            Add(new UInstrument {
                Id = system ? "vst3sys:" + SystemKey(fullPath) : "vst3:" + relative,
                IsSystemDetected = system,
                Name = name,
                Category = "VST3 Instrument",
                SourceType = InstrumentSourceType.VST3,
                IsPlayable = true,
                StatusDetail = string.Empty,
                Description = system
                    ? "VST3 instrument auto-detected on this PC (standard system VST3 folder) and hosted in-process. It stays in its original folder and is not copied into OpenDaw's Instruments folder. Notes, velocity, initial tuning and native parameters are sent to the plug-in."
                    : "VST3 instrument installed in the OpenDaw Instruments folder and hosted in-process by OpenDaw. Notes, velocity, initial tuning and native parameters are sent to the plug-in.",
                Author = author,
                Path = fullPath,
            });
        }

        /// <summary>
        /// Lists only real instrument sources. VST3 effects/unsupported classes are
        /// identified by moduleinfo Sub Categories when present, otherwise by a
        /// VST3 factory class probe (PluginType + Fx-only check, with a hard timeout);
        /// VST2 effects are identified by their category metadata. Effects, ARA-only
        /// helpers and unloadable modules are not added to the instrument picker.
        /// </summary>
        private void ScanVst3() {
            var root = PathManager.Inst.InstrumentsPath;
            var pending = new List<(string FullPath, bool System, string Relative, Vst3BundleInfo Info)>();
            foreach (var dir in Vst3SearchPaths) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                try {
                    foreach (var path in Directory.EnumerateFileSystemEntries(dir, "*.vst3", SearchOption.TopDirectoryOnly)) {
                        string fullPath = System.IO.Path.GetFullPath(path);
                        bool system = IsSystemPath(fullPath);
                        string relative;
                        try {
                            relative = System.IO.Path.GetRelativePath(root, fullPath).Replace('\\', '/').ToLowerInvariant();
                        } catch (Exception) {
                            relative = fullPath.ToLowerInvariant();
                        }
                        var info = Vst3BundleInspector.Inspect(fullPath);
                        if (!string.IsNullOrEmpty(info.Error)) {
                            string message = (system ? "VST3 system bundle " : "VST3 bundle ") + fullPath + ": " + info.Error;
                            scanErrors.Add(message);
                            Log.Warning("Skipping VST3 entry {Path}: {Error}", fullPath, info.Error);
                            continue;
                        }
                        if (info.HasModuleInfo) {
                            // moduleinfo Sub Categories are authoritative: only keep
                            // entries whose audio class is an Instrument/Synth.
                            if (!info.IsInstrument) {
                                continue;
                            }
                            AddVst3Instrument(fullPath, system, relative, info);
                        } else {
                            pending.Add((fullPath, system, relative, info));
                        }
                    }
                } catch (Exception e) {
                    var message = $"VST3 scan failed in {dir}: {e.Message}";
                    scanErrors.Add(message);
                    Log.Warning(e, "VST3 scan failed in {Dir}", dir);
                }
            }
            if (pending.Count == 0) {
                return;
            }
            // Probe bundles without moduleinfo in parallel, bounded by a timeout.
            var tasks = new Dictionary<string, Task<Vst3AttributeResult>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in pending) {
                string key = Vst3Stamp(item.FullPath);
                if (vst3AttributeCache.TryGetValue(key, out var cached)) {
                    tasks[item.FullPath] = Task.FromResult(cached);
                } else {
                    tasks[item.FullPath] = vst3AttributeTasks.GetOrAdd(key, k => Task.Run(() => {
                        var result = ProbeVst3Attributes(item.FullPath);
                        vst3AttributeCache[k] = result;
                        vst3AttributeTasks.TryRemove(k, out _);
                        return result;
                    }));
                }
            }
            try {
                Task.WhenAll(tasks.Values).Wait(Vst3ProbeTimeoutMs);
            } catch {
                // Probe exceptions are captured in the result; timeouts are skipped.
            }
            foreach (var item in pending) {
                if (!tasks.TryGetValue(item.FullPath, out var task) || !task.IsCompletedSuccessfully) {
                    Log.Warning("Skipping VST3 entry {Path}: attribute probe did not complete within {Ms} ms", item.FullPath, Vst3ProbeTimeoutMs);
                    continue;
                }
                var result = task.Result;
                if (!result.IsInstrument) {
                    continue;
                }
                AddVst3Instrument(item.FullPath, item.System, item.Relative, item.Info, result.Name, result.Vendor);
            }
        }

        private void ScanVst2() {
            foreach (var dir in Vst2SearchPaths) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                try {
                    foreach (var path in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)) {
                        string fullPath = System.IO.Path.GetFullPath(path);
                        bool system = IsSystemPath(fullPath);
                        var info = Vst2BundleInspector.Inspect(path);
                        if (!info.IsOk) {
                            string message = (system ? "VST2 system module " : "VST2 module ") + fullPath + ": " + info.Error;
                            scanErrors.Add(message);
                            Log.Warning("Skipping VST2 entry {Path}: {Error}", fullPath, info.Error);
                            continue;
                        }
                        if (!info.IsInstrument) {
                            // VST2 category metadata says effect/other: keep it out of
                            // the instrument picker entirely.
                            continue;
                        }
                        Add(new UInstrument {
                            Id = system
                                ? "vst2sys:" + SystemKey(fullPath)
                                : "vst2:" + System.IO.Path.GetRelativePath(PathManager.Inst.InstrumentsPath, path).Replace('\\', '/').ToLowerInvariant(),
                            IsSystemDetected = system,
                            Name = string.IsNullOrWhiteSpace(info.Name) ? System.IO.Path.GetFileNameWithoutExtension(path) : info.Name,
                            Category = "VST2 Instrument",
                            SourceType = InstrumentSourceType.VST,
                            IsPlayable = true,
                            StatusDetail = string.Empty,
                            Description = system
                                ? "VST2 instrument auto-detected on this PC (standard system VST folder) and hosted in-process. It stays in its original folder and is not copied into OpenDaw's Instruments folder. Notes, velocity and native parameters are sent; DYN shapes the stereo output."
                                : "VST2 instrument installed in the OpenDaw Instruments/VST folder and hosted in-process. Notes, velocity and native parameters are sent; DYN shapes the stereo output.",
                            Author = string.IsNullOrWhiteSpace(info.Vendor) ? "Third-party" : info.Vendor,
                            Path = fullPath,
                        });
                    }
                } catch (Exception e) {
                    var message = $"VST scan failed in {dir}: {e.Message}";
                    scanErrors.Add(message);
                    Log.Warning(e, "VST scan failed in {Dir}", dir);
                }
            }
        }

        private void ScanSoundFonts() {
            var dirs = new List<string>();
            AddRoot(dirs, PathManager.Inst.InstrumentsSoundFontsPath);
            AddRoot(dirs, PathManager.Inst.InstrumentsPath);
            foreach (var root in SystemRoots(StandardSoundFontRoots())) {
                AddRoot(dirs, root);
            }
            foreach (var dir in dirs) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                try {
                    foreach (var path in Directory.EnumerateFiles(dir, "*.sf2", SearchOption.TopDirectoryOnly)) {
                        string fullPath = System.IO.Path.GetFullPath(path);
                        bool system = IsSystemPath(fullPath);
                        var name = System.IO.Path.GetFileNameWithoutExtension(path);
                        var info = SoundFontBundleInspector.Inspect(path);
                        bool playable = info.IsOk;
                        Add(new UInstrument {
                            Id = system
                                ? "sf2sys:" + SystemKey(fullPath)
                                : "sf2:" + System.IO.Path.GetRelativePath(PathManager.Inst.InstrumentsPath, path).Replace('\\', '/').ToLowerInvariant(),
                            IsSystemDetected = system,
                            Name = name,
                            Category = "SoundFont",
                            SourceType = InstrumentSourceType.SoundFont,
                            IsPlayable = playable,
                            StatusDetail = playable ? string.Empty : "unavailable",
                            Description = playable
                                ? (system
                                    ? $"SoundFont bank ({info.PresetCount} presets) auto-detected on this PC and synthesized in-process. It stays in its original folder and is not copied into OpenDaw. Bank/patch presets are selectable; notes, velocity and the DYN curve are applied."
                                    : $"SoundFont bank ({info.PresetCount} presets) installed in the OpenDaw Instruments folder and synthesized in-process. Bank/patch presets are selectable; notes, velocity and the DYN curve are applied.")
                                : (system
                                    ? $"SoundFont bank auto-detected on this PC could not be prepared: {info.Error}"
                                    : $"SoundFont bank in Instruments/SoundFonts could not be prepared: {info.Error}"),
                            Author = string.IsNullOrWhiteSpace(info.Author) ? "SoundFont" : info.Author,
                            Path = fullPath,
                        });
                    }
                } catch (Exception e) {
                    var message = $"SoundFont scan failed in {dir}: {e.Message}";
                    scanErrors.Add(message);
                    Log.Warning(e, "SoundFont scan failed in {Dir}", dir);
                }
            }
        }

        /// <summary>
        /// Copies one VST3 bundle, or every .vst3 bundle inside a selected folder,
        /// into <c>Instruments/VST3</c>. This is the supported "install" step: the
        /// plug-in ends up inside OpenDaw's own data folder rather than being linked
        /// from another application or the system VST3 directory.
        /// </summary>
        public IReadOnlyList<string> InstallVst3(string sourcePath) {
            var installed = new List<string>();
            if (string.IsNullOrWhiteSpace(sourcePath) || !Directory.Exists(sourcePath)) {
                throw new DirectoryNotFoundException("Select a folder containing a .vst3 bundle.");
            }
            string source = System.IO.Path.GetFullPath(sourcePath);
            string destRoot = PathManager.Inst.InstrumentsVst3Path;
            Directory.CreateDirectory(destRoot);
            var bundles = new List<string>();
            if (source.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase)) {
                bundles.Add(source);
            } else {
                bundles.AddRange(Directory.EnumerateDirectories(source, "*.vst3", SearchOption.TopDirectoryOnly));
                if (bundles.Count == 0) {
                    bundles.AddRange(Directory.EnumerateFiles(source, "*.vst3", SearchOption.TopDirectoryOnly));
                }
            }
            if (bundles.Count == 0) {
                throw new InvalidOperationException("No .vst3 bundle found. Select the .vst3 folder itself or a folder that contains .vst3 bundles.");
            }
            foreach (var bundle in bundles) {
                string name = System.IO.Path.GetFileName(bundle.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
                string dest = System.IO.Path.Combine(destRoot, name);
                if (string.Equals(System.IO.Path.GetFullPath(dest), bundle, StringComparison.OrdinalIgnoreCase)) {
                    installed.Add(name);
                    continue;
                }
                if (Directory.Exists(dest)) {
                    Directory.Delete(dest, true);
                } else if (File.Exists(dest)) {
                    File.Delete(dest);
                }
                if (Directory.Exists(bundle)) {
                    CopyDirectory(bundle, dest);
                } else {
                    File.Copy(bundle, dest, true);
                }
                installed.Add(name);
            }
            Refresh();
            return installed;
        }

        /// <summary>
        /// Copies every recognised instrument file directly inside a selected folder
        /// into the dedicated folders:
        ///   *.vst3 bundles/files -> Instruments/VST3
        ///   VST2 *.dll modules    -> Instruments/VST (only modules that expose a VST2 entry)
        ///   *.sf2 banks           -> Instruments/SoundFonts
        /// Nothing is linked to the source folder or to a system plug-in directory.
        /// </summary>
        public InstrumentInstallResult InstallInstruments(string sourceFolder) {
            var result = new InstrumentInstallResult();
            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder)) {
                throw new DirectoryNotFoundException("Select a folder containing a VST3 bundle, a VST2 .dll or a .sf2 SoundFont.");
            }
            EnsureInstrumentFolders();
            string source = System.IO.Path.GetFullPath(sourceFolder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(source, "*", SearchOption.TopDirectoryOnly)) {
                string fileName = System.IO.Path.GetFileName(entry);
                string lower = fileName.ToLowerInvariant();
                if (lower.EndsWith(".vst3")) {
                    try {
                        string destRoot = PathManager.Inst.InstrumentsVst3Path;
                        string dest = System.IO.Path.Combine(destRoot, fileName);
                        if (!string.Equals(System.IO.Path.GetFullPath(dest), entry, StringComparison.OrdinalIgnoreCase)) {
                            if (Directory.Exists(dest)) {
                                Directory.Delete(dest, true);
                            } else if (File.Exists(dest)) {
                                File.Delete(dest);
                            }
                            if (Directory.Exists(entry)) {
                                CopyDirectory(entry, dest);
                            } else {
                                File.Copy(entry, dest, true);
                            }
                        }
                        result.Vst3.Add(fileName);
                    } catch (Exception e) {
                        result.Skipped.Add($"{fileName} ({e.Message})");
                    }
                } else if (lower.EndsWith(".dll") && File.Exists(entry)) {
                    try {
                        var info = Vst2BundleInspector.Inspect(entry);
                        if (!info.IsOk) {
                            result.Skipped.Add($"{fileName} (not a loadable 64-bit VST2 module: {info.Error})");
                            continue;
                        }
                        string dest = System.IO.Path.Combine(PathManager.Inst.InstrumentsVst2Path, fileName);
                        if (!string.Equals(System.IO.Path.GetFullPath(dest), entry, StringComparison.OrdinalIgnoreCase)) {
                            File.Copy(entry, dest, true);
                        }
                        result.Vst2.Add(info.Name);
                    } catch (Exception e) {
                        result.Skipped.Add($"{fileName} ({e.Message})");
                    }
                } else if (lower.EndsWith(".sf2") && File.Exists(entry)) {
                    try {
                        string dest = System.IO.Path.Combine(PathManager.Inst.InstrumentsSoundFontsPath, fileName);
                        if (!string.Equals(System.IO.Path.GetFullPath(dest), entry, StringComparison.OrdinalIgnoreCase)) {
                            File.Copy(entry, dest, true);
                        }
                        result.SoundFonts.Add(fileName);
                    } catch (Exception e) {
                        result.Skipped.Add($"{fileName} ({e.Message})");
                    }
                }
            }
            if (result.Total > 0) {
                Refresh();
            }
            return result;
        }

        private static void CopyDirectory(string source, string destination) {
            Directory.CreateDirectory(destination);
            foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories)) {
                Directory.CreateDirectory(System.IO.Path.Combine(destination, System.IO.Path.GetRelativePath(source, dir)));
            }
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)) {
                string target = System.IO.Path.Combine(destination, System.IO.Path.GetRelativePath(source, file));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
        }

        /// <summary>
        /// Native OpenDaw instruments. Every parameter below is driven at render
        /// time by notes, pitch curves, expression curves and the UTAU-style flag
        /// string on the instrument track.
        /// </summary>
        public static IEnumerable<UInstrument> CreateBuiltins() {
            yield return new UInstrument {
                Id = "builtin.velvet-ep",
                Name = "Velvet EP",
                Category = "Keys",
                Engine = InstrumentEngine.ElectricPiano,
                Description = "Warm two-operator electric piano with a sparkling tine. A dependable OpenDaw starter instrument.",
                DefaultFlags = "P86",
                Gain = 0.72f,
                AttackMs = 4f,
                DecayMs = 1100f,
                SustainLevel = 0.32f,
                ReleaseMs = 420f,
                CutoffHz = 5200f,
                FilterEnvAmount = 0.45f,
                FilterDecayMs = 420f,
                FmRatio = 1f,
                FmIndex = 1.9f,
                FmDecayMs = 760f,
                FmSecondRatio = 7f,
                FmSecondIndex = 0.32f,
                DetuneCents = 3f,
                NoiseLevel = 0.005f,
                Tags = new[] { "piano", "ep", "keys", "warm" },
            };
            yield return new UInstrument {
                Id = "builtin.nova-saw",
                Name = "Nova Saw",
                Category = "Lead",
                Engine = InstrumentEngine.Subtractive,
                Wave = InstrumentWave.Saw,
                Description = "Detuned saw lead with a round sub oscillator and a liquid low-pass filter.",
                DefaultFlags = "P86",
                Gain = 0.56f,
                AttackMs = 10f,
                DecayMs = 420f,
                SustainLevel = 0.74f,
                ReleaseMs = 240f,
                CutoffHz = 3200f,
                FilterEnvAmount = 0.7f,
                FilterDecayMs = 280f,
                DetuneCents = 9f,
                SubLevel = 0.32f,
                NoiseLevel = 0.012f,
                Brightness = 0.55f,
                Tags = new[] { "synth", "saw", "lead", "edm" },
            };
            yield return new UInstrument {
                Id = "builtin.neon-square",
                Name = "Neon Square",
                Category = "Synth",
                Engine = InstrumentEngine.Subtractive,
                Wave = InstrumentWave.Square,
                Description = "Hollow square-wave voice with a warm sub and a gently closing filter.",
                DefaultFlags = "P86",
                Gain = 0.5f,
                AttackMs = 5f,
                DecayMs = 300f,
                SustainLevel = 0.82f,
                ReleaseMs = 160f,
                CutoffHz = 2600f,
                FilterEnvAmount = 0.5f,
                FilterDecayMs = 220f,
                DetuneCents = 4f,
                SubLevel = 0.28f,
                NoiseLevel = 0.01f,
                Brightness = 0.45f,
                Tags = new[] { "synth", "square", "retro", "chip" },
            };
            yield return new UInstrument {
                Id = "builtin.glass-fm",
                Name = "Glass FM",
                Category = "Keys",
                Engine = InstrumentEngine.FM,
                Description = "Bright FM keyboard with a glassy attack and a soft, singing tail.",
                DefaultFlags = "P86",
                Gain = 0.6f,
                AttackMs = 3f,
                DecayMs = 800f,
                SustainLevel = 0.3f,
                ReleaseMs = 620f,
                CutoffHz = 8200f,
                FilterEnvAmount = 0.35f,
                FilterDecayMs = 500f,
                FmRatio = 2f,
                FmIndex = 2.8f,
                FmDecayMs = 520f,
                FmSecondRatio = 3f,
                FmSecondIndex = 0.75f,
                DetuneCents = 4f,
                NoiseLevel = 0.004f,
                Brightness = 0.65f,
                Tags = new[] { "fm", "keys", "glass", "bright" },
            };
            yield return new UInstrument {
                Id = "builtin.aurora-pad",
                Name = "Aurora Pad",
                Category = "Pad",
                Engine = InstrumentEngine.Pad,
                Wave = InstrumentWave.Saw,
                Description = "Slow, wide detuned pad for beds and chords. Move g/H or draw a DYN curve to shape its colour.",
                DefaultFlags = "P86",
                Gain = 0.4f,
                AttackMs = 420f,
                DecayMs = 800f,
                SustainLevel = 0.86f,
                ReleaseMs = 1200f,
                CutoffHz = 1500f,
                FilterEnvAmount = 0.32f,
                FilterDecayMs = 900f,
                DetuneCents = 13f,
                SubLevel = 0.12f,
                NoiseLevel = 0.055f,
                Chorus = 0.65f,
                Brightness = 0.35f,
                Tags = new[] { "pad", "ambient", "warm", "wide" },
            };
            yield return new UInstrument {
                Id = "builtin.nylon-pluck",
                Name = "Nylon Pluck",
                Category = "Pluck",
                Engine = InstrumentEngine.Pluck,
                Description = "Plucked string built from decaying partials with a soft plectrum noise transient.",
                DefaultFlags = "P86",
                Gain = 0.64f,
                AttackMs = 2f,
                DecayMs = 1400f,
                SustainLevel = 0.02f,
                ReleaseMs = 320f,
                CutoffHz = 4500f,
                FilterEnvAmount = 0.55f,
                FilterDecayMs = 180f,
                NoiseLevel = 0.09f,
                Brightness = 0.52f,
                Harmonics = new[] { 1f, 0.56f, 0.33f, 0.2f, 0.13f, 0.08f, 0.05f, 0.03f },
                PartialDecayMs = 900f,
                Tags = new[] { "pluck", "guitar", "harp", "acoustic" },
            };
            yield return new UInstrument {
                Id = "builtin.drawbar-organ",
                Name = "Drawbar Organ",
                Category = "Keys",
                Engine = InstrumentEngine.Additive,
                Description = "Additive drawbar organ: eight classic footages, instant attack and a short key-click.",
                DefaultFlags = "P86",
                Gain = 0.5f,
                AttackMs = 3f,
                DecayMs = 40f,
                SustainLevel = 0.96f,
                ReleaseMs = 85f,
                CutoffHz = 7500f,
                FilterEnvAmount = 0.2f,
                FilterDecayMs = 100f,
                NoiseLevel = 0.018f,
                Harmonics = new[] { 1f, 0.52f, 0.36f, 0.22f, 0.08f, 0.24f, 0f, 0.17f },
                PartialDecayMs = 0f,
                Brightness = 0.7f,
                Tags = new[] { "organ", "keys", "vintage", "gospel" },
            };
            yield return new UInstrument {
                Id = "builtin.sub-bass",
                Name = "Sub Bass",
                Category = "Bass",
                Engine = InstrumentEngine.Bass,
                Wave = InstrumentWave.Saw,
                Description = "Tight mono-style bass with a deep sine sub and an enveloped low-pass filter.",
                DefaultFlags = "P86",
                Gain = 0.7f,
                AttackMs = 5f,
                DecayMs = 280f,
                SustainLevel = 0.8f,
                ReleaseMs = 150f,
                CutoffHz = 520f,
                FilterEnvAmount = 0.85f,
                FilterDecayMs = 180f,
                DetuneCents = 2f,
                SubLevel = 0.52f,
                NoiseLevel = 0.008f,
                Brightness = 0.4f,
                Tags = new[] { "bass", "sub", "low", "edm" },
            };
            yield return new UInstrument {
                Id = "builtin.soft-strings",
                Name = "Soft Strings",
                Category = "Ensemble",
                Engine = InstrumentEngine.Pad,
                Wave = InstrumentWave.Saw,
                Description = "Warm string ensemble with a slow bow and airy top end.",
                DefaultFlags = "P86",
                Gain = 0.44f,
                AttackMs = 180f,
                DecayMs = 500f,
                SustainLevel = 0.9f,
                ReleaseMs = 700f,
                CutoffHz = 2400f,
                FilterEnvAmount = 0.28f,
                FilterDecayMs = 500f,
                DetuneCents = 15f,
                SubLevel = 0.1f,
                NoiseLevel = 0.075f,
                Chorus = 0.5f,
                Brightness = 0.38f,
                Tags = new[] { "strings", "ensemble", "pad", "cinematic" },
            };
            yield return new UInstrument {
                Id = "builtin.crystal-bell",
                Name = "Crystal Bell",
                Category = "Bell",
                Engine = InstrumentEngine.Bell,
                Description = "Inharmonic bell with a crystalline bloom and a long, gentle tail.",
                DefaultFlags = "P86",
                Gain = 0.54f,
                AttackMs = 2f,
                DecayMs = 2400f,
                SustainLevel = 0f,
                ReleaseMs = 1700f,
                CutoffHz = 9000f,
                FilterEnvAmount = 0.4f,
                FilterDecayMs = 1000f,
                DetuneCents = 5f,
                NoiseLevel = 0.003f,
                Harmonics = new[] { 1f, 0.54f, 0.33f, 0.22f, 0.16f, 0.11f, 0.08f, 0.05f },
                PartialDecayMs = 1500f,
                Brightness = 0.72f,
                Tags = new[] { "bell", "chime", "keys", "bright" },
            };
        }
    }
}

