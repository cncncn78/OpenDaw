using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MeltySynth;
using OpenUtau.Core.Doc;
using Serilog;

namespace OpenUtau.Core.Instruments {
    /// <summary>Metadata for a SoundFont bank in the dedicated Instruments folder.</summary>
    public sealed class SoundFontBundleInfo {
        public string Name { get; init; } = string.Empty;
        public string BankName { get; init; } = string.Empty;
        public string Author { get; init; } = string.Empty;
        public int PresetCount { get; init; }
        public string Error { get; init; } = string.Empty;
        public bool IsOk => string.IsNullOrEmpty(Error);
    }

    /// <summary>One selectable instrument preset inside a SoundFont bank.</summary>
    public sealed class SoundFontPresetInfo {
        public int Bank { get; init; }
        public int Patch { get; init; }
        public string Name { get; init; } = string.Empty;
        /// <summary>Stable id stored on the track: "bank:patch".</summary>
        public string Id => $"{Bank}:{Patch}";
        public string Label => $"{(Bank == 128 ? "Drum " : "")}{Patch:000} · {Name}  (bank {Bank})";
    }

    public static class SoundFontBundleInspector {
        // Parsing a large SF2 (e.g. 420 MB Timbres of Heaven) takes ~160 ms and
        // hundreds of MB of RAM. Cache metadata and preset lists by file path and
        // last-write timestamp so header/toolbar reads never re-parse on the UI thread.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Stamp, SoundFontBundleInfo Info, IReadOnlyList<SoundFontPresetInfo> Presets)> cache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime, SoundFontBundleInfo, IReadOnlyList<SoundFontPresetInfo>)>(StringComparer.OrdinalIgnoreCase);

        private static DateTime StampOf(string path) {
            try {
                return File.GetLastWriteTimeUtc(path);
            } catch (Exception) {
                return DateTime.MinValue;
            }
        }

        public static SoundFontBundleInfo Inspect(string path) {
            return Load(path).Info;
        }

        private static (DateTime Stamp, SoundFontBundleInfo Info, IReadOnlyList<SoundFontPresetInfo> Presets) Load(string path) {
            var stamp = StampOf(path);
            if (cache.TryGetValue(path, out var cached) && cached.Stamp == stamp) {
                return cached;
            }
            SoundFontBundleInfo info;
            IReadOnlyList<SoundFontPresetInfo> presets;
            try {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) {
                    info = new SoundFontBundleInfo { Error = "SoundFont file not found." };
                    presets = Array.Empty<SoundFontPresetInfo>();
                } else {
                    var soundFont = new SoundFont(path);
                    info = new SoundFontBundleInfo {
                        Name = Path.GetFileNameWithoutExtension(path),
                        BankName = soundFont.Info.BankName ?? string.Empty,
                        Author = string.IsNullOrWhiteSpace(soundFont.Info.Author) ? "SoundFont" : soundFont.Info.Author,
                        PresetCount = soundFont.Presets.Count,
                    };
                    presets = soundFont.Presets
                        .Where(p => p.Regions.Count > 0)
                        .Select(p => new SoundFontPresetInfo {
                            Bank = p.BankNumber,
                            Patch = p.PatchNumber,
                            Name = string.IsNullOrWhiteSpace(p.Name) ? $"Preset {p.PatchNumber}" : p.Name,
                        })
                        .OrderBy(p => p.Bank)
                        .ThenBy(p => p.Patch)
                        .ToList();
                }
            } catch (Exception e) {
                info = new SoundFontBundleInfo {
                    Name = Path.GetFileNameWithoutExtension(path),
                    Error = e.Message,
                };
                presets = Array.Empty<SoundFontPresetInfo>();
            }
            var entry = (stamp, info, presets);
            cache[path] = entry;
            return entry;
        }

        public static IReadOnlyList<SoundFontPresetInfo> ListPresets(string path) => Load(path).Presets;

        public static void InvalidateCache(string? path = null) {
            if (path == null) {
                cache.Clear();
            } else {
                cache.TryRemove(path, out _);
            }
        }

        /// <summary>Parses "bank:patch"; empty or invalid falls back to bank 0 / patch 0.</summary>
        public static (int Bank, int Patch) ParsePreset(string? preset) {
            if (string.IsNullOrWhiteSpace(preset)) {
                return (0, 0);
            }
            var parts = preset.Split(':', 2);
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out int bank) &&
                int.TryParse(parts[1], out int patch) &&
                bank >= 0 && bank <= 128 && patch >= 0 && patch <= 127) {
                return (bank, patch);
            }
            return (0, 0);
        }
    }

    /// <summary>
    /// SF2 instrument source: a SoundFont is synthesized in-process with MeltySynth
    /// (MIT). Notes are delivered at 32-frame block boundaries; the default bank 0 /
    /// program 0 preset is used. Output is stereo float32 and joins the same
    /// InstrumentRenderer / MixPlanner path as VST3 and VST2.
    /// </summary>
    public static class SoundFontInstrumentRenderer {
        private const int SynthBlockSize = 32;
        private const double TailMs = 2200.0;
        private static readonly object HostLock = new object();

        public static bool TryEstimate(ProjectDoc doc, TrackDoc track, VoicePartDoc part, out double offsetMs, out double estimatedLengthMs) {
            offsetMs = 0;
            estimatedLengthMs = 0;
            NoteDoc? first = null;
            NoteDoc? last = null;
            foreach (var note in part.Notes) {
                if (note == null || note.Duration <= 0) {
                    continue;
                }
                if (first == null || note.Position < first.Position || (note.Position == first.Position && note.Tone < first.Tone)) {
                    first = note;
                }
                if (last == null || note.End > last.End || (note.End == last.End && note.Tone > last.Tone)) {
                    last = note;
                }
            }
            if (first == null || last == null) {
                return false;
            }
            var axis = doc.TimeAxis;
            double startMs = axis.TickPosToMsPos(part.Position + first.Position);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * InstrumentRenderer.SampleRate / 1000.0));
            offsetMs = startSample * 1000.0 / InstrumentRenderer.SampleRate;
            double endMs = axis.TickPosToMsPos(part.Position + last.End);
            estimatedLengthMs = Math.Max(1.0, endMs - offsetMs + TailMs + 100.0);
            return true;
        }

        public static bool TryRenderPart(ProjectDoc doc, TrackDoc track, VoicePartDoc part, UInstrument instrument, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            lock (HostLock) {
                try {
                    var notes = part.Notes
                        .Where(n => n != null && n.Duration > 0)
                        .OrderBy(n => n.Position)
                        .ThenBy(n => n.Tone)
                        .ToList();
                    if (notes.Count == 0) {
                        return false;
                    }
                    if (!File.Exists(instrument.Path)) {
                        Log.Warning("SoundFont bank not found for '{Instrument}': {Path}", instrument.Name, instrument.Path);
                        return false;
                    }
                    var axis = doc.TimeAxis;
                    int minPos = notes.Min(n => n.Position);
                    int maxEnd = notes.Max(n => n.End);
                    double startMs = axis.TickPosToMsPos(part.Position + minPos);
                    int startSample = Math.Max(0, (int)Math.Floor(startMs * InstrumentRenderer.SampleRate / 1000.0));
                    double alignedStartMs = startSample * 1000.0 / InstrumentRenderer.SampleRate;
                    double endMs = axis.TickPosToMsPos(part.Position + maxEnd);
                    int totalFrames = Math.Max(1, (int)Math.Ceiling((endMs - alignedStartMs + TailMs) * InstrumentRenderer.SampleRate / 1000.0));
                    var raw = new float[totalFrames * 2];

                    var soundFont = new SoundFont(instrument.Path);
                    var settings = new SynthesizerSettings(InstrumentRenderer.SampleRate) {
                        BlockSize = SynthBlockSize,
                        MaximumPolyphony = 64,
                        EnableReverbAndChorus = true,
                    };
                    var synth = new Synthesizer(soundFont, settings);
                    synth.MasterVolume = 0.8f;

                    var (presetBank, presetPatch) = SoundFontBundleInspector.ParsePreset(track.InstrumentPreset);
                    bool percussion = presetBank >= 128;
                    int presetBankValue = percussion ? presetBank - 128 : presetBank;

                    var events = new List<(int sample, int order, int channel, int pitch, int velocity, bool on)>();
                    int noteIndex = 0;
                    foreach (var note in notes) {
                        double noteStartMs = axis.TickPosToMsPos(part.Position + note.Position);
                        double noteEndMs = axis.TickPosToMsPos(part.Position + note.End);
                        int onSample = Math.Max(0, (int)Math.Round((noteStartMs - alignedStartMs) * InstrumentRenderer.SampleRate / 1000.0));
                        int offSample = Math.Max(onSample + 1, (int)Math.Round((noteEndMs - alignedStartMs) * InstrumentRenderer.SampleRate / 1000.0));
                        int channel;
                        if (percussion) {
                            // GM percussion channel; MeltySynth adds 128 to its bank automatically.
                            channel = 9;
                        } else {
                            channel = noteIndex % 15;
                            if (channel >= 9) {
                                channel++;
                            }
                        }
                        ++noteIndex;
                        int pitch = Math.Clamp(note.Tone, 0, 127);
                        int vel = Math.Clamp(note.Velocity, 1, 127);
                        events.Add((onSample, 1, channel, pitch, vel, true));
                        events.Add((offSample, 0, channel, pitch, 0, false));
                    }

                    // Select the requested instrument preset on every channel used by this part.
                    for (int ch = 0; ch < 16; ++ch) {
                        if (percussion && ch != 9) {
                            continue;
                        }
                        if (!percussion && ch == 9) {
                            continue;
                        }
                        synth.ProcessMidiMessage(ch, 0xB0, 0, presetBankValue);
                        synth.ProcessMidiMessage(ch, 0xC0, presetPatch, 0);
                    }
                    events.Sort((a, b) => {
                        int c = a.sample.CompareTo(b.sample);
                        if (c != 0) {
                            return c;
                        }
                        return a.order.CompareTo(b.order);
                    });

                    var left = new float[synth.BlockSize];
                    var right = new float[synth.BlockSize];
                    int eventIndex = 0;
                    for (int blockStart = 0; blockStart < totalFrames; blockStart += synth.BlockSize) {
                        int blockFrames = Math.Min(synth.BlockSize, totalFrames - blockStart);
                        while (eventIndex < events.Count && events[eventIndex].sample < blockStart + synth.BlockSize) {
                            var e = events[eventIndex];
                            if (e.on) {
                                synth.NoteOn(e.channel, e.pitch, e.velocity);
                            } else {
                                synth.NoteOff(e.channel, e.pitch);
                            }
                            ++eventIndex;
                        }
                        synth.Render(left, right);
                        for (int i = 0; i < blockFrames; ++i) {
                            raw[(blockStart + i) * 2] = left[i];
                            raw[(blockStart + i) * 2 + 1] = right[i];
                        }
                    }

                    int lastFrame = totalFrames;
                    while (lastFrame > 0) {
                        int i = (lastFrame - 1) * 2;
                        if (Math.Abs(raw[i]) > 1e-4f || Math.Abs(raw[i + 1]) > 1e-4f) {
                            break;
                        }
                        --lastFrame;
                    }
                    lastFrame = Math.Min(totalFrames, lastFrame + (int)(InstrumentRenderer.SampleRate * 0.05));
                    if (lastFrame < 1) {
                        lastFrame = 1;
                    }
                    var result = new float[lastFrame * 2];
                    Array.Copy(raw, result, result.Length);
                    audio = new InstrumentPartAudio {
                        Pcm = result,
                        Channels = 2,
                        OffsetMs = alignedStartMs,
                        DurationMs = lastFrame * 1000.0 / InstrumentRenderer.SampleRate,
                    };
                    return true;
                } catch (Exception e) {
                    Log.Error(e, "SoundFont render failed for '{Instrument}'", instrument.Name);
                    return false;
                }
            }
        }
    }
}
