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
        private static readonly ConcurrentDictionary<string, InstrumentParameterSnapshot> cache =
            new ConcurrentDictionary<string, InstrumentParameterSnapshot>(StringComparer.Ordinal);

        public static void ClearCache() => cache.Clear();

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
            return cache.GetOrAdd(key, _ => instrument.SourceType == InstrumentSourceType.VST3
                ? Vst3InstrumentRenderer.DescribeParameters(instrument)
                : Vst2InstrumentRenderer.DescribeParameters(instrument));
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
