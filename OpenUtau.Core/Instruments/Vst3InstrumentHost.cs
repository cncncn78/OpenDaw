using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenUtau.Core.Ustx;
using Serilog;
using Vst3HostSharp;
using Vst3Event = Vst3HostSharp.Event;

namespace OpenUtau.Core.Instruments {
    /// <summary>Metadata read from a .vst3 bundle installed in the OpenDaw Instruments folder.</summary>
    public sealed class Vst3BundleInfo {
        public string BundlePath { get; init; } = string.Empty;
        public string InnerPath { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Vendor { get; init; } = string.Empty;
        public string Version { get; init; } = string.Empty;
        /// <summary>True when moduleinfo declares an Instrument/Synth audio class.</summary>
        public bool IsInstrument { get; init; }
        /// <summary>True when moduleinfo declares an Fx audio class (effect, not instrument).</summary>
        public bool IsEffect { get; init; }
        /// <summary>False when moduleinfo.json is missing, in which case the host probes after load.</summary>
        public bool HasModuleInfo { get; init; }
        /// <summary>CID (32 hex digits) of the Audio Module class from moduleinfo.json; empty when unknown.</summary>
        public string ClassId { get; init; } = string.Empty;
        public string Error { get; init; } = string.Empty;
    }

    /// <summary>
    /// Reads a VST3 bundle without loading its code. The bundle is expected in
    /// the OpenDaw Instruments folder; the system VST3 directory is deliberately
    /// not scanned, so every hosted plug-in was installed by the user.
    /// </summary>
    public static class Vst3BundleInspector {
        private static readonly string[] InstrumentSubCategories = {
            "Instrument", "Synth", "Sampler", "Piano", "Organ", "Drum", "Guitar", "Bass",
        };

        public static Vst3BundleInfo Inspect(string bundlePath) {
            if (string.IsNullOrWhiteSpace(bundlePath)) {
                return new Vst3BundleInfo { Error = "empty VST3 path" };
            }
            string full;
            try {
                full = Path.GetFullPath(bundlePath);
            } catch (Exception e) {
                return new Vst3BundleInfo { Error = e.Message };
            }
            bool isDir = Directory.Exists(full);
            bool isFile = File.Exists(full);
            if (!isDir && !isFile) {
                return new Vst3BundleInfo { BundlePath = full, Error = "VST3 bundle not found" };
            }
            string stem = Path.GetFileNameWithoutExtension(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string inner = string.Empty;
            string moduleInfo = string.Empty;
            if (isDir) {
                string winDir = Path.Combine(full, "Contents", "x86_64-win");
                if (Directory.Exists(winDir)) {
                    var candidates = Directory.GetFiles(winDir, "*.vst3");
                    inner = candidates.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase))
                        ?? candidates.FirstOrDefault()
                        ?? string.Empty;
                }
                moduleInfo = Path.Combine(full, "Contents", "Resources", "moduleinfo.json");
            } else {
                inner = full;
            }
            string name = stem;
            string vendor = "Third-party";
            string version = string.Empty;
            bool isInstrument = false;
            bool isEffect = false;
            bool hasModuleInfo = false;
            string classId = string.Empty;
            if (!string.IsNullOrEmpty(moduleInfo) && File.Exists(moduleInfo)) {
                try {
                    using var doc = JsonDocument.Parse(File.ReadAllText(moduleInfo), new JsonDocumentOptions {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Skip,
                    });
                    var root = doc.RootElement;
                    if (TryGetString(root, "Name", out var moduleName) && !string.IsNullOrWhiteSpace(moduleName)) {
                        name = moduleName;
                    }
                    if (root.TryGetProperty("Factory Info", out var factory) &&
                        TryGetString(factory, "Vendor", out var factoryVendor) && !string.IsNullOrWhiteSpace(factoryVendor)) {
                        vendor = factoryVendor;
                    }
                    if (TryGetString(root, "Version", out var moduleVersion) && !string.IsNullOrWhiteSpace(moduleVersion)) {
                        version = moduleVersion;
                    }
                    if (root.TryGetProperty("Classes", out var classes) && classes.ValueKind == JsonValueKind.Array) {
                        bool sawAudioClass = false;
                        foreach (var cls in classes.EnumerateArray()) {
                            string category = TryGetString(cls, "Category", out var c) ? c : string.Empty;
                            if (!category.Contains("Audio Module", StringComparison.OrdinalIgnoreCase) &&
                                !category.Contains("Instrument", StringComparison.OrdinalIgnoreCase)) {
                                continue;
                            }
                            sawAudioClass = true;
                            if (string.IsNullOrEmpty(classId) && TryGetString(cls, "CID", out var cid) && !string.IsNullOrWhiteSpace(cid)) {
                                classId = cid.Trim();
                            }
                            if (cls.TryGetProperty("Sub Categories", out var subs) && subs.ValueKind == JsonValueKind.Array) {
                                foreach (var sub in subs.EnumerateArray()) {
                                    string s = sub.GetString() ?? string.Empty;
                                    if (InstrumentSubCategories.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase))) {
                                        isInstrument = true;
                                    }
                                    if (s.Contains("Fx", StringComparison.OrdinalIgnoreCase)) {
                                        isEffect = true;
                                    }
                                }
                            }
                        }
                        hasModuleInfo = sawAudioClass;
                    }
                } catch (Exception e) {
                    Log.Warning(e, "Failed to read VST3 moduleinfo for {Path}", full);
                }
            }
            if (string.IsNullOrEmpty(inner)) {
                return new Vst3BundleInfo {
                    BundlePath = full,
                    Name = name,
                    Vendor = vendor,
                    Version = version,
                    HasModuleInfo = hasModuleInfo,
                    ClassId = classId,
                    IsInstrument = isInstrument,
                    IsEffect = isEffect,
                    Error = "no Windows x86_64 VST3 binary in bundle",
                };
            }
            return new Vst3BundleInfo {
                BundlePath = full,
                InnerPath = inner,
                Name = name,
                Vendor = vendor,
                Version = version,
                HasModuleInfo = hasModuleInfo,
                ClassId = classId,
                IsInstrument = isInstrument,
                IsEffect = isEffect,
            };
        }

        private static bool TryGetString(JsonElement element, string property, out string value) {
            value = string.Empty;
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var prop) &&
                prop.ValueKind == JsonValueKind.String) {
                value = prop.GetString() ?? string.Empty;
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// A hosted VST3 instrument instance. Audio is rendered offline in blocks of
    /// 256 frames with the same sample rate as the OpenDaw transport (44.1 kHz);
    /// note on/off events are placed at sample-accurate offsets and the stereo
    /// output is returned to the instrument renderer.
    /// </summary>
    public sealed class Vst3InstrumentHost : IDisposable {
        public const int BlockSize = 256;
        public const int SampleRate = 44100;

        private readonly Vst3Plugin plugin;
        private readonly int pluginId;

        public string Name { get; }
        public int OutputChannelCount { get; }

        private Vst3InstrumentHost(Vst3Plugin plugin, int pluginId, Vst3BundleInfo info) {
            this.plugin = plugin;
            this.pluginId = pluginId;
            Name = info.Name;
            var mpd = plugin.AudioProcessor!.managedProcessData;
            OutputChannelCount = mpd.OutputChannelCounts.Length > 0 ? mpd.OutputChannelCounts[0] : 2;
        }

        public static bool IsSupported => OperatingSystem.IsWindows();
        private static bool nativeLoggingConfigured;

        private static void ConfigureNativeLogging() {
            if (nativeLoggingConfigured) {
                return;
            }
            try {
                Directory.CreateDirectory(PathManager.Inst.LogsPath);
                Logging.SetOutputLogPath(PathManager.Inst.LogsPath);
                nativeLoggingConfigured = true;
            } catch (Exception) {
                // Native host logging is diagnostic only; playback must not depend on it.
            }
        }

        public static Vst3InstrumentHost? TryCreate(UInstrument instrument, out string error) {
            error = string.Empty;
            if (!IsSupported) {
                error = "VST3 hosting is enabled on Windows in this build.";
                return null;
            }
            ConfigureNativeLogging();
            var info = Vst3BundleInspector.Inspect(instrument.Path);
            if (!string.IsNullOrEmpty(info.Error)) {
                error = info.Error;
                return null;
            }
            if (info.HasModuleInfo && !info.IsInstrument) {
                error = $"{info.Name} is a VST3 effect, not an instrument.";
                return null;
            }
            Vst3Plugin? plugin = null;
            try {
                plugin = new Vst3Plugin(info.InnerPath) {
                    PluginType = StructsAndEnums.VstType.VstInstrument,
                };
                plugin.InitializePlugin(BlockSize, SampleRate, IntPtr.Zero);
                var ap = plugin.AudioProcessor;
                if (ap == null) {
                    error = $"{info.Name} did not initialize an audio processor.";
                    plugin.Dispose();
                    return null;
                }
                if (plugin.OutputBussesCount < 1 || ap.managedProcessData.OutputChannelCounts.Length == 0) {
                    error = $"{info.Name} has no audio output bus.";
                    plugin.Dispose();
                    return null;
                }
                // Some bundles omit moduleinfo. In that case a zero-input audio
                // processor is the best available signal that this is an instrument.
                if (!info.HasModuleInfo && plugin.InputBussesCount > 0) {
                    error = $"{info.Name} looks like an audio effect (it has an audio input bus), not an instrument.";
                    plugin.Dispose();
                    return null;
                }
                int id = (int)(typeof(Vst3Plugin)
                    .GetField("myPluginId", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?.GetValue(plugin) ?? -1);
                if (id < 0) {
                    error = "could not get the native VST3 instance id.";
                    plugin.Dispose();
                    return null;
                }
                var host = new Vst3InstrumentHost(plugin, id, info);
                if (!host.Activate()) {
                    error = $"{info.Name} could not be activated for playback.";
                    host.Dispose();
                    return null;
                }
                return host;
            } catch (Exception e) {
                error = e.Message;
                Log.Warning(e, "VST3 host failed to load {Path}", instrument.Path);
                try {
                    plugin?.Dispose();
                } catch (Exception) {
                }
                return null;
            }
        }

        private bool Activate() {
            for (int bus = 0; bus < plugin.OutputBussesCount; ++bus) {
                try {
                    plugin.ActivateBus(MediaType.kAudio, BusDirection.kOutput, bus, true);
                } catch (Exception e) {
                    Log.Warning(e, "VST3 activate audio output bus {Bus} failed for {Name}", bus, Name);
                }
            }
            int eventBuses = plugin.GetBusCount(MediaType.kEvent, BusDirection.kInput);
            for (int bus = 0; bus < eventBuses; ++bus) {
                try {
                    Native.ActivateBus(pluginId, (int)MediaType.kEvent, (int)BusDirection.kInput, bus, 1);
                } catch (Exception e) {
                    Log.Warning(e, "VST3 activate event input bus {Bus} failed for {Name}", bus, Name);
                }
            }
            int r = plugin.AudioProcessor!.SetProcessing(true);
            if (r != 0) {
                Log.Warning("VST3 SetProcessing(true) returned {Result} for {Name}", r, Name);
            }
            return true;
        }

        /// <summary>
        /// Renders the notes of one part. Returns interleaved stereo float32 frames
        /// in <paramref name="pcm"/>; <paramref name="frames"/> counts frames (not
        /// interleaved values).
        /// </summary>
        public bool Render(UProject project, UVoicePart part, UInstrument instrument, out float[] pcm, out int frames, out double offsetMs, IReadOnlyDictionary<string, List<UAutomationPoint>>? automation = null) {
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
            // Give hosted instruments a generous release tail; it is trimmed below.
            const double tailMs = 2200.0;
            int totalFrames = Math.Max(1, (int)Math.Ceiling((endMs - offsetMs + tailMs) * SampleRate / 1000.0));
            var raw = new float[totalFrames * 2];

            // Build a sample-accurate event timeline. Note ids identify overlapping
            // notes with the same pitch for plug-ins that support VST3 note ids.
            var events = new List<(int sample, Vst3Event ev)>();
            int noteId = 1;
            var curves = new Dictionary<string, UCurve>(StringComparer.OrdinalIgnoreCase);
            foreach (var curve in part.curves) {
                if (curve != null && !string.IsNullOrEmpty(curve.abbr) && curve.xs.Count > 0) {
                    curves[curve.abbr] = curve;
                }
            }
            foreach (var note in notes) {
                double noteStartMs = axis.TickPosToMsPos(part.position + note.position);
                double noteEndMs = axis.TickPosToMsPos(part.position + note.End);
                int onSample = Math.Max(0, (int)Math.Round((noteStartMs - offsetMs) * SampleRate / 1000.0));
                int offSample = Math.Max(onSample + 1, (int)Math.Round((noteEndMs - offsetMs) * SampleRate / 1000.0));
                int pitch = Math.Clamp(note.tone, 0, 127);
                float vel = Math.Clamp(InstrumentRenderer.NoteVelocity(part, note, curves), 1f, 200f) / 127f;
                vel = Math.Clamp(vel, 0.01f, 1f);
                float tuningCents = note.tuning;
                float? shift = NoteExpression(note, "shft");
                if (shift.HasValue) {
                    tuningCents += shift.Value * 100f;
                }
                // ppqPosition is the host tempo/beat context of a VST3 event. Some
                // tempo-aware instruments (e.g. Instrument X) use it to align their
                // internal transport; leaving it at 0 made them run at a wrong BPM.
                double quarter = Math.Max(1, project.resolution);
                double onPpq = (part.position + note.position) / quarter;
                double offPpq = (part.position + note.End) / quarter;
                var on = EventFactory.CreateNoteOnEvent(pitch, vel, channel: 0, busIndex: 0, sampleOffset: 0, noteId: noteId);
                on.flags = 1; // kIsLive; required by some plug-ins to accept the event.
                on.noteOn.tuning = tuningCents;
                on.ppqPosition = onPpq;
                events.Add((onSample, on));
                var off = EventFactory.CreateNoteOffEvent(pitch, 0f, channel: 0, busIndex: 0, sampleOffset: 0, noteId: noteId);
                off.flags = 1;
                off.ppqPosition = offPpq;
                events.Add((offSample, off));
                ++noteId;
            }
            events.Sort((a, b) => {
                int c = a.sample.CompareTo(b.sample);
                if (c != 0) {
                    return c;
                }
                // Note-offs first so a repeated pitch can be retriggered at the same sample.
                return TypeOrder(a.ev).CompareTo(TypeOrder(b.ev));
            });

            var ap = plugin.AudioProcessor!;
            var mpd = ap.managedProcessData;
            if (mpd.SymbolicSampleSize != (int)SymbolicSampleSizes.Sample32) {
                Log.Warning("VST3 {Name} uses a non-float32 processing mode; hosting it is not supported.", Name);
                return false;
            }
            // This host is used for offline instrument rendering (pre-render / export),
            // not for the realtime audio callback. Tell the plug-in so it can use its
            // offline/non-realtime path and avoid realtime safety throttling.
            try {
                mpd.ProcessMode = 2; // kOffline
            } catch {
            }
            var automationLanes = InstrumentAutomation.BuildLanes(automation);
            int eventIndex = 0;
            for (int blockStart = 0; blockStart < totalFrames; blockStart += BlockSize) {
                int blockFrames = Math.Min(BlockSize, totalFrames - blockStart);
                if (automationLanes.Count > 0) {
                    int autoTick = project.timeAxis.MsPosToTickPos(offsetMs + blockStart * 1000.0 / SampleRate);
                    InstrumentAutomation.ApplyAt(automationLanes, autoTick, (id, value) => plugin.SetParameterNormalized(id, value));
                }
                while (eventIndex < events.Count && events[eventIndex].sample < blockStart + blockFrames) {
                    var (sample, ev) = events[eventIndex];
                    ev.sampleOffset = sample - blockStart;
                    if (ev.sampleOffset < 0) {
                        ev.sampleOffset = 0;
                    }
                    if (ev.sampleOffset >= BlockSize) {
                        ev.sampleOffset = BlockSize - 1;
                    }
                    int r = ap.AddEvent(ref ev);
                    if (r != 0) {
                        Log.Warning("VST3 {Name} rejected event type {Type} at sample {Sample} (result {Result}).",
                            Name, ev.type, sample, r);
                    }
                    ++eventIndex;
                }
                ap.PerformProcessData();
                var bus = mpd.Outputs.Length > 0 ? mpd.Outputs[0] : null;
                var channels = bus?.ChannelBuffers32;
                if (channels == null || channels.Length == 0) {
                    continue;
                }
                var left = channels[0];
                var right = channels.Length > 1 ? channels[1] : channels[0];
                for (int i = 0; i < blockFrames; ++i) {
                    raw[(blockStart + i) * 2] = left[i];
                    raw[(blockStart + i) * 2 + 1] = right[i];
                }
            }
            // Note-off releases are rendered in the tail; consume any remaining events.
            while (eventIndex < events.Count) {
                var (_, ev) = events[eventIndex];
                ev.sampleOffset = 0;
                ap.AddEvent(ref ev);
                ++eventIndex;
            }

            // Trim trailing silence, keeping 50 ms so short releases are not cut off.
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
            ApplyDynamics(part, curves, axis, offsetMs, lastFrame, result);
            pcm = result;
            frames = lastFrame;
            return true;
        }

        private static int TypeOrder(Vst3Event ev) {
            // kNoteOffEvent before kNoteOnEvent at the same sample.
            return ev.type == 1 ? 0 : 1;
        }

        private static float? NoteExpression(UNote note, string abbr) {
            foreach (var exp in note.phonemeExpressions) {
                if ((exp.descriptor?.abbr == abbr || exp.abbr == abbr) && (exp.index ?? 0) == 0) {
                    return exp.value;
                }
            }
            return null;
        }

        /// <summary>
        /// DYN is the one expression curve that can be applied to an already mixed
        /// plug-in output: it shapes the track's level in dB without touching pitch.
        /// Per-note OpenDaw flags and pitch curves belong to the built-in synth.
        /// </summary>
        private static void ApplyDynamics(UVoicePart part, Dictionary<string, UCurve> curves,
                TimeAxis axis, double offsetMs, int frames, float[] stereo) {
            if (!curves.TryGetValue(Format.Ustx.DYN, out var dyn) || frames == 0) {
                return;
            }
            float lastGain = -1f;
            double gain = 1.0;
            for (int frame = 0; frame < frames; ++frame) {
                double ms = offsetMs + frame * 1000.0 / SampleRate;
                int localTick = axis.MsPosToTickPos(ms) - part.position;
                int value = dyn.Sample(localTick);
                if (value != lastGain) {
                    lastGain = value;
                    double db = Math.Clamp(value / 10.0, -40.0, 14.0);
                    gain = Math.Pow(10.0, db / 20.0);
                }
                stereo[frame * 2] *= (float)gain;
                stereo[frame * 2 + 1] *= (float)gain;
            }
        }

        /// <summary>
        /// Applies host project timing/expansion state for plug-ins that keep their
        /// own project inside the VST3 state (Instrument X). No-op for other plug-ins.
        /// </summary>
        /// <summary>
        /// Applies the plug-in state/preset stored on the track (VST3 component state).
        /// Returns true when no state is stored or it was applied; a bad/foreign state
        /// is logged and the plug-in keeps its defaults so rendering never fails.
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
                Log.Warning(e, "Could not apply stored VST3 state for {Name}; using defaults", Name);
                return false;
            }
        }

        public bool ApplyInstrumentState(UProject project, UTrack track) {
            if (!InstrumentXSupport.IsInstrumentXTrack(track)) {
                return false;
            }
            bool applied = InstrumentXSupport.TryApplyState(plugin, project, track, SampleRate);
            if (!applied) {
                Log.Warning("Could not apply Instrument X state for {Name}; rendering with the plug-in's current state.", Name);
            }
            return applied;
        }

        /// <summary>Lists editable native parameters (hidden/read-only/program-change/bypass entries are skipped).</summary>
        public List<InstrumentParameterInfo> GetParameters() {
            var list = new List<InstrumentParameterInfo>();
            int count = plugin.GetParameterCount();
            for (int i = 0; i < count; ++i) {
                var info = plugin.GetParameterInfo(i);
                if (info == null) {
                    continue;
                }
                var flags = info.Flags;
                if ((flags & ManagedParameterInfo.ParameterFlags.IsHidden) != 0
                    || (flags & ManagedParameterInfo.ParameterFlags.IsReadOnly) != 0
                    || (flags & ManagedParameterInfo.ParameterFlags.IsProgramChange) != 0
                    || (flags & ManagedParameterInfo.ParameterFlags.IsBypass) != 0) {
                    continue;
                }
                string title = (info.Title ?? string.Empty).Trim();
                string shortTitle = (info.ShortTitle ?? string.Empty).Trim();
                string name = title.Length > 0 ? title : shortTitle.Length > 0 ? shortTitle : $"Parameter {info.Id}";
                // Instrument X exposes thousands of MIDI-CC pseudo parameters; they are
                // MIDI input mappings, not playable synth parameters, and would make the
                // properties dialog far too heavy. Keep real plug-in parameters only.
                if (name.StartsWith("MIDI CC ", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                list.Add(new InstrumentParameterInfo {
                    Id = info.Id.ToString(CultureInfo.InvariantCulture),
                    NumericId = info.Id,
                    Name = name,
                    Units = (info.Units ?? string.Empty).Trim(),
                    DefaultValue = Math.Clamp(info.DefaultNormalizedValue, 0.0, 1.0),
                    StepCount = Math.Max(0, info.StepCount),
                    IsAutomatable = (flags & ManagedParameterInfo.ParameterFlags.CanAutomate) != 0,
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
                    plugin.SetParameterNormalized(id, Math.Clamp(kv.Value, 0.0, 1.0));
                }
            }
            if (instrument == null || !InstrumentParameterService.IsAmpleSound(instrument)) {
                return;
            }
            try {
                var legato = GetParameters().FirstOrDefault(p =>
                    string.Equals(p.Name, InstrumentParameterService.AutoLegatoParameterName, StringComparison.OrdinalIgnoreCase));
                if (legato != null && (values == null || !values.ContainsKey(legato.Id))) {
                    plugin.SetParameterNormalized(legato.NumericId, 0.0);
                }
            } catch (Exception e) {
                Log.Warning(e, "Could not apply Ample Sound Auto Legato compatibility default for {Name}", Name);
            }
        }

        public void Dispose() {
            try {
                plugin.AudioProcessor?.SetProcessing(false);
            } catch (Exception) {
            }
            try {
                plugin.Dispose();
            } catch (Exception e) {
                Log.Warning(e, "VST3 dispose failed for {Name}", Name);
            }
        }

        private static class Native {
            [DllImport("Vst3Pont", CallingConvention = CallingConvention.Cdecl)]
            public static extern int ActivateBus(int pluginId, int mediaType, int busDirection, int index, byte state);
        }
    }

    /// <summary>Renderer facade for instrument tracks whose sound source is a VST3 plug-in.</summary>
    public static class Vst3InstrumentRenderer {
        // Vst3HostSharp keeps its native plug-in registry in process-wide statics
        // and is not thread-safe. Pre-render, playback cache refills and direct
        // renders can overlap, so all hosting work is serialized here.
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

        // Worker-daemon only: keep VST3 plug-in instances alive across chunks, requests
        // and render passes (DAW-style plugin instance persistence). Disabled in the
        // editor process / tests, where each render owns its host.
        public static bool HostCacheEnabled { get; set; }
        private static readonly Dictionary<string, Vst3InstrumentHost> hostCache = new(StringComparer.Ordinal);
        private static readonly Queue<string> hostCacheOrder = new();
        private const int HostCacheLimit = 8;
        private static readonly object hostCacheLock = new object();

        private static string BuildHostCacheKey(UProject project, UTrack track, UInstrument instrument) {
            var sb = new System.Text.StringBuilder(256);
            sb.Append(instrument.Path ?? string.Empty).Append('|').Append(track.InstrumentId ?? string.Empty)
              .Append('|').Append(track.InstrumentPreset ?? string.Empty).Append('|').Append(project.EndTick)
              .Append("|state:").Append(track.InstrumentState ?? string.Empty);
            if (track.InstrumentParams != null) {
                foreach (var kv in track.InstrumentParams.OrderBy(k => k.Key, StringComparer.Ordinal)) {
                    sb.Append('|').Append(kv.Key).Append('=').Append(kv.Value.ToString("R"));
                }
            }
            foreach (var tempo in project.tempos.OrderBy(t => t.position)) {
                sb.Append("|t").Append(tempo.position).Append('=').Append(tempo.bpm.ToString("R"));
            }
            foreach (var sig in project.timeSignatures.OrderBy(s => s.barPosition)) {
                sb.Append("|m").Append(sig.barPosition).Append('=').Append(sig.beatPerBar).Append('/').Append(sig.beatUnit);
            }
            return sb.ToString();
        }

        private static Vst3InstrumentHost? AcquireHost(UProject project, UTrack track, UInstrument instrument, out bool reused) {
            reused = false;
            if (!HostCacheEnabled) {
                return Vst3InstrumentHost.TryCreate(instrument, out _);
            }
            string key = BuildHostCacheKey(project, track, instrument);
            lock (hostCacheLock) {
                if (hostCache.TryGetValue(key, out var cached)) {
                    reused = true;
                    return cached;
                }
            }
            var host = Vst3InstrumentHost.TryCreate(instrument, out _);
            if (host == null) {
                return null;
            }
            lock (hostCacheLock) {
                if (hostCache.TryGetValue(key, out var raced)) {
                    host.Dispose();
                    reused = true;
                    return raced;
                }
                hostCache[key] = host;
                hostCacheOrder.Enqueue(key);
                while (hostCacheOrder.Count > HostCacheLimit) {
                    string victim = hostCacheOrder.Dequeue();
                    if (hostCache.Remove(victim, out var old)) {
                        try { old.Dispose(); } catch { }
                    }
                }
            }
            return host;
        }

        /// <summary>Enumerates the plug-in's native parameters for the properties dialog.</summary>
        public static InstrumentParameterSnapshot DescribeParameters(UInstrument instrument) {
            lock (HostLock) {
                var host = Vst3InstrumentHost.TryCreate(instrument, out string error);
                if (host == null) {
                    return new InstrumentParameterSnapshot {
                        SupportsNativeParameters = false,
                        Status = $"VST3 parameters unavailable: {error}",
                    };
                }
                try {
                    var parameters = host.GetParameters();
                    return new InstrumentParameterSnapshot {
                        Parameters = parameters,
                        SupportsNativeParameters = parameters.Count > 0,
                        Status = parameters.Count > 0
                            ? $"VST3 native parameters ({parameters.Count}) 鈥?edits are saved with the project and applied on render."
                            : "This VST3 plug-in exposes no editable parameters.",
                    };
                } catch (Exception e) {
                    Log.Warning(e, "Could not read VST3 parameters for {Instrument}", instrument.Name);
                    return new InstrumentParameterSnapshot {
                        SupportsNativeParameters = false,
                        Status = $"VST3 parameters unavailable: {e.Message}",
                    };
                } finally {
                    host.Dispose();
                }
            }
        }

        /// <summary>
        /// Renders several note-group chunks with ONE plug-in instance: the VST3 host
        /// is created, parameterized and state-patched once, then each chunk part is
        /// rendered into its own PCM. Used by the worker for sub-part chunk caching so
        /// expensive instruments (Instrument X, large VST3s) are not re-instantiated
        /// for every chunk.
        /// </summary>
        public static bool TryRenderChunks(UProject project, UTrack track, UInstrument instrument,
                IReadOnlyList<UVoicePart> chunkParts, out List<InstrumentPartAudio> audios) {
            audios = new List<InstrumentPartAudio>();
            lock (HostLock) {
                var host = AcquireHost(project, track, instrument, out bool hostReused);
                if (host == null) {
                    Log.Warning("VST3 host could not render '{Instrument}'", instrument.Name);
                    return false;
                }
                try {
                    host.SetParameters(track.InstrumentParams, instrument);
                    host.ApplyStoredState(track);
                    host.ApplyInstrumentState(project, track);
                    foreach (var part in chunkParts) {
                        if (!host.Render(project, part, instrument, out var pcm, out int frames, out double offsetMs, track.InstrumentAutomation)) {
                            return false;
                        }
                        audios.Add(new InstrumentPartAudio {
                            Pcm = pcm,
                            Channels = 2,
                            OffsetMs = offsetMs,
                            DurationMs = frames * 1000.0 / InstrumentRenderer.SampleRate,
                        });
                    }
                    return true;
                } catch (Exception e) {
                    Log.Error(e, "VST3 host failed to render chunks of '{Instrument}'", instrument.Name);
                    return false;
                } finally {
                    if (!hostReused) {
                        host.Dispose();
                    }
                }
            }
        }

        public static bool TryRenderPart(UProject project, UTrack track, UVoicePart part, UInstrument instrument, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            lock (HostLock) {
                var host = AcquireHost(project, track, instrument, out bool hostReused);
                if (host == null) {
                    Log.Warning("VST3 host could not render '{Instrument}'", instrument.Name);
                    return false;
                }
                try {
                    host.SetParameters(track.InstrumentParams, instrument);
                    host.ApplyStoredState(track);
                    host.ApplyInstrumentState(project, track);
                    if (!host.Render(project, part, instrument, out var pcm, out int frames, out double offsetMs, track.InstrumentAutomation)) {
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
                    Log.Error(e, "VST3 host failed to render '{Instrument}'", instrument.Name);
                    return false;
                } finally {
                    if (!hostReused) {
                        host.Dispose();
                    }
                }
            }
        }
    }
}

