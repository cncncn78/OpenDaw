using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenUtau.Core.Doc;
using Serilog;
using Vst3HostSharp;
using Vst3Event = Vst3HostSharp.Event;

namespace OpenUtau.Core.Instruments {
    /// <summary>Metadata read from a .vst3 bundle installed in the DAWNOU Instruments folder.</summary>
    public sealed class Vst3BundleInfo {
        public string BundlePath { get; init; } = string.Empty;
        public string InnerPath { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Vendor { get; init; } = string.Empty;
        public string Version { get; init; } = string.Empty;
        /// <summary>True when moduleinfo declares an Instrument/Synth audio class.</summary>
        public bool IsInstrument { get; init; }
        /// <summary>False when moduleinfo.json is missing, in which case the host probes after load.</summary>
        public bool HasModuleInfo { get; init; }
        public string Error { get; init; } = string.Empty;
    }

    /// <summary>
    /// Reads a VST3 bundle without loading its code. The bundle is expected in
    /// the DAWNOU Instruments folder; the system VST3 directory is deliberately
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
                string moduleExt;
                string[] archDirs;
                if (OperatingSystem.IsWindows()) {
                    moduleExt = "*.vst3";
                    archDirs = new[] { Path.Combine(full, "Contents", "x86_64-win") };
                } else if (OperatingSystem.IsMacOS()) {
                    moduleExt = "*.dylib";
                    archDirs = new[] { Path.Combine(full, "Contents", "MacOS") };
                } else {
                    moduleExt = "*.so";
                    archDirs = new[] {
                        Path.Combine(full, "Contents", "x86_64-linux"),
                        Path.Combine(full, "Contents", "aarch64-linux"),
                        Path.Combine(full, "Contents", "arm64-linux"),
                    };
                }
                foreach (var archDir in archDirs) {
                    if (!Directory.Exists(archDir)) {
                        continue;
                    }
                    var candidates = Directory.GetFiles(archDir, moduleExt);
                    inner = candidates.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase))
                        ?? candidates.FirstOrDefault()
                        ?? string.Empty;
                    if (!string.IsNullOrEmpty(inner)) {
                        break;
                    }
                }
                if (string.IsNullOrEmpty(inner)) {
                    // Some bundles put the module directly at the root.
                    var rootCandidates = Directory.GetFiles(full, moduleExt, SearchOption.TopDirectoryOnly);
                    inner = rootCandidates.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase))
                        ?? rootCandidates.FirstOrDefault()
                        ?? string.Empty;
                }
                if (string.IsNullOrEmpty(inner) && OperatingSystem.IsLinux()) {
                    // Also accept a plain .vst3-named module inside the arch directory.
                    foreach (var archDir in archDirs) {
                        if (!Directory.Exists(archDir)) {
                            continue;
                        }
                        var candidates = Directory.GetFiles(archDir, "*.vst3");
                        inner = candidates.FirstOrDefault()
                            ?? string.Empty;
                        if (!string.IsNullOrEmpty(inner)) {
                            break;
                        }
                    }
                }
                moduleInfo = Path.Combine(full, "Contents", "Resources", "moduleinfo.json");
            } else {
                inner = full;
            }
            string name = stem;
            string vendor = "Third-party";
            string version = string.Empty;
            bool isInstrument = false;
            bool hasModuleInfo = false;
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
                            if (cls.TryGetProperty("Sub Categories", out var subs) && subs.ValueKind == JsonValueKind.Array) {
                                foreach (var sub in subs.EnumerateArray()) {
                                    string s = sub.GetString() ?? string.Empty;
                                    if (InstrumentSubCategories.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase))) {
                                        isInstrument = true;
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
                    IsInstrument = isInstrument,
                    Error = "no native VST3 binary in bundle",
                };
            }
            return new Vst3BundleInfo {
                BundlePath = full,
                InnerPath = inner,
                Name = name,
                Vendor = vendor,
                Version = version,
                HasModuleInfo = hasModuleInfo,
                IsInstrument = isInstrument,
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
    /// 256 frames with the same sample rate as the DAWNOU transport (44.1 kHz);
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

        public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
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
            }
        }

        public static Vst3InstrumentHost? TryCreate(UInstrument instrument, out string error) {
            error = string.Empty;
            if (!IsSupported) {
                error = "VST3 hosting is not available on this platform.";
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
        public bool Render(ProjectDoc doc, VoicePartDoc part, UInstrument instrument, out float[] pcm, out int frames, out double offsetMs) {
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

            var events = new List<(int sample, Vst3Event ev)>();
            int noteId = 1;
            foreach (var note in notes) {
                double noteStartMs = axis.TickPosToMsPos(part.Position + note.Position);
                double noteEndMs = axis.TickPosToMsPos(part.Position + note.End);
                int onSample = Math.Max(0, (int)Math.Round((noteStartMs - offsetMs) * SampleRate / 1000.0));
                int offSample = Math.Max(onSample + 1, (int)Math.Round((noteEndMs - offsetMs) * SampleRate / 1000.0));
                int pitch = Math.Clamp(note.Tone, 0, 127);
                float vel = Math.Clamp(note.Velocity, 1, 127) / 127f;
                vel = Math.Clamp(vel, 0.01f, 1f);
                var on = EventFactory.CreateNoteOnEvent(pitch, vel, channel: 0, busIndex: 0, sampleOffset: 0, noteId: noteId);
                on.flags = 1;
                on.noteOn.tuning = note.Tuning;
                events.Add((onSample, on));
                var off = EventFactory.CreateNoteOffEvent(pitch, 0f, channel: 0, busIndex: 0, sampleOffset: 0, noteId: noteId);
                off.flags = 1;
                events.Add((offSample, off));
                ++noteId;
            }
            events.Sort((a, b) => {
                int c = a.sample.CompareTo(b.sample);
                if (c != 0) {
                    return c;
                }
                return TypeOrder(a.ev).CompareTo(TypeOrder(b.ev));
            });

            var ap = plugin.AudioProcessor!;
            var mpd = ap.managedProcessData;
            if (mpd.SymbolicSampleSize != (int)SymbolicSampleSizes.Sample32) {
                Log.Warning("VST3 {Name} uses a non-float32 processing mode; hosting it is not supported.", Name);
                return false;
            }
            int eventIndex = 0;
            for (int blockStart = 0; blockStart < totalFrames; blockStart += BlockSize) {
                int blockFrames = Math.Min(BlockSize, totalFrames - blockStart);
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
            while (eventIndex < events.Count) {
                var (_, ev) = events[eventIndex];
                ev.sampleOffset = 0;
                ap.AddEvent(ref ev);
                ++eventIndex;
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

        private static int TypeOrder(Vst3Event ev) {
            return ev.type == 1 ? 0 : 1;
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

    /// <summary>Renderer facade for tracks whose sound source is a VST3 plug-in.</summary>
    public static class Vst3InstrumentRenderer {
        // Vst3HostSharp keeps its native plug-in registry in process-wide statics
        // and is not thread-safe. Serialize all hosting work.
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
                var host = Vst3InstrumentHost.TryCreate(instrument, out string error);
                if (host == null) {
                    Log.Warning("VST3 host could not render '{Instrument}': {Error}", instrument.Name, error);
                    return false;
                }
                try {
                    if (!host.Render(doc, part, instrument, out var pcm, out int frames, out double offsetMs)) {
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
                    host.Dispose();
                }
            }
        }
    }
}
