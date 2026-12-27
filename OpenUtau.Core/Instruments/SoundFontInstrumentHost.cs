using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MeltySynth;
using OpenUtau.Core.Ustx;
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

    public static class SoundFontBundleInspector {
        public static SoundFontBundleInfo Inspect(string path) {
            try {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) {
                    return new SoundFontBundleInfo { Error = "SoundFont file not found." };
                }
                var soundFont = new SoundFont(path);
                return new SoundFontBundleInfo {
                    Name = Path.GetFileNameWithoutExtension(path),
                    BankName = soundFont.Info.BankName ?? string.Empty,
                    Author = string.IsNullOrWhiteSpace(soundFont.Info.Author) ? "SoundFont" : soundFont.Info.Author,
                    PresetCount = soundFont.Presets.Count,
                };
            } catch (Exception e) {
                return new SoundFontBundleInfo {
                    Name = Path.GetFileNameWithoutExtension(path),
                    Error = e.Message,
                };
            }
        }
    }

    /// <summary>
    /// SF2 instrument source: a SoundFont is synthesized in-process with MeltySynth
    /// (MIT). Notes are delivered at 32-frame block boundaries; the default bank 0 /
    /// program 0 preset is used. Output is stereo float32 and joins the same
    /// InstrumentRenderer / MixPlanner path as VST3, VST2 and built-in instruments.
    /// </summary>
    public static class SoundFontInstrumentRenderer {
        private const int SynthBlockSize = 32;
        private const double TailMs = 2200.0;
        private static readonly object HostLock = new object();

        public static bool TryEstimate(UProject project, UTrack track, UVoicePart part, out double offsetMs, out double estimatedLengthMs) {
            offsetMs = 0;
            estimatedLengthMs = 0;
            UNote? first = null;
            UNote? last = null;
            foreach (var note in part.notes) {
                if (note == null || note.duration <= 0) {
                    continue;
                }
                if (first == null || note.position < first.position || (note.position == first.position && note.tone < first.tone)) {
                    first = note;
                }
                if (last == null || note.End > last.End || (note.End == last.End && note.tone > last.tone)) {
                    last = note;
                }
            }
            if (first == null || last == null) {
                return false;
            }
            var axis = project.timeAxis;
            double startMs = axis.TickPosToMsPos(part.position + first.position);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * InstrumentRenderer.SampleRate / 1000.0));
            offsetMs = startSample * 1000.0 / InstrumentRenderer.SampleRate;
            double endMs = axis.TickPosToMsPos(part.position + last.End);
            estimatedLengthMs = Math.Max(1.0, endMs - offsetMs + TailMs + 100.0);
            return true;
        }

        public static bool TryRenderPart(UProject project, UTrack track, UVoicePart part, UInstrument instrument, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            lock (HostLock) {
                try {
                    var notes = part.notes
                        .Where(n => n != null && n.duration > 0)
                        .OrderBy(n => n.position)
                        .ThenBy(n => n.tone)
                        .ToList();
                    if (notes.Count == 0) {
                        return false;
                    }
                    if (!File.Exists(instrument.Path)) {
                        Log.Warning("SoundFont bank not found for '{Instrument}': {Path}", instrument.Name, instrument.Path);
                        return false;
                    }
                    var axis = project.timeAxis;
                    int minPos = notes.Min(n => n.position);
                    int maxEnd = notes.Max(n => n.End);
                    double startMs = axis.TickPosToMsPos(part.position + minPos);
                    int startSample = Math.Max(0, (int)Math.Floor(startMs * InstrumentRenderer.SampleRate / 1000.0));
                    double alignedStartMs = startSample * 1000.0 / InstrumentRenderer.SampleRate;
                    double endMs = axis.TickPosToMsPos(part.position + maxEnd);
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

                    // Each note gets its own MIDI channel (skipping the GM drum
                    // channel 10) so overlapping notes of the same pitch release
                    // independently. All channels start on bank 0 / program 0.
                    var events = new List<(int sample, int order, int channel, int pitch, int velocity, bool on)>();
                    int noteIndex = 0;
                    foreach (var note in notes) {
                        double noteStartMs = axis.TickPosToMsPos(part.position + note.position);
                        double noteEndMs = axis.TickPosToMsPos(part.position + note.End);
                        int onSample = Math.Max(0, (int)Math.Round((noteStartMs - alignedStartMs) * InstrumentRenderer.SampleRate / 1000.0));
                        int offSample = Math.Max(onSample + 1, (int)Math.Round((noteEndMs - alignedStartMs) * InstrumentRenderer.SampleRate / 1000.0));
                        int channel = noteIndex % 15;
                        if (channel >= 9) {
                            channel++;
                        }
                        ++noteIndex;
                        int pitch = Math.Clamp(note.tone, 0, 127);
                        int vel = Math.Clamp((int)Math.Round(NoteExpression(note, "vel") ?? 100f), 1, 127);
                        events.Add((onSample, 1, channel, pitch, vel, true));
                        events.Add((offSample, 0, channel, pitch, 0, false));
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
                    ApplyDynamics(part, axis, alignedStartMs, lastFrame, result);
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

        private static float? NoteExpression(UNote note, string abbr) {
            foreach (var exp in note.phonemeExpressions) {
                if ((exp.descriptor?.abbr == abbr || exp.abbr == abbr) && (exp.index ?? 0) == 0) {
                    return exp.value;
                }
            }
            return null;
        }

        private static void ApplyDynamics(UVoicePart part, TimeAxis axis, double offsetMs, int frames, float[] stereo) {
            UCurve? dyn = part.curves.FirstOrDefault(c => c != null && c.abbr == Format.Ustx.DYN && c.xs.Count > 0);
            if (dyn == null || frames == 0) {
                return;
            }
            int lastValue = int.MinValue;
            double gain = 1.0;
            for (int frame = 0; frame < frames; ++frame) {
                double ms = offsetMs + frame * 1000.0 / InstrumentRenderer.SampleRate;
                int localTick = axis.MsPosToTickPos(ms) - part.position;
                int value = dyn.Sample(localTick);
                if (value != lastValue) {
                    lastValue = value;
                    double db = Math.Clamp(value / 10.0, -40.0, 14.0);
                    gain = Math.Pow(10.0, db / 20.0);
                }
                stereo[frame * 2] *= (float)gain;
                stereo[frame * 2 + 1] *= (float)gain;
            }
        }
    }
}
