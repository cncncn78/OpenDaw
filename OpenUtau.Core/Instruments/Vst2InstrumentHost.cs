using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUtau.Core.Doc;
using PluginUI.Host;
using PluginUI.Host.Vst2;
using Serilog;

namespace OpenUtau.Core.Instruments {
    /// <summary>Metadata for a VST2 (.dll) instrument installed in the Instruments folder.</summary>
    public sealed class Vst2BundleInfo {
        public string Name { get; init; } = string.Empty;
        public string Vendor { get; init; } = string.Empty;
        public bool IsInstrument { get; init; }
        public string Category { get; init; } = string.Empty;
        public string SubCategories { get; init; } = string.Empty;
        public string Error { get; init; } = string.Empty;
        public bool IsOk => string.IsNullOrEmpty(Error);
    }

    public static class Vst2BundleInspector {
        private static readonly string[] InstrumentWords = {
            "Instrument", "Synth", "Sampler", "Piano", "Organ", "Drum", "Guitar", "Bass",
        };
        private static bool registered;
        private static readonly object registerLock = new object();

        public static void EnsureRegistered() {
            if (registered) {
                return;
            }
            lock (registerLock) {
                if (registered) {
                    return;
                }
                Vst2Hosting.Register();
                registered = true;
            }
        }

        public static Vst2BundleInfo Inspect(string path) {
            if (!OperatingSystem.IsWindows()) {
                return new Vst2BundleInfo { Error = "VST2 hosting is enabled on Windows in this build." };
            }
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) {
                return new Vst2BundleInfo { Error = "VST2 .dll not found." };
            }
            try {
                EnsureRegistered();
                var descriptions = Vst2Hosting.Describe(path);
                if (descriptions == null || descriptions.Count == 0) {
                    return new Vst2BundleInfo { Error = "no VST2 plug-in found in module." };
                }
                var d = descriptions[0];
                string error = d.Error ?? string.Empty;
                if (string.IsNullOrEmpty(error) && !string.Equals(d.Status.ToString(), "Ok", StringComparison.OrdinalIgnoreCase)) {
                    error = $"VST2 status: {d.Status}";
                }
                string category = d.Category ?? string.Empty;
                string subCategories = d.SubCategories ?? string.Empty;
                bool instrument = InstrumentWords.Any(w =>
                    category.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    subCategories.Contains(w, StringComparison.OrdinalIgnoreCase));
                return new Vst2BundleInfo {
                    Name = string.IsNullOrWhiteSpace(d.Name) ? Path.GetFileNameWithoutExtension(path) : d.Name,
                    Vendor = string.IsNullOrWhiteSpace(d.Vendor) ? "Third-party" : d.Vendor,
                    IsInstrument = instrument,
                    Category = category,
                    SubCategories = subCategories,
                    Error = error,
                };
            } catch (Exception e) {
                return new Vst2BundleInfo {
                    Name = Path.GetFileNameWithoutExtension(path),
                    Error = e.Message,
                };
            }
        }
    }

    /// <summary>
    /// In-process VST2 instrument host. Notes are delivered as MIDI events at
    /// sample-accurate offsets inside 256-frame blocks; output is stereo float32.
    /// </summary>
    public sealed class Vst2InstrumentHost : IDisposable {
        public const int BlockSize = 256;
        public const int SampleRate = 44100;

        private readonly Vst2Plugin plugin;
        public string Name { get; }

        private Vst2InstrumentHost(Vst2Plugin plugin, string name) {
            this.plugin = plugin;
            Name = name;
        }

        public static bool IsSupported => OperatingSystem.IsWindows();

        public static Vst2InstrumentHost? TryCreate(UInstrument instrument, out string error) {
            error = string.Empty;
            if (!IsSupported) {
                error = "VST2 hosting is enabled on Windows in this build.";
                return null;
            }
            var info = Vst2BundleInspector.Inspect(instrument.Path);
            if (!info.IsOk) {
                error = info.Error;
                return null;
            }
            if (!info.IsInstrument) {
                error = $"{info.Name} is a VST2 effect, not an instrument.";
                return null;
            }
            Vst2Plugin? plugin = null;
            try {
                Vst2BundleInspector.EnsureRegistered();
                plugin = Vst2Hosting.Load(instrument.Path, "", "DAWNOU");
                if (!plugin.IsInstrument) {
                    error = $"{info.Name} is a VST2 effect, not an instrument.";
                    plugin.Dispose();
                    return null;
                }
                if (plugin.OutputChannelCount < 1) {
                    error = $"{info.Name} has no audio output channel.";
                    plugin.Dispose();
                    return null;
                }
                plugin.Prepare(SampleRate, BlockSize, false);
                return new Vst2InstrumentHost(plugin, info.Name);
            } catch (Exception e) {
                error = e.Message;
                Log.Warning(e, "VST2 host failed to load {Path}", instrument.Path);
                try {
                    plugin?.Dispose();
                } catch (Exception) {
                }
                return null;
            }
        }

        public bool Render(ProjectDoc doc, VoicePartDoc part, out float[] pcm, out int frames, out double offsetMs) {
            pcm = Array.Empty<float>();
            frames = 0;
            offsetMs = 0;
            var notes = part.Notes
                .Where(n => n != null && n.Duration > 0)
                .OrderBy(n => n.Position)
                .ThenBy(n => n.Tone)
                .ToList();
            if (notes.Count == 0) {
                return false;
            }
            var axis = doc.TimeAxis;
            int minPos = notes.Min(n => n.Position);
            int maxEnd = notes.Max(n => n.End);
            double startMs = axis.TickPosToMsPos(part.Position + minPos);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * SampleRate / 1000.0));
            offsetMs = startSample * 1000.0 / SampleRate;
            double endMs = axis.TickPosToMsPos(part.Position + maxEnd);
            const double tailMs = 2200.0;
            int totalFrames = Math.Max(1, (int)Math.Ceiling((endMs - offsetMs + tailMs) * SampleRate / 1000.0));
            var raw = new float[totalFrames * 2];

            var events = new List<(int sample, int order, byte status, byte data1, byte data2)>();
            foreach (var note in notes) {
                double noteStartMs = axis.TickPosToMsPos(part.Position + note.Position);
                double noteEndMs = axis.TickPosToMsPos(part.Position + note.End);
                int onSample = Math.Max(0, (int)Math.Round((noteStartMs - offsetMs) * SampleRate / 1000.0));
                int offSample = Math.Max(onSample + 1, (int)Math.Round((noteEndMs - offsetMs) * SampleRate / 1000.0));
                int pitch = Math.Clamp(note.Tone, 0, 127);
                int vel = Math.Clamp(note.Velocity, 1, 127);
                events.Add((onSample, 1, (byte)0x90, (byte)pitch, (byte)vel));
                events.Add((offSample, 0, (byte)0x80, (byte)pitch, (byte)0));
            }
            events.Sort((a, b) => {
                int c = a.sample.CompareTo(b.sample);
                if (c != 0) {
                    return c;
                }
                return a.order.CompareTo(b.order);
            });

            int eventIndex = 0;
            int outChannels = Math.Min(2, plugin.OutputChannelCount);
            for (int blockStart = 0; blockStart < totalFrames; blockStart += BlockSize) {
                int blockFrames = Math.Min(BlockSize, totalFrames - blockStart);
                for (int ch = 0; ch < plugin.OutputChannelCount; ++ch) {
                    plugin.GetOutput(ch).Clear();
                }
                while (eventIndex < events.Count && events[eventIndex].sample < blockStart + blockFrames) {
                    var e = events[eventIndex];
                    int offset = Math.Clamp(e.sample - blockStart, 0, Math.Max(0, blockFrames - 1));
                    plugin.AddMidiEvent(new MidiEvent(offset, e.status, e.data1, e.data2));
                    ++eventIndex;
                }
                plugin.Process(blockFrames);
                var left = plugin.GetOutput(0);
                var right = outChannels > 1 ? plugin.GetOutput(1) : left;
                for (int i = 0; i < blockFrames; ++i) {
                    float l = i < left.Length ? left[i] : 0f;
                    float r = i < right.Length ? right[i] : l;
                    raw[(blockStart + i) * 2] = l;
                    raw[(blockStart + i) * 2 + 1] = r;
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
            lastFrame = Math.Min(totalFrames, lastFrame + (int)(SampleRate * 0.05));
            if (lastFrame < 1) {
                lastFrame = 1;
            }
            var result = new float[lastFrame * 2];
            Array.Copy(raw, result, result.Length);
            pcm = result;
            frames = lastFrame;
            return true;
        }

        public void Dispose() {
            try {
                plugin.Stop();
            } catch (Exception) {
            }
            try {
                plugin.Dispose();
            } catch (Exception e) {
                Log.Warning(e, "VST2 dispose failed for {Name}", Name);
            }
        }
    }

    /// <summary>Renderer facade for tracks whose sound source is a VST2 plug-in.</summary>
    public static class Vst2InstrumentRenderer {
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
            estimatedLengthMs = Math.Max(1.0, endMs - offsetMs + 2400.0);
            return true;
        }

        public static bool TryRenderPart(ProjectDoc doc, TrackDoc track, VoicePartDoc part, UInstrument instrument, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            lock (HostLock) {
                var host = Vst2InstrumentHost.TryCreate(instrument, out string error);
                if (host == null) {
                    Log.Warning("VST2 host could not render '{Instrument}': {Error}", instrument.Name, error);
                    return false;
                }
                try {
                    if (!host.Render(doc, part, out var pcm, out int frames, out double offsetMs)) {
                        return false;
                    }
                    audio = new InstrumentPartAudio {
                        Pcm = pcm,
                        Channels = 2,
                        OffsetMs = offsetMs,
                        DurationMs = frames * 1000.0 / InstrumentRenderer.SampleRate,
                    };
                    return true;
                } catch (Exception e) {
                    Log.Error(e, "VST2 host failed to render '{Instrument}'", instrument.Name);
                    return false;
                } finally {
                    host.Dispose();
                }
            }
        }
    }
}
