using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenUtau.Core.Ustx;
using Vst3HostSharp;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Instrument X (Dreamtonics) is a pre-rendering instrument: its VST3 plug-in
    /// keeps its own project/notes/tempo inside the plug-in state and does not play
    /// host MIDI events. The state is a JSON document ("projectContent") followed by
    /// an opaque JUCE binary suffix. OpenDaw keeps the expansion choice in
    /// UTrack.InstrumentPreset and synchronises the project tempo/time signature,
    /// sample rate and expansion database into that state before rendering.
    /// </summary>
    public static class InstrumentXSupport {
        private const long BlicksPerQuarter = 705600000L;

        public static bool IsInstrumentX(UInstrument? instrument) {
            if (instrument == null) {
                return false;
            }
            string name = instrument.Name ?? string.Empty;
            string path = instrument.Path ?? string.Empty;
            return name.Contains("Instrument X", StringComparison.OrdinalIgnoreCase)
                || path.Contains("Instrument X", StringComparison.OrdinalIgnoreCase)
                || name.Contains("InstrumentX", StringComparison.OrdinalIgnoreCase)
                || path.Contains("InstrumentX", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsInstrumentXTrack(UTrack? track) {
            return track != null && IsInstrumentX(InstrumentManager.Inst.GetOrDefault(track.InstrumentId));
        }

        /// <summary>Installed Instrument X expansions (metadata shipped in the user profile).</summary>
        public static List<string> ListInstalledExpansions() {
            var result = new List<string>();
            try {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string metaDir = Path.Combine(root, "Dreamtonics", "Instrument X", "databases", "meta");
                if (!Directory.Exists(metaDir)) {
                    return result;
                }
                foreach (string file in Directory.EnumerateFiles(metaDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) {
                    try {
                        using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
                        if (doc.RootElement.TryGetProperty("name", out var nameNode)) {
                            string? name = nameNode.GetString();
                            if (!string.IsNullOrWhiteSpace(name)) {
                                result.Add(name!.Trim());
                            }
                        }
                    } catch {
                        // Ignore a partially downloaded / malformed metadata file.
                    }
                }
            } catch {
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static string DefaultExpansion(IReadOnlyList<string>? expansions = null) {
            expansions ??= ListInstalledExpansions();
            return expansions.FirstOrDefault(e => e.Equals("Orchestral Violin 1", StringComparison.OrdinalIgnoreCase))
                ?? expansions.FirstOrDefault()
                ?? string.Empty;
        }

        public static string ResolveExpansion(UTrack track, IReadOnlyList<string>? expansions = null) {
            string preset = (track.InstrumentPreset ?? string.Empty).Trim();
            if (preset.Length > 0) {
                return preset;
            }
            return DefaultExpansion(expansions);
        }

        /// <summary>
        /// Patches the Instrument X plug-in state in place (tempo map, time signature,
        /// expansion database, render enabled, host sample rate, non-ARA mode) and
        /// leaves the opaque JUCE suffix untouched. Returns false when the state is
        /// not an Instrument X project state.
        /// </summary>
        public static bool TryApplyState(Vst3Plugin plugin, UProject project, UTrack track, int sampleRate = 44100) {
            byte[] state;
            try {
                state = plugin.GetState();
            } catch {
                return false;
            }
            if (!TryPatchState(state, project, track, sampleRate, out byte[] patched)) {
                return false;
            }
            try {
                plugin.SetState(patched);
                return true;
            } catch {
                return false;
            }
        }

        /// <summary>Pure state transformation used by TryApplyState and unit tests.</summary>
        public static bool TryPatchState(byte[] state, UProject project, UTrack track, int sampleRate, out byte[] patched) {
            patched = state;
            if (state == null || state.Length == 0) {
                return false;
            }
            string text = Encoding.UTF8.GetString(state);
            const string marker = "{\"projectPath\"";
            int start = text.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) {
                return false;
            }
            int depth = 0;
            bool inString = false;
            bool escape = false;
            int end = -1;
            for (int i = start; i < text.Length; ++i) {
                char c = text[i];
                if (inString) {
                    if (escape) {
                        escape = false;
                    } else if (c == '\\') {
                        escape = true;
                    } else if (c == '"') {
                        inString = false;
                    }
                } else if (c == '"') {
                    inString = true;
                } else if (c == '{') {
                    depth++;
                } else if (c == '}') {
                    depth--;
                    if (depth == 0) {
                        end = i;
                        break;
                    }
                }
            }
            if (end <= start) {
                return false;
            }
            try {
                var outer = JsonNode.Parse(text.Substring(start, end - start + 1))?.AsObject();
                if (outer == null || outer["projectContent"] == null) {
                    return false;
                }
                var content = JsonNode.Parse(outer["projectContent"]!.GetValue<string>())?.AsObject();
                if (content == null) {
                    return false;
                }
                var tracks = content["tracks"] as JsonArray;
                if (tracks == null || tracks.Count == 0 || tracks[0] is not JsonObject trackNode) {
                    return false;
                }
                string expansion = ResolveExpansion(track);
                var mainRef = trackNode["mainRef"] as JsonObject;
                if (mainRef == null) {
                    mainRef = new JsonObject();
                    trackNode["mainRef"] = mainRef;
                }
                if (expansion.Length > 0) {
                    mainRef["database"] = new JsonObject {
                        ["name"] = expansion,
                        ["backendType"] = "W",
                        ["version"] = "101",
                    };
                }
                trackNode["renderEnabled"] = true;
                mainRef["blickAbsoluteBegin"] = 0L;
                long endBlick = Math.Max(BlicksPerQuarter, (long)Math.Ceiling(project.EndTick * (double)BlicksPerQuarter / project.resolution));
                mainRef["blickAbsoluteEnd"] = endBlick + BlicksPerQuarter * 4;

                var time = content["time"] as JsonObject ?? new JsonObject();
                content["time"] = time;
                var tempos = new JsonArray();
                foreach (var tempo in project.tempos.OrderBy(t => t.position)) {
                    long pos = (long)Math.Round(tempo.position * (double)BlicksPerQuarter / project.resolution);
                    tempos.Add(new JsonObject {
                        ["position"] = Math.Max(0L, pos),
                        ["bpm"] = tempo.bpm,
                    });
                }
                if (tempos.Count == 0) {
                    tempos.Add(new JsonObject { ["position"] = 0L, ["bpm"] = 120.0 });
                }
                time["tempo"] = tempos;
                var meters = new JsonArray();
                foreach (var sig in project.timeSignatures.OrderBy(s => s.barPosition)) {
                    meters.Add(new JsonObject {
                        ["index"] = Math.Max(0, sig.barPosition),
                        ["numerator"] = sig.beatPerBar,
                        ["denominator"] = sig.beatUnit,
                    });
                }
                if (meters.Count == 0) {
                    meters.Add(new JsonObject { ["index"] = 0, ["numerator"] = 4, ["denominator"] = 4 });
                }
                time["meter"] = meters;
                time["startTimeSeconds"] = 0.0;

                var renderConfig = content["renderConfig"] as JsonObject;
                if (renderConfig != null) {
                    renderConfig["sampleRate"] = sampleRate;
                }
                // OpenDaw is not an ARA host; use the stand-alone VST3 instrument mode.
                outer["araBridgeEnabled"] = false;
                outer["projectContent"] = content.ToJsonString();

                byte[] json = Encoding.UTF8.GetBytes(outer.ToJsonString());
                byte[] suffix = new byte[state.Length - (end + 1)];
                Buffer.BlockCopy(state, end + 1, suffix, 0, suffix.Length);
                patched = new byte[json.Length + suffix.Length];
                Buffer.BlockCopy(json, 0, patched, 0, json.Length);
                Buffer.BlockCopy(suffix, 0, patched, json.Length, suffix.Length);
                return true;
            } catch {
                return false;
            }
        }
    }
}
