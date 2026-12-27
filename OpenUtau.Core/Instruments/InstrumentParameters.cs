using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// One editable native parameter of an instrument source. Values are normalized
    /// to 0..1 (the VST3/VST2 parameter convention); VST2 also offers native text
    /// formatting through its host, while OpenDaw shows normalized values/percent.
    /// </summary>
    public sealed class InstrumentParameterInfo {
        /// <summary>Stable key for project persistence (numeric parameter id as text).</summary>
        public string Id { get; init; } = string.Empty;
        public uint NumericId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Units { get; init; } = string.Empty;
        /// <summary>Default normalized value (0..1).</summary>
        public double DefaultValue { get; init; }
        /// <summary>0 = continuous; &gt;0 = number of discrete steps.</summary>
        public int StepCount { get; init; }
        public bool IsAutomatable { get; init; }
    }

    public sealed class InstrumentParameterSnapshot {
        public IReadOnlyList<InstrumentParameterInfo> Parameters { get; init; } = Array.Empty<InstrumentParameterInfo>();
        public bool SupportsNativeParameters { get; init; }
        public string Status { get; init; } = string.Empty;
    }

    /// <summary>
    /// Lists the editable instrument parameters for a track's selected source.
    /// VST3/VST2 parameters are read from the hosted plug-in (cached per plug-in
    /// file stamp); built-in synths use Flags/curves and SF2 currently has no
    /// continuous parameters.
    /// </summary>
    public static class InstrumentParameterService {
        public const string AutoLegatoParameterName = "Auto Legato";
        private static readonly ConcurrentDictionary<string, InstrumentParameterSnapshot> cache =
            new ConcurrentDictionary<string, InstrumentParameterSnapshot>(StringComparer.Ordinal);

        public static void ClearCache() => cache.Clear();

        /// <summary>
        /// Ample Sound guitar plug-ins (AGML / Ample Guitar / Ample Bass, VST2 and
        /// VST3) default their "Auto Legato" parameter to 0.5. With stacked chord
        /// notes that default can swallow all but one note of the chord, which is
        /// what users hear as "only one note renders". OpenDaw therefore treats
        /// Auto Legato as off (0) by default for these plug-ins; an explicitly
        /// stored value in InstrumentParams still wins.
        /// </summary>
        public static bool IsAmpleSound(UInstrument? instrument) {
            if (instrument == null) {
                return false;
            }
            if (!string.IsNullOrEmpty(instrument.Author)
                && instrument.Author.IndexOf("Ample Sound", StringComparison.OrdinalIgnoreCase) >= 0) {
                return true;
            }
            string name = instrument.Name ?? string.Empty;
            return name.Equals("AGML", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Ample Guitar", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Ample Bass", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Ample Metal", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when the parameter is the Ample Sound Auto Legato switch.</summary>
        public static bool IsAutoLegato(UInstrument? instrument, InstrumentParameterInfo parameter) {
            return IsAmpleSound(instrument)
                && parameter != null
                && string.Equals(parameter.Name, AutoLegatoParameterName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Applies safe compatibility defaults to a parameter snapshot: for Ample
        /// Sound, Auto Legato's reported default becomes 0 (off) and the status
        /// explains how to re-enable it. Pure/testable so it does not need a
        /// plug-in loaded.
        /// </summary>
        public static InstrumentParameterSnapshot ApplyCompatibilityDefaults(UInstrument instrument, InstrumentParameterSnapshot snapshot) {
            if (snapshot == null || !IsAmpleSound(instrument) || snapshot.Parameters == null) {
                return snapshot!;
            }
            bool changed = false;
            var parameters = new List<InstrumentParameterInfo>(snapshot.Parameters.Count);
            foreach (var p in snapshot.Parameters) {
                if (IsAutoLegato(instrument, p) && Math.Abs(p.DefaultValue) > 1e-9) {
                    changed = true;
                    parameters.Add(new InstrumentParameterInfo {
                        Id = p.Id,
                        NumericId = p.NumericId,
                        Name = p.Name,
                        Units = p.Units,
                        DefaultValue = 0.0,
                        StepCount = p.StepCount,
                        IsAutomatable = p.IsAutomatable,
                    });
                } else {
                    parameters.Add(p);
                }
            }
            if (!changed) {
                return snapshot;
            }
            return new InstrumentParameterSnapshot {
                Parameters = parameters,
                SupportsNativeParameters = snapshot.SupportsNativeParameters,
                Status = snapshot.Status + " Compatibility: Ample Sound Auto Legato defaults to OFF in OpenDaw because its 0.5 default drops notes in stacked chords; set Auto Legato explicitly to re-enable the plug-in's legato behaviour.",
            };
        }

        public static InstrumentParameterSnapshot Describe(UInstrument instrument) {
            if (instrument == null || !instrument.IsPlayable) {
                return new InstrumentParameterSnapshot {
                    Status = "No playable instrument selected.",
                };
            }
            switch (instrument.SourceType) {
                case InstrumentSourceType.Builtin:
                    return new InstrumentParameterSnapshot {
                        SupportsNativeParameters = false,
                        Status = "Built-in synth: its parameters are the UTAU Flags sliders below plus note expressions and curves in the piano roll.",
                    };
                case InstrumentSourceType.SoundFont:
                    return new InstrumentParameterSnapshot {
                        SupportsNativeParameters = false,
                        Status = "SF2: bank 0 / program 0 is fixed in this build; SoundFont presets/effects are not exposed as parameters yet.",
                    };
                case InstrumentSourceType.VST3:
                case InstrumentSourceType.VST:
                default:
                    break;
            }
            string key = CacheKey(instrument);
            return cache.GetOrAdd(key, _ => ApplyCompatibilityDefaults(instrument,
                instrument.SourceType == InstrumentSourceType.VST3
                    ? Vst3InstrumentRenderer.DescribeParameters(instrument)
                    : Vst2InstrumentRenderer.DescribeParameters(instrument)));
        }

        private static string CacheKey(UInstrument instrument) {
            string stamp = string.Empty;
            try {
                if (!string.IsNullOrEmpty(instrument.Path)) {
                    if (File.Exists(instrument.Path)) {
                        var info = new FileInfo(instrument.Path);
                        stamp = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
                    } else if (Directory.Exists(instrument.Path)) {
                        var dir = new DirectoryInfo(instrument.Path);
                        var files = Directory.EnumerateFiles(instrument.Path, "*", SearchOption.AllDirectories)
                            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                            .Take(32)
                            .Select(f => { var i = new FileInfo(f); return $"{i.Name}:{i.Length}:{i.LastWriteTimeUtc.Ticks}"; });
                        stamp = dir.LastWriteTimeUtc.Ticks + ":" + string.Join(",", files);
                    }
                }
            } catch {
                // An unreadable plug-in path is handled by the host's own error.
            }
            return $"{instrument.Id}|{(int)instrument.SourceType}|{instrument.Path}|{stamp}";
        }
    }
}
