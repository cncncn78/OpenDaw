using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenUtau.Core.Ustx;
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

    /// <summary>
    /// Reads VST2 metadata without holding the plug-in open. Only .dll files in the
    /// OpenDaw Instruments/VST folder are inspected; the system VST2 folder is not
    /// scanned. The actual host and MIDI/audio processing lives in
    /// <see cref="Vst2InstrumentHost"/> (PluginUI.Host, MIT).
    /// </summary>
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
    /// VST2 is a channel-oriented MIDI format, so only notes and velocity are sent
    /// (no per-note tuning, pitch curves or UTAU flags).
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
                plugin = Vst2Hosting.Load(instrument.Path, "", "OpenDaw");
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

        /// <summary>
        /// Applies the .fxp/.fxb state stored on the track before rendering. A bad or
        /// foreign preset is logged and ignored so the plug-in keeps its defaults.
        /// </summary>
        public bool ApplyStoredState(UTrack track) {
            if (string.IsNullOrWhiteSpace(track.InstrumentState)) {
                return true;
            }
            try {
                byte[] bytes = Convert.FromBase64String(track.InstrumentState);
                if (bytes.Length == 0) {
                    return true;
                }
                plugin.SetState(bytes);
                return true;
            } catch (Exception e) {
                Log.Warning(e, "Could not apply stored VST2 preset for {Name}; using defaults", Name);
                return false;
            }
        }

        /// <summary>Renders the part to interleaved stereo float32 frames.</summary>
        public bool Render(UProject project, UVoicePart part, out float[] pcm, out int frames, out double offsetMs, IReadOnlyDictionary<string, List<UAutomationPoint>>? automation = null) {
            pcm = Array.Empty<float>();
            frames = 0;
            offsetMs = 0;
            var notes = part.notes
                .Where(n => n != null && n.duration > 0)
                .OrderBy(n => n.position)
                .ThenBy(n => n.tone)
                .ToList();
            if (notes.Count == 0) {
                return false;
            }
            var axis = project.timeAxis;
            int minPos = notes.Min(n => n.position);
            int maxEnd = notes.Max(n => n.End);
            double startMs = axis.TickPosToMsPos(part.position + minPos);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * SampleRate / 1000.0));
            offsetMs = startSample * 1000.0 / SampleRate;
            double endMs = axis.TickPosToMsPos(part.position + maxEnd);
            const double tailMs = 2200.0;
            int totalFrames = Math.Max(1, (int)Math.Ceiling((endMs - offsetMs + tailMs) * SampleRate / 1000.0));
            var raw = new float[totalFrames * 2];

            // MIDI events with absolute sample positions. Note-offs sort before
            // note-ons at the same sample so a repeated pitch can retrigger cleanly.
            var curves = part.curves
                .Where(c => c != null && !string.IsNullOrEmpty(c.abbr))
                .GroupBy(c => c.abbr, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var events = new List<(int sample, int order, byte status, byte data1, byte data2)>();
            foreach (var note in notes) {
                double noteStartMs = axis.TickPosToMsPos(part.position + note.position);
                double noteEndMs = axis.TickPosToMsPos(part.position + note.End);
                int onSample = Math.Max(0, (int)Math.Round((noteStartMs - offsetMs) * SampleRate / 1000.0));
                int offSample = Math.Max(onSample + 1, (int)Math.Round((noteEndMs - offsetMs) * SampleRate / 1000.0));
                int pitch = Math.Clamp(note.tone, 0, 127);
                int vel = Math.Clamp((int)Math.Round(InstrumentRenderer.NoteVelocity(part, note, curves)), 1, 127);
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

            var automationLanes = InstrumentAutomation.BuildLanes(automation);
            int eventIndex = 0;
            int outChannels = Math.Min(2, plugin.OutputChannelCount);
            for (int blockStart = 0; blockStart < totalFrames; blockStart += BlockSize) {
                int blockFrames = Math.Min(BlockSize, totalFrames - blockStart);
                if (automationLanes.Count > 0) {
                    int autoTick = project.timeAxis.MsPosToTickPos(offsetMs + blockStart * 1000.0 / SampleRate);
                    InstrumentAutomation.ApplyAt(automationLanes, autoTick, (id, value) => plugin.SetParameter(id, value));
                }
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

            // Trim trailing silence, keeping 50 ms of tail.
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
            ApplyDynamics(part, axis, offsetMs, lastFrame, result);
            pcm = result;
            frames = lastFrame;
            return true;
        }

        private static float? NoteExpression(UNote note, string abbr) {
            foreach (var exp in note.phonemeExpressions) {
                if ((exp.descriptor?.abbr == abbr || exp.abbr == abbr) && (exp.index ?? 0) == 0) {
                    return exp.value;
                }
            }
            return null;
        }

        /// <summary>DYN shapes the already mixed output in dB like it does for VST3.</summary>
        private static void ApplyDynamics(UVoicePart part, TimeAxis axis, double offsetMs, int frames, float[] stereo) {
            UCurve? dyn = part.curves.FirstOrDefault(c => c != null && c.abbr == Format.Ustx.DYN && c.xs.Count > 0);
            if (dyn == null || frames == 0) {
                return;
            }
            int lastValue = int.MinValue;
            double gain = 1.0;
            for (int frame = 0; frame < frames; ++frame) {
                double ms = offsetMs + frame * 1000.0 / SampleRate;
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

        /// <summary>Lists the VST2 plug-in's native parameters (normalized 0..1).</summary>
        public List<InstrumentParameterInfo> GetParameters() {
            var list = new List<InstrumentParameterInfo>();
            foreach (var p in plugin.Parameters) {
                string title = (p.Title ?? string.Empty).Trim();
                string shortTitle = (p.ShortTitle ?? string.Empty).Trim();
                string name = title.Length > 0 ? title : shortTitle.Length > 0 ? shortTitle : $"Parameter {p.Id}";
                list.Add(new InstrumentParameterInfo {
                    Id = p.Id.ToString(CultureInfo.InvariantCulture),
                    NumericId = p.Id,
                    Name = name,
                    Units = (p.Units ?? string.Empty).Trim(),
                    DefaultValue = Math.Clamp(p.DefaultValue, 0.0, 1.0),
                    StepCount = Math.Max(0, p.StepCount),
                    IsAutomatable = true,
                });
            }
            return list;
        }

        /// <summary>
        /// Applies stored normalized parameter values before processing. For Ample
        /// Sound plug-ins, Auto Legato defaults to off unless a value is stored;
        /// the plug-in's 0.5 default otherwise drops notes in stacked chords.
        /// </summary>
        public void SetParameters(IReadOnlyDictionary<string, double>? values, UInstrument? instrument = null) {
            if (values != null) {
                foreach (var kv in values) {
                    if (!uint.TryParse(kv.Key, NumberStyles.None, CultureInfo.InvariantCulture, out uint id)) {
                        continue;
                    }
                    plugin.SetParameter(id, Math.Clamp(kv.Value, 0.0, 1.0));
                }
            }
            if (instrument == null || !InstrumentParameterService.IsAmpleSound(instrument)) {
                return;
            }
            try {
                var legato = GetParameters().FirstOrDefault(p =>
                    string.Equals(p.Name, InstrumentParameterService.AutoLegatoParameterName, StringComparison.OrdinalIgnoreCase));
                if (legato != null && (values == null || !values.ContainsKey(legato.Id))) {
                    plugin.SetParameter(legato.NumericId, 0.0);
                }
            } catch (Exception e) {
                Log.Warning(e, "Could not apply Ample Sound Auto Legato compatibility default for {Name}", Name);
            }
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

    /// <summary>Renderer facade for VST2 instrument tracks.</summary>
    public static class Vst2InstrumentRenderer {
        // VST2 modules are loaded in-process; serializing host work avoids
        // overlapping pre-render/playback requests touching module globals.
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
            estimatedLengthMs = Math.Max(1.0, endMs - offsetMs + 2400.0);
            return true;
        }

        /// <summary>Enumerates the plug-in's native parameters for the properties dialog.</summary>
        public static InstrumentParameterSnapshot DescribeParameters(UInstrument instrument) {
            lock (HostLock) {
                var host = Vst2InstrumentHost.TryCreate(instrument, out string error);
                if (host == null) {
                    return new InstrumentParameterSnapshot {
                        SupportsNativeParameters = false,
                        Status = $"VST2 parameters unavailable: {error}",
                    };
                }
                try {
                    var parameters = host.GetParameters();
                    return new InstrumentParameterSnapshot {
                        Parameters = parameters,
                        SupportsNativeParameters = parameters.Count > 0,
                        Status = parameters.Count > 0
                            ? $"VST2 native parameters ({parameters.Count}) — edits are saved with the project and applied on render."
                            : "This VST2 plug-in exposes no editable parameters.",
                    };
                } catch (Exception e) {
                    Log.Warning(e, "Could not read VST2 parameters for {Instrument}", instrument.Name);
                    return new InstrumentParameterSnapshot {
                        SupportsNativeParameters = false,
                        Status = $"VST2 parameters unavailable: {e.Message}",
                    };
                } finally {
                    host.Dispose();
                }
            }
        }

        public static bool TryRenderPart(UProject project, UTrack track, UVoicePart part, UInstrument instrument, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            lock (HostLock) {
                var host = Vst2InstrumentHost.TryCreate(instrument, out string error);
                if (host == null) {
                    Log.Warning("VST2 host could not render '{Instrument}': {Error}", instrument.Name, error);
                    return false;
                }
                try {
                    host.SetParameters(track.InstrumentParams, instrument);
                    host.ApplyStoredState(track);
                    if (!host.Render(project, part, out var pcm, out int frames, out double offsetMs, track.InstrumentAutomation)) {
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
