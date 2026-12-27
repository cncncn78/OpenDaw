using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUtau.Core.Util;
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
    /// The instrument library: one place that knows every instrument, can refresh
    /// after installing plug-ins and resolves the id stored on a track.
    ///
    /// Only the dedicated DAWNOU Instruments folder is scanned. Plug-ins are
    /// installed by the user into that folder (or copied there by the picker's
    /// Install button); system VST folders are never linked or reused.
    /// </summary>
    public class InstrumentManager : SingletonBase<InstrumentManager> {
        private readonly List<UInstrument> instruments = new List<UInstrument>();
        private readonly Dictionary<string, UInstrument> byId = new Dictionary<string, UInstrument>();
        private readonly List<string> scanErrors = new List<string>();

        public IReadOnlyList<UInstrument> Instruments => instruments;
        public IReadOnlyList<UInstrument> BuiltinInstruments => instruments.Where(i => i.SourceType == InstrumentSourceType.Builtin).ToList();
        public IReadOnlyList<UInstrument> PluginInstruments => instruments.Where(i => i.SourceType != InstrumentSourceType.Builtin).ToList();
        public IReadOnlyList<string> ScanErrors => scanErrors;
        public DateTime LastScanTime { get; private set; } = DateTime.MinValue;

        public InstrumentManager() {
            Refresh();
        }

        public const string DefaultInstrumentId = "builtin.velvet-ep";

        public UInstrument? Get(string? id) {
            if (string.IsNullOrEmpty(id)) {
                return null;
            }
            if (byId.TryGetValue(id, out var instrument)) {
                return instrument;
            }
            // Imported/older projects may reference a plugin by its display name
            // or a path-style id. Resolve by name as a last resort.
            return instruments.FirstOrDefault(i =>
                string.Equals(i.Name, id, StringComparison.OrdinalIgnoreCase));
        }

        public UInstrument? GetOrDefault(string? id) {
            return Get(id);
        }

        /// <summary>
        /// Dedicated Instruments folder first, then the standard system plug-in
        /// directories so locally installed instruments are picked up without a
        /// manual install step. Only directories that actually exist are scanned.
        /// </summary>
        public IEnumerable<string> Vst3SearchPaths {
            get {
                var paths = new List<string>();
                void Add(string? path) {
                    if (!string.IsNullOrWhiteSpace(path) && !paths.Contains(path, StringComparer.OrdinalIgnoreCase)) {
                        paths.Add(path);
                    }
                }
                Add(PathManager.Inst.InstrumentsVst3Path);
                Add(PathManager.Inst.InstrumentsPath);
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (OS.IsLinux()) {
                    Add("/usr/lib/vst3");
                    Add("/usr/local/lib/vst3");
                    Add("/usr/lib/lxvst");
                    Add(Path.Combine(home, ".vst3"));
                } else if (OS.IsMacOS()) {
                    Add("/Library/Audio/Plug-Ins/VST3");
                    Add(Path.Combine(home, "Library", "Audio", "Plug-Ins", "VST3"));
                } else if (OS.IsWindows()) {
                    string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    Add(Path.Combine(common, "VST3"));
                    Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files", "VST3"));
                }
                return paths;
            }
        }

        public IEnumerable<string> Vst2SearchPaths {
            get {
                var paths = new List<string>();
                void Add(string? path) {
                    if (!string.IsNullOrWhiteSpace(path) && !paths.Contains(path, StringComparer.OrdinalIgnoreCase)) {
                        paths.Add(path);
                    }
                }
                Add(PathManager.Inst.InstrumentsVst2Path);
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (OS.IsLinux()) {
                    Add(Path.Combine(home, ".vst"));
                    Add("/usr/lib/vst");
                    Add("/usr/local/lib/vst");
                } else if (OS.IsMacOS()) {
                    Add("/Library/Audio/Plug-Ins/VST");
                    Add(Path.Combine(home, "Library", "Audio", "Plug-Ins", "VST"));
                } else if (OS.IsWindows()) {
                    string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    Add(Path.Combine(common, "VST2"));
                    Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files", "VST2"));
                }
                return paths;
            }
        }

        /// <summary>Standard system SoundFont locations, after the dedicated Instruments folder.</summary>
        public IEnumerable<string> SoundFontSearchPaths {
            get {
                var paths = new List<string>();
                void Add(string? path) {
                    if (!string.IsNullOrWhiteSpace(path) && !paths.Contains(path, StringComparer.OrdinalIgnoreCase)) {
                        paths.Add(path);
                    }
                }
                Add(PathManager.Inst.InstrumentsSoundFontsPath);
                Add(PathManager.Inst.InstrumentsPath);
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (OS.IsLinux()) {
                    Add("/usr/share/sounds/sf2");
                    Add("/usr/share/soundfonts");
                    Add("/usr/local/share/sounds/sf2");
                    Add("/usr/local/share/soundfonts");
                    Add(Path.Combine(home, ".local", "share", "sounds", "sf2"));
                    Add(Path.Combine(home, ".local", "share", "soundfonts"));
                } else if (OS.IsMacOS()) {
                    Add("/Library/Audio/Sounds/Banks");
                    Add(Path.Combine(home, "Library", "Audio", "Sounds", "Banks"));
                } else if (OS.IsWindows()) {
                    string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    Add(Path.Combine(common, "SoundFonts"));
                    Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files", "SoundFonts"));
                }
                return paths;
            }
        }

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
            SoundFontBundleInspector.InvalidateCache();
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
            byId[instrument.Id] = instrument;
            instruments.Add(instrument);
        }

        private void ScanVst3() {
            var root = PathManager.Inst.InstrumentsPath;
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Vst3SearchPaths) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                bool insideInstruments = IsInsideInstruments(dir, root);
                try {
                    foreach (var path in Directory.EnumerateFileSystemEntries(dir, "*.vst3", SearchOption.TopDirectoryOnly)) {
                        string fullPath = System.IO.Path.GetFullPath(path);
                        string bundleName = System.IO.Path.GetFileName(fullPath.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
                        if (!insideInstruments && seenNames.Contains(bundleName)) {
                            // The same bundle is already installed in the dedicated Instruments folder.
                            continue;
                        }
                        string relative;
                        try {
                            relative = System.IO.Path.GetRelativePath(root, fullPath).Replace('\\', '/').ToLowerInvariant();
                        } catch (Exception) {
                            relative = fullPath.ToLowerInvariant();
                        }
                        if (!insideInstruments) {
                            relative = "system:" + fullPath.ToLowerInvariant();
                        }
                        var info = Vst3BundleInspector.Inspect(fullPath);
                        bool playable = string.IsNullOrEmpty(info.Error) && (!info.HasModuleInfo || info.IsInstrument);
                        string statusDetail = string.Empty;
                        string category;
                        string description;
                        if (!string.IsNullOrEmpty(info.Error)) {
                            category = "VST3 plug-in";
                            statusDetail = "unavailable";
                            description = $"VST3 bundle in the Instruments folder could not be prepared: {info.Error}";
                        } else if (info.HasModuleInfo && !info.IsInstrument) {
                            category = "VST3 Effect";
                            statusDetail = "not an instrument";
                            description = "This VST3 plug-in is an audio effect, not an instrument; instrument tracks can only host VST3 instruments.";
                        } else {
                            category = "VST3 Instrument";
                            description = "VST3 instrument installed in the DAWNOU Instruments folder and hosted in-process by DAWNOU. Notes, velocity and initial tuning are sent to the plug-in.";
                        }
                        if (insideInstruments) {
                            seenNames.Add(bundleName);
                        }
                        Add(new UInstrument {
                            Id = "vst3:" + relative,
                            Name = string.IsNullOrWhiteSpace(info.Name) ? System.IO.Path.GetFileNameWithoutExtension(fullPath) : info.Name,
                            Category = category,
                            SourceType = InstrumentSourceType.VST3,
                            IsPlayable = playable,
                            StatusDetail = statusDetail,
                            Description = description,
                            Author = string.IsNullOrWhiteSpace(info.Vendor) ? "Third-party" : info.Vendor,
                            Path = fullPath,
                        });
                    }
                } catch (Exception e) {
                    var message = $"VST3 scan failed in {dir}: {e.Message}";
                    scanErrors.Add(message);
                    Log.Warning(e, "VST3 scan failed in {Dir}", dir);
                }
            }
        }

        private void ScanVst2() {
            var root = PathManager.Inst.InstrumentsPath;
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Vst2SearchPaths) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                bool insideInstruments = IsInsideInstruments(dir, root);
                try {
                    foreach (var path in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)) {
                        string fileName = System.IO.Path.GetFileName(path);
                        if (!insideInstruments && seenNames.Contains(fileName)) {
                            continue;
                        }
                        var info = Vst2BundleInspector.Inspect(path);
                        if (!info.IsOk && string.IsNullOrWhiteSpace(info.Name)) {
                            continue;
                        }
                        bool playable = info.IsOk && info.IsInstrument;
                        string fullPath = System.IO.Path.GetFullPath(path);
                        string idSuffix = insideInstruments
                            ? System.IO.Path.GetRelativePath(root, fullPath).Replace('\\', '/').ToLowerInvariant()
                            : "system:" + fullPath.ToLowerInvariant();
                        if (insideInstruments) {
                            seenNames.Add(fileName);
                        }
                        Add(new UInstrument {
                            Id = "vst2:" + idSuffix,
                            Name = string.IsNullOrWhiteSpace(info.Name) ? System.IO.Path.GetFileNameWithoutExtension(path) : info.Name,
                            Category = info.IsInstrument ? "VST2 Instrument" : "VST2 plug-in",
                            SourceType = InstrumentSourceType.VST,
                            IsPlayable = playable,
                            StatusDetail = !info.IsOk ? "unavailable" : (!info.IsInstrument ? "not an instrument" : string.Empty),
                            Description = playable
                                ? "VST2 instrument installed in the DAWNOU Instruments/VST folder and hosted in-process. Notes and velocity are sent as MIDI events; DYN shapes the stereo output."
                                : (!info.IsOk
                                    ? $"VST2 module in Instruments/VST could not be prepared: {info.Error}"
                                    : "This VST2 plug-in is an audio effect, not an instrument; instrument tracks can only host VST2 instruments. A 64-bit VST2 DLL is required."),
                            Author = string.IsNullOrWhiteSpace(info.Vendor) ? "Third-party" : info.Vendor,
                            Path = path,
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
            var root = PathManager.Inst.InstrumentsPath;
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in SoundFontSearchPaths) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                bool insideInstruments = IsInsideInstruments(dir, root);
                try {
                    foreach (var path in Directory.EnumerateFiles(dir, "*.sf2", SearchOption.AllDirectories)) {
                        string fileName = System.IO.Path.GetFileName(path);
                        if (!insideInstruments && seenNames.Contains(fileName)) {
                            continue;
                        }
                        var name = System.IO.Path.GetFileNameWithoutExtension(path);
                        var info = SoundFontBundleInspector.Inspect(path);
                        bool playable = info.IsOk;
                        string fullPath = System.IO.Path.GetFullPath(path);
                        string idSuffix = insideInstruments
                            ? System.IO.Path.GetRelativePath(root, fullPath).Replace('\\', '/').ToLowerInvariant()
                            : "system:" + fullPath.ToLowerInvariant();
                        if (insideInstruments) {
                            seenNames.Add(fileName);
                        }
                        Add(new UInstrument {
                            Id = "sf2:" + idSuffix,
                            Name = name,
                            Category = "SoundFont",
                            SourceType = InstrumentSourceType.SoundFont,
                            IsPlayable = playable,
                            StatusDetail = playable ? string.Empty : "unavailable",
                            Description = playable
                                ? $"SoundFont bank ({info.PresetCount} presets) installed in the DAWNOU Instruments folder and synthesized in-process. Uses bank 0 / program 0; notes, velocity and the DYN curve are applied."
                                : $"SoundFont bank in Instruments/SoundFonts could not be prepared: {info.Error}",
                            Author = string.IsNullOrWhiteSpace(info.Author) ? "SoundFont" : info.Author,
                            Path = path,
                        });
                    }
                } catch (Exception e) {
                    var message = $"SoundFont scan failed in {dir}: {e.Message}";
                    scanErrors.Add(message);
                    Log.Warning(e, "SoundFont scan failed in {Dir}", dir);
                }
            }
        }

        private static bool IsInsideInstruments(string dir, string instrumentsRoot) {
            try {
                string fullDir = System.IO.Path.GetFullPath(dir).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
                string fullRoot = System.IO.Path.GetFullPath(instrumentsRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
                return fullDir.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)
                    || fullDir.StartsWith(fullRoot + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            } catch (Exception) {
                return false;
            }
        }

        /// <summary>Copies recognised instrument files inside a selected folder into the dedicated folders.</summary>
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
                        string dest = System.IO.Path.Combine(PathManager.Inst.InstrumentsVst3Path, fileName);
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

        /// <summary>Native DAWNOU instruments. Every parameter below is driven at render time.</summary>
        public static IEnumerable<UInstrument> CreateBuiltins() {
            yield return new UInstrument {
                Id = "builtin.velvet-ep",
                Name = "Velvet EP",
                Category = "Keys",
                Engine = InstrumentEngine.ElectricPiano,
                Description = "Warm two-operator electric piano with a sparkling tine. A dependable DAWNOU starter instrument.",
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
