using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenUtau.Classic;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using Serilog;

namespace OpenUtau.Core.Format {
    public class Ustx {
        public static readonly Version kUstxVersion = new Version(0, 10);

        public const string DYN = "dyn";
        public const string PITD = "pitd";
        public const string CLR = "clr";
        public const string ENG = "eng";
        public const string VEL = "vel";
        public const string VOL = "vol";
        public const string ATK = "atk";
        public const string DEC = "dec";
        public const string GEN = "gen";
        public const string GENC = "genc";
        public const string BRE = "bre";
        public const string BREC = "brec";
        public const string LPF = "lpf";
        public const string NORM = "norm";
        public const string MOD = "mod";
        public const string MODP = "mod+";
        public const string ALT = "alt";
        public const string DIR = "dir";
        public const string SHFT = "shft";
        public const string SHFC = "shfc";
        public const string TENC = "tenc";
        public const string VOIC = "voic";
        public const string CLRY = "clry";
        public const string XSY = "xsy";
        public const string GRWC = "grwc";
        public const string RPIT = "rpit";
        public const string PITO = "pito";

        public static readonly string[] required = { DYN, PITD, CLR, ENG, VEL, VOL, ATK, DEC };

        public static void AddDefaultExpressions(UProject project) {
            project.RegisterExpression(new UExpressionDescriptor("dynamics (curve)", DYN, -240, 120, 0) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("pitch deviation (curve)", PITD, -1200, 1200, 0) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("voice color", CLR, false, new string[0]));
            project.RegisterExpression(new UExpressionDescriptor("resampler engine", ENG, false, new string[] { "", WorldlineResampler.name }));
            project.RegisterExpression(new UExpressionDescriptor("velocity", VEL, 0, 200, 100));
            project.RegisterExpression(new UExpressionDescriptor("volume", VOL, 0, 200, 100));
            project.RegisterExpression(new UExpressionDescriptor("attack", ATK, 0, 200, 100));
            project.RegisterExpression(new UExpressionDescriptor("decay", DEC, 0, 100, 0));
            project.RegisterExpression(new UExpressionDescriptor("gender", GEN, -100, 100, 0, "g"));
            project.RegisterExpression(new UExpressionDescriptor("gender (curve)", GENC, -100, 100, 0) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("breath", BRE, 0, 100, 0, "B"));
            project.RegisterExpression(new UExpressionDescriptor("breathiness (curve)", BREC, -100, 100, 0) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("lowpass", LPF, 0, 100, 0, "H"));
            project.RegisterExpression(new UExpressionDescriptor("normalize", NORM, 0, 100, 86, "P"));
            project.RegisterExpression(new UExpressionDescriptor("modulation", MOD, 0, 100, 0));
            project.RegisterExpression(new UExpressionDescriptor("modulation plus", MODP, 0, 100, 0));
            project.RegisterExpression(new UExpressionDescriptor("alternate", ALT, 0, 16, 0));
            project.RegisterExpression(new UExpressionDescriptor("direct", DIR, false, new string[] { "off", "on" }));
            project.RegisterExpression(new UExpressionDescriptor("tone shift", SHFT, -36, 36, 0));
            project.RegisterExpression(new UExpressionDescriptor("tone shift (curve)", SHFC, -1200, 1200, 0) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("tension (curve)", TENC, -100, 100, 0) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("voicing (curve)", VOIC, 0, 100, 100) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("voice color y", CLRY, false, new string[0]));
            project.RegisterExpression(new UExpressionDescriptor("cross synthesis (curve)", XSY, 0, 100, 0) { type = UExpressionType.Curve });
            project.RegisterExpression(new UExpressionDescriptor("growl (curve)", GRWC, 0, 100, 0) { type = UExpressionType.Curve });
            // Absolute pitches in cents, for expression graphs: the pitch the DiffSinger pitch model rendered, and
            // the user's own pitch override.
            project.RegisterExpression(new UExpressionDescriptor("rendered pitch (masked curve)", RPIT, 2400, 10800, 6000) { type = UExpressionType.MaskedCurve });
            project.RegisterExpression(new UExpressionDescriptor("pitch override (masked curve)", PITO, 2400, 10800, 6000) { type = UExpressionType.MaskedCurve });

            string message = string.Empty;
            if (ValidateExpression(project, "g", GEN)) {
                message += $"\ng flag -> gender";
            }
            if (ValidateExpression(project, "B", BRE)) {
                message += $"\nB flag -> {BRE}";
            }
            if (ValidateExpression(project, "H", LPF)) {
                message += $"\nH flag-> {LPF}";
            }
            if (ValidateExpression(project, "P", NORM)) {
                message += $"\nP flag-> normalize";
            }
            if (message != string.Empty) {
                var e = new MessageCustomizableException("Expressions have been merged due to duplicate flags", $"<translate:errors.expression.marge>:{message}", new Exception(), false);
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
            }
        }
        private static bool ValidateExpression(UProject project, string flag, string abbr) {
            if (project.expressions.Any(e => e.Value.flag == flag && e.Value.abbr != abbr)) {
                var oldExp = project.expressions.First(e => e.Value.flag == flag && e.Value.abbr != abbr);
                project.MargeExpression(oldExp.Value.abbr, abbr);
                return true;
            }
            return false;
        }

        public static UProject Create() {
            UProject project = new UProject() { Saved = false };
            AddDefaultExpressions(project);
            // New projects start empty: audio, vocal, instrument and effect
            // tracks are all created manually from the track adder.
            project.tracks.Clear();
            return project;
        }

        /// <summary>
        /// Saves the project. Returns false when the write failed (the error has
        /// already been reported). Project.FilePath is only updated after a
        /// successful write, so a failed Save As does not leave the document
        /// pointing at a file that was never written.
        /// </summary>
        public static bool Save(string filePath, UProject project) {
            string text = string.Empty;
            try {
                project.ustxVersion = kUstxVersion;
                project.BeforeSave();
                text = Yaml.DefaultSerializer.Serialize(project);
                try {
                    File.WriteAllText(filePath, text, Encoding.UTF8);
                } catch (UnauthorizedAccessException) when (TryElevatedSave(filePath, text)) {
                    // The process is running with a restricted/low-integrity token
                    // (sandboxed session, Controlled Folder Access, etc.), so Windows
                    // denied the direct write. The file was copied to the target by
                    // the elevated helper; treat the save as successful.
                    Log.Information($"Saved via elevated helper: {filePath}");
                }
                project.FilePath = filePath;
                project.Saved = true;
                project.AfterSave();
                Preferences.Default.RecoveryPath = string.Empty;
                Preferences.Save();
                DocManager.Inst.Recovered = false;
                return true;
            } catch (Exception ex) {
                Log.Error(ex, $"Failed to save project: {filePath}");
                // The target folder may be blocked by Windows Security (Controlled
                // folder access / ransomware protection) or by permissions. Never
                // lose the work: drop a recovery copy in the app's Backups folder.
                string? recoveryPath = TrySaveRecoveryCopy(project, filePath);
                string message = $"<translate:errors.failed.save>: {filePath}\n<translate:errors.failed.save.hint>";
                if (recoveryPath != null) {
                    message += $"\n<translate:errors.failed.save.copy>: {recoveryPath}";
                }
                var e = new MessageCustomizableException($"Failed to save ustx: {filePath}", message, ex);
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
                return false;
            }
        }

        /// <summary>
        /// Writes the already-serialized project through an elevated instance of
        /// the app (Windows UAC "runas") when the current low-integrity/sandboxed
        /// process is denied direct access to the user's chosen folder (e.g. a C:
        /// drive folder). The temp file lives in the app's Backups folder (always
        /// writable by this process); the elevated helper only copies it to the
        /// target and exits. Returns true only when the target exists afterwards.
        /// </summary>
        public static bool TryElevatedSave(string filePath, string text) {
            try {
                if (!OperatingSystem.IsWindows()) {
                    return false;
                }
                string? exe = Environment.GetEnvironmentVariable("OPENDAW_ELEVATED_SAVE_HELPER");
                if (string.IsNullOrWhiteSpace(exe)) {
                    exe = Environment.ProcessPath;
                }
                if (string.IsNullOrWhiteSpace(exe)) {
                    return false;
                }
                Directory.CreateDirectory(PathManager.Inst.BackupsPath);
                string temp = Path.Combine(PathManager.Inst.BackupsPath, $".elevated-save-{Guid.NewGuid():N}.tmp");
                File.WriteAllText(temp, text, Encoding.UTF8);
                try {
                    var psi = new System.Diagnostics.ProcessStartInfo {
                        FileName = exe,
                        Arguments = $"--elevated-save \"{temp}\" \"{filePath}\"",
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                    };
                    using var process = System.Diagnostics.Process.Start(psi);
                    if (process == null) {
                        return false;
                    }
                    bool exited = process.WaitForExit(180000);
                    if (!exited) {
                        try {
                            process.Kill();
                        } catch {
                        }
                        Log.Warning($"Elevated save helper timed out for {filePath}");
                        return false;
                    }
                    bool ok = process.ExitCode == 0 && File.Exists(filePath);
                    if (!ok) {
                        Log.Warning($"Elevated save helper failed for {filePath} (exit {process.ExitCode}).");
                    }
                    return ok;
                } finally {
                    try {
                        if (File.Exists(temp)) {
                            File.Delete(temp);
                        }
                    } catch {
                    }
                }
            } catch (Exception e) {
                // Includes the user cancelling the UAC prompt.
                Log.Warning(e, $"Elevated save was not possible for {filePath}");
                return false;
            }
        }

        /// <summary>
        /// Saves a copy into the app's own Backups folder after a failed Save, so
        /// the document is recoverable even when the target folder denies writes.
        /// </summary>
        private static string? TrySaveRecoveryCopy(UProject project, string filePath) {
            try {
                Directory.CreateDirectory(PathManager.Inst.BackupsPath);
                string ext = Path.GetExtension(filePath);
                if (!ext.Equals(".odpx", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".odp", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".ustx", StringComparison.OrdinalIgnoreCase)) {
                    ext = ".odpx";
                }
                string name = Path.GetFileNameWithoutExtension(filePath);
                if (string.IsNullOrWhiteSpace(name)) {
                    name = "project";
                }
                foreach (char c in Path.GetInvalidFileNameChars()) {
                    name = name.Replace(c, '_');
                }
                string backup = Path.Combine(PathManager.Inst.BackupsPath,
                    $"{name}-unsaved-{DateTime.Now:yyyyMMdd-HHmmss}{ext}");
                return AutoSave(backup, project) ? backup : null;
            } catch (Exception ex) {
                Log.Error(ex, "Failed to write a recovery copy after a failed save.");
                return null;
            }
        }

        /// <summary>
        /// Save a copy for original OpenUtau: only Vocal and Audio tracks are kept;
        /// Instrument tracks (and their parts) are dropped and track numbers are
        /// reindexed. Vocal track settings (singer, phonemizer, renderer settings,
        /// name/color/volume/pan, track expressions, expression graph) and vocal
        /// parts/notes/curves are preserved. The current project is not modified.
        /// The YAML schema stays the normal USTX one; OpenUtau ignores OpenDaw's
        /// extra track fields.
        /// </summary>
        public static bool SaveOpenUtauCompatible(string filePath, UProject project) {
            try {
                var clone = BuildOpenUtauCompatible(project);
                return Save(filePath, clone);
            } catch (Exception ex) {
                Log.Error(ex, $"Failed to export OpenUtau project: {filePath}");
                var e = new MessageCustomizableException($"Failed to export OpenUtau project: {filePath}",
                    $"<translate:errors.failed.save>: {filePath}", ex);
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
                return false;
            }
        }

        private static UProject BuildOpenUtauCompatible(UProject source) {
            // Clone through the same YAML serializer used for saving, without
            // changing the source project's file path/saved state.
            source.BeforeSave();
            UProject clone;
            try {
                clone = Yaml.DefaultDeserializer.Deserialize<UProject>(Yaml.DefaultSerializer.Serialize(source));
            } finally {
                source.AfterSave();
            }
            clone.AfterLoad();

            var trackMap = new int[clone.tracks.Count];
            var keptTracks = new List<UTrack>();
            for (int i = 0; i < clone.tracks.Count; ++i) {
                var track = clone.tracks[i];
                if (track.TrackType == UTrackType.Instrument) {
                    trackMap[i] = -1;
                    continue;
                }
                // AfterLoad turns an unresolved singer id into USinger.CreateMissing
                // (whose Id is null); keep the original singer object so the export
                // writes the same "singer:" id as the source project.
                track.Singer = source.tracks[i].Singer;
                trackMap[i] = keptTracks.Count;
                track.TrackNo = trackMap[i];
                keptTracks.Add(track);
            }
            clone.tracks = keptTracks;

            var keptParts = new List<UPart>();
            foreach (var part in clone.parts) {
                if (part.trackNo >= 0 && part.trackNo < trackMap.Length && trackMap[part.trackNo] >= 0) {
                    part.trackNo = trackMap[part.trackNo];
                    keptParts.Add(part);
                }
            }
            clone.parts = keptParts;
            return clone;
        }

        public static bool AutoSave(string filePath, UProject project) {
            try {
                project.ustxVersion = kUstxVersion;
                project.BeforeSave();
                File.WriteAllText(filePath, Yaml.DefaultSerializer.Serialize(project), Encoding.UTF8);
                project.AfterSave();
                Preferences.Default.RecoveryPath = filePath;
                Preferences.Save();
                return true;
            } catch (Exception ex) {
                Log.Error(ex, $"Failed to autosave: {filePath}");
                return false;
            }
        }

        public static UProject Load(string filePath) {
            string text = File.ReadAllText(filePath, Encoding.UTF8);
            UProject project = Yaml.DefaultDeserializer.Deserialize<UProject>(text);
            AddDefaultExpressions(project);
            project.FilePath = filePath;
            project.Saved = true;
            project.AfterLoad();
            project.ValidateFull();
            if (project.ustxVersion > kUstxVersion) {
                throw new MessageCustomizableException($"Project file is newer than software: {filePath}", $"<translate:errors.failed.opennewerproject>:\n{filePath}", new FileFormatException("Project file is newer than software."));
            }
            if (project.ustxVersion < kUstxVersion) {
                Log.Information($"Upgrading project from {project.ustxVersion} to {kUstxVersion}");
            }
            if (project.ustxVersion < new Version(0, 4)) {
                if (project.expressions.TryGetValue("acc", out var exp) && exp.name == "accent") {
                    project.expressions.Remove("acc");
                    exp.abbr = ATK;
                    exp.name = "attack";
                    project.expressions[ATK] = exp;
                    project.parts
                        .Where(part => part is UVoicePart)
                        .Select(part => part as UVoicePart)
                        .SelectMany(part => part.notes)
                        .SelectMany(note => note.phonemeExpressions)
                        .Where(exp => exp.abbr == "acc")
                        .ToList()
                        .ForEach(exp => exp.abbr = ATK);
                    project.ValidateFull();
                }
            }
            if (project.ustxVersion < new Version(0, 5)) {
                project.parts
                    .Where(part => part is UVoicePart)
                    .Select(part => part as UVoicePart)
                    .SelectMany(part => part.notes)
                    .Where(note => note.lyric.StartsWith("..."))
                    .ToList()
                    .ForEach(note => note.lyric = note.lyric.Replace("...", "+"));
                project.ValidateFull();
            }
            if (project.ustxVersion < new Version(0, 6)) {
#pragma warning disable CS0612 // Type or member is obsolete
                project.timeSignatures = new List<UTimeSignature> { new UTimeSignature(0, project.beatPerBar, project.beatUnit) };
                project.tempos = new List<UTempo> { new UTempo(0, project.bpm) };
#pragma warning restore CS0612 // Type or member is obsolete
                project.ValidateFull();
            }
            if (project.ustxVersion < new Version(0, 7)) {
                var expSelectors = new UProject().expSelectors;
                if (project.expSelectors.Length < expSelectors.Length) {
                    for (int i = 0; i < project.expSelectors.Length; i++) {
                        expSelectors[i] = project.expSelectors[i];
                    }
                    project.expSelectors = expSelectors;
                }
            }
            project.ustxVersion = kUstxVersion;
            return project;
        }
    }
}
