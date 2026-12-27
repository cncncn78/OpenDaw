using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// End-to-end checks that the instrument synth is wired into the shared
    /// transport planner: mixdown and per-track export both publish the
    /// synthesized part under its content hash, so playback and export use the same chain
    /// as audio and vocal parts.
    /// </summary>
    public class InstrumentRenderIntegrationTest {
        public InstrumentRenderIntegrationTest() {
            // The shared instrument cache persists across planners; isolate each test.
            InstrumentRenderCache.Clear();
        }

        static ulong HashOf(UProject project, UVoicePart part) {
            return InstrumentRenderCache.ComputeHash(project, project.tracks[part.trackNo], part);
        }

        static (UProject project, UTrack track, UVoicePart part) BuildProject(string instrumentId, string flags) {
            var project = OpenUtau.Core.Format.Ustx.Create();
            var track = project.tracks[2];
            track.InstrumentId = instrumentId;
            track.InstrumentFlags = flags;
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Lead" };
            var note = project.CreateNote(60, 0, 960);
            part.notes.Add(note);
            project.parts.Add(part);
            project.ValidateFull();
            return (project, track, part);
        }

        [Fact]
        public void MixdownPublishesInstrumentPcm() {
            var (project, track, part) = BuildProject("builtin.nova-saw", "g0 B10");
            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            var result = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
            Assert.NotNull(result.Item1);
            Assert.Equal(project.tracks.Count, result.Item2.Count);
            Assert.True(planner.TryGetPhrasePcm(part, HashOf(project, part), out var placement), "instrument PCM was not published under hash 0");
            Assert.True(placement.pcm.Length > InstrumentRenderer.SampleRate / 2, $"expected at least 0.5s of PCM, got {placement.pcm.Length} samples");
            Assert.True(placement.durMs > 500, $"duration {placement.durMs}");
            Assert.True(placement.pcm.Buffer.Any(sample => Math.Abs(sample) > 0.001f), "instrument PCM is silent");
            Assert.True(planner.IsPartReady(part, new ulong[] { HashOf(project, part) }), "instrument part should be marked complete for the DAW gate");
        }

        [Fact]
        public void TrackExportIncludesInstrumentTracks() {
            var (project, track, part) = BuildProject("builtin.velvet-ep", "P88");
            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            var trackMixes = engine.RenderTracks(TaskScheduler.Default, ref cts, planner);
            Assert.Equal(project.tracks.Count, trackMixes.Count);
            Assert.Null(trackMixes[0]);
            Assert.Null(trackMixes[1]);
            Assert.NotNull(trackMixes[2]);
            Assert.True(planner.IsPartReady(part, new ulong[] { HashOf(project, part) }));
            Assert.True(planner.TryGetPhrasePcm(part, HashOf(project, part), out var placement));
            // A rendered track must contain the instrument with non-zero content.
            var buffer = new float[2048];
            int pos = (int)(0.2 * InstrumentRenderer.SampleRate) * 2;
            int read = trackMixes[2]!.Mix(pos, buffer, 0, buffer.Length);
            Assert.True(read > 0);
            Assert.True(buffer.Any(sample => Math.Abs(sample) > 0.0001f), "exported instrument track is silent");
        }

        static string? FindRepoRoot() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null) {
                if (Directory.Exists(Path.Combine(dir.FullName, "tools", "vsttest", "dexed", "Dexed.vst3"))) {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        [Fact]
        public void InstalledVst3InstrumentIsHostedRenderedAndMixed() {
            string? root = FindRepoRoot();
            if (root == null) {
                // The Dexed fixture is an optional local test plug-in; it is never
                // shipped in dist. Without it there is nothing to host in this test.
                return;
            }
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Vst3Pont.dll")),
                "Vst3Pont.dll must be copied next to the test binary for VST3 hosting");
            var manager = InstrumentManager.Inst;
            manager.InstallVst3(Path.Combine(root, "tools", "vsttest", "dexed"));
            var instrument = manager.Instruments.FirstOrDefault(i =>
                i.SourceType == InstrumentSourceType.VST3 && i.Name == "Dexed");
            Assert.NotNull(instrument);
            Assert.True(instrument.IsPlayable, "installed Dexed should be playable");
            Assert.Contains("hosted", instrument.StatusLabel);
            Assert.Contains("VST3", instrument.HeaderSourceLabel);
            Assert.True(File.Exists(Path.Combine(PathManager.Inst.InstrumentsVst3Path, "Dexed.vst3", "Contents", "x86_64-win", "Dexed.vst3")));

            // Native VST3 parameters must be enumerable and editable.
            var vst3Params = InstrumentParameterService.Describe(instrument!);
            Assert.True(vst3Params.SupportsNativeParameters, vst3Params.Status);
            Assert.NotEmpty(vst3Params.Parameters);
            Assert.All(vst3Params.Parameters, p => {
                Assert.InRange(p.DefaultValue, 0.0, 1.0);
                Assert.False(string.IsNullOrWhiteSpace(p.Name));
                Assert.True(uint.TryParse(p.Id, out _), $"parameter id {p.Id} is not numeric");
            });

            var project = OpenUtau.Core.Format.Ustx.Create();
            var track = project.tracks[2];
            track.InstrumentId = instrument!.Id;
            track.InstrumentFlags = "";
            var vst3Pick = vst3Params.Parameters.FirstOrDefault(p => p.StepCount == 0 && p.IsAutomatable)
                ?? vst3Params.Parameters[0];
            track.InstrumentParams[vst3Pick.Id] = vst3Pick.DefaultValue > 0.5 ? 0.2 : 0.8;
            // Automation overrides the static value at block boundaries; rendering
            // must apply the envelope and stay non-silent.
            track.InstrumentAutomation[vst3Pick.Id] = new List<UAutomationPoint> {
                new UAutomationPoint { position = 0, value = 0.25 },
                new UAutomationPoint { position = 960, value = 0.75 },
            };
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Dexed" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            part.notes.Add(project.CreateNote(64, 0, 960));
            part.notes.Add(project.CreateNote(67, 480, 960));
            project.parts.Add(part);
            project.ValidateFull();
            // Polyphonic instrument notes overlap by design; none of them is an error.
            Assert.All(part.notes, n => {
                Assert.False(n.Error, "overlapping instrument note must not be marked as an error");
                Assert.False(n.OverlapError, "overlapping instrument note must not set OverlapError");
            });

            Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var audio),
                "the hosted VST3 instrument did not render");
            Assert.Equal(2, audio.Channels);
            Assert.True(audio.Pcm.Length > 44100, $"expected more than one second of stereo PCM, got {audio.Pcm.Length} values");
            Assert.True(audio.DurationMs > 800, $"duration {audio.DurationMs}");
            float peak = 0;
            double sum = 0;
            int nonZero = 0;
            foreach (float sample in audio.Pcm) {
                Assert.True(float.IsFinite(sample), "hosted VST3 produced a non-finite sample");
                peak = Math.Max(peak, Math.Abs(sample));
                sum += sample * sample;
                if (Math.Abs(sample) > 1e-4f) {
                    nonZero++;
                }
            }
            double rms = audio.Pcm.Length > 0 ? Math.Sqrt(sum / audio.Pcm.Length) : 0;
            Assert.True(peak > 0.01f, $"hosted VST3 output is silent (peak={peak})");
            Assert.True(nonZero > 4410, $"hosted VST3 output is almost empty (nonZero={nonZero})");

            // The same instrument must flow through RenderEngine / MixPlanner as stereo.
            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            var result = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
            Assert.NotNull(result.Item1);
            Assert.True(planner.TryGetPhrasePcm(part, HashOf(project, part), out var placement), "hosted VST3 PCM was not published");
            Assert.Equal(2, placement.channels);
            Assert.True(placement.pcm.Length > 44100);
            Assert.True(planner.IsPartReady(part, new ulong[] { HashOf(project, part) }));
            // The session slot must be declared stereo too. With a mono slot a
            // stereo PCM buffer gets duplicated across twice its length instead
            // of being mixed as interleaved stereo.
            var slots = planner.GetTrackSource(2).CurrentSlots;
            Assert.Single(slots);
            Assert.Equal(2, slots[0].Channels);
            Assert.Equal(audio.Pcm.Length, slots[0].Data!.Length);
            var buffer = new float[4096];
            int read = result.Item1.Mix((int)(0.3 * InstrumentRenderer.SampleRate) * 2, buffer, 0, buffer.Length);
            Assert.True(read > 0);
            Assert.True(buffer.Any(v => Math.Abs(v) > 0.0005f), "VST3 mix is silent");
            Console.WriteLine($"Dexed VST3 rendered: channels={audio.Channels} peak={peak:0.000} rms={rms:0.000} duration={audio.DurationMs:0}ms");
        }

        static void AssertInstrumentAudio(InstrumentPartAudio audio, string label, float minPeak = 0.01f) {
            Assert.Equal(2, audio.Channels);
            Assert.True(audio.Pcm.Length > 44100, $"{label}: expected more than one second of stereo PCM, got {audio.Pcm.Length} values");
            Assert.True(audio.DurationMs > 800, $"{label}: duration {audio.DurationMs}");
            float peak = 0;
            int nonZero = 0;
            foreach (float sample in audio.Pcm) {
                Assert.True(float.IsFinite(sample), $"{label}: non-finite sample");
                peak = Math.Max(peak, Math.Abs(sample));
                if (Math.Abs(sample) > 1e-4f) {
                    nonZero++;
                }
            }
            Assert.True(peak > minPeak, $"{label}: output is silent (peak={peak})");
            Assert.True(nonZero > 4410, $"{label}: output is almost empty (nonZero={nonZero})");
            Console.WriteLine($"{label}: channels={audio.Channels} peak={peak:0.000} duration={audio.DurationMs:0}ms nonzero={nonZero}");
        }

        [Fact]
        public void InstalledVst2InstrumentIsHostedRenderedAndMixed() {
            string? root = FindRepoRoot();
            if (root == null || !File.Exists(Path.Combine(root, "tools", "vsttest", "dexed-vst2", "Dexed.dll"))) {
                return; // optional local VST2 fixture; never shipped in dist
            }
            var manager = InstrumentManager.Inst;
            var result = manager.InstallInstruments(Path.Combine(root, "tools", "vsttest", "dexed-vst2"));
            Assert.Contains(result.Vst2, name => name.Contains("Dexed", StringComparison.OrdinalIgnoreCase));
            var instrument = manager.Instruments.FirstOrDefault(i =>
                i.SourceType == InstrumentSourceType.VST && i.Name == "Dexed");
            Assert.NotNull(instrument);
            Assert.True(instrument!.IsPlayable, "installed VST2 Dexed should be playable");
            Assert.Contains("hosted", instrument.StatusLabel);
            Assert.Contains("VST", instrument.HeaderSourceLabel);
            Assert.True(File.Exists(Path.Combine(PathManager.Inst.InstrumentsVst2Path, "Dexed.dll")));
            Assert.True(manager.Instruments.Any(i => i.SourceType == InstrumentSourceType.VST && i.IsPlayable));

            // Native VST2 parameters must be enumerable and editable.
            var vst2Params = InstrumentParameterService.Describe(instrument);
            Assert.True(vst2Params.SupportsNativeParameters, vst2Params.Status);
            Assert.NotEmpty(vst2Params.Parameters);
            Assert.All(vst2Params.Parameters, p => {
                Assert.InRange(p.DefaultValue, 0.0, 1.0);
                Assert.False(string.IsNullOrWhiteSpace(p.Name));
                Assert.True(uint.TryParse(p.Id, out _), $"parameter id {p.Id} is not numeric");
            });

            var project = OpenUtau.Core.Format.Ustx.Create();
            var track = project.tracks[2];
            track.InstrumentId = instrument.Id;
            track.InstrumentFlags = "";
            var vst2Pick = vst2Params.Parameters.FirstOrDefault(p => p.StepCount == 0)
                ?? vst2Params.Parameters[0];
            track.InstrumentParams[vst2Pick.Id] = vst2Pick.DefaultValue > 0.5 ? 0.2 : 0.8;
            track.InstrumentAutomation[vst2Pick.Id] = new List<UAutomationPoint> {
                new UAutomationPoint { position = 0, value = 0.25 },
                new UAutomationPoint { position = 960, value = 0.75 },
            };
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "VST2 Dexed" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            part.notes.Add(project.CreateNote(64, 0, 960));
            part.notes.Add(project.CreateNote(67, 480, 960));
            project.parts.Add(part);
            project.ValidateFull();
            Assert.All(part.notes, n => {
                Assert.False(n.Error);
                Assert.False(n.OverlapError);
            });
            Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var audio),
                "the hosted VST2 instrument did not render");
            AssertInstrumentAudio(audio, "VST2 Dexed");

            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            var mix = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
            Assert.NotNull(mix.Item1);
            Assert.True(planner.TryGetPhrasePcm(part, HashOf(project, part), out var placement), "VST2 PCM was not published");
            Assert.Equal(2, placement.channels);
            Assert.True(planner.IsPartReady(part, new ulong[] { HashOf(project, part) }));
            var buffer = new float[4096];
            int read = mix.Item1.Mix((int)(0.3 * InstrumentRenderer.SampleRate) * 2, buffer, 0, buffer.Length);
            Assert.True(read > 0);
            Assert.True(buffer.Any(v => Math.Abs(v) > 0.0005f), "VST2 mix is silent");
        }

        [Fact]
        public void InstalledSoundFontIsHostedRenderedAndMixed() {
            string? root = FindRepoRoot();
            if (root == null || !File.Exists(Path.Combine(root, "tools", "vsttest", "sf2", "TimGM6mb.sf2"))) {
                return; // optional local SoundFont fixture; never shipped in dist
            }
            var manager = InstrumentManager.Inst;
            var result = manager.InstallInstruments(Path.Combine(root, "tools", "vsttest", "sf2"));
            Assert.Contains(result.SoundFonts, name => name == "TimGM6mb.sf2");
            var instrument = manager.Instruments.FirstOrDefault(i =>
                i.SourceType == InstrumentSourceType.SoundFont && i.Name == "TimGM6mb");
            Assert.NotNull(instrument);
            Assert.True(instrument!.IsPlayable, "installed TimGM6mb SoundFont should be playable");
            Assert.Contains("hosted", instrument.StatusLabel);
            Assert.Contains("SF2", instrument.HeaderSourceLabel);
            Assert.True(File.Exists(Path.Combine(PathManager.Inst.InstrumentsSoundFontsPath, "TimGM6mb.sf2")));

            var project = OpenUtau.Core.Format.Ustx.Create();
            var track = project.tracks[2];
            track.InstrumentId = instrument.Id;
            track.InstrumentFlags = "";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "SF2 Piano" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            part.notes.Add(project.CreateNote(64, 0, 960));
            part.notes.Add(project.CreateNote(67, 480, 960));
            project.parts.Add(part);
            project.ValidateFull();
            Assert.All(part.notes, n => {
                Assert.False(n.Error);
                Assert.False(n.OverlapError);
            });
            Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var audio),
                "the hosted SoundFont did not render");
            AssertInstrumentAudio(audio, "SF2 TimGM6mb");

            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            var mix = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
            Assert.NotNull(mix.Item1);
            Assert.True(planner.TryGetPhrasePcm(part, HashOf(project, part), out var placement), "SF2 PCM was not published");
            Assert.Equal(2, placement.channels);
            Assert.True(planner.IsPartReady(part, new ulong[] { HashOf(project, part) }));
            var buffer = new float[4096];
            int read = mix.Item1.Mix((int)(0.3 * InstrumentRenderer.SampleRate) * 2, buffer, 0, buffer.Length);
            Assert.True(read > 0);
            Assert.True(buffer.Any(v => Math.Abs(v) > 0.0005f), "SF2 mix is silent");
        }

        static void WriteTestWav(string path, double seconds, double hz = 440) {
            const int sampleRate = 44100;
            int count = (int)(seconds * sampleRate);
            using var stream = File.Create(path);
            using var writer = new BinaryWriter(stream);
            int dataBytes = count * 2;
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataBytes);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(dataBytes);
            for (int i = 0; i < count; ++i) {
                double t = i / (double)sampleRate;
                short value = (short)(Math.Sin(2 * Math.PI * hz * t) * 8000);
                writer.Write(value);
            }
        }

        [Fact]
        public void AudioAndInstrumentTracksShareOneMixdown() {
            // Write next to the test binaries (inside the workspace) rather than
            // the platform temp directory, which can be blocked by sandboxes.
            var wav = Path.Combine(AppContext.BaseDirectory, $"opendaw-test-{Guid.NewGuid():N}.wav");
            WriteTestWav(wav, 0.5);
            try {
                var project = OpenUtau.Core.Format.Ustx.Create();
                var wave = new UWavePart { FilePath = wav, trackNo = 0, position = 0 };
                wave.Load(project);
                project.parts.Add(wave);
                var track = project.tracks[2];
                track.InstrumentId = "builtin.nova-saw";
                var part = new UVoicePart { trackNo = 2, position = 0, Duration = 960, name = "Lead" };
                var note = project.CreateNote(60, 0, 960);
                part.notes.Add(note);
                project.parts.Add(part);
                project.ValidateFull();
                // UWavePart.Load builds its sample buffer asynchronously.
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (wave.Samples == null && DateTime.UtcNow < deadline) {
                    Thread.Sleep(20);
                }
                Assert.NotNull(wave.Samples);

                var engine = new RenderEngine(project);
                var planner = new MixPlanner();
                CancellationTokenSource cts = new CancellationTokenSource();
                var result = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
                Assert.NotNull(result.Item1);
                // Both the audio clip (hash 0) and the instrument synth (content hash)
                // are published, on their own tracks, and the mix has energy.
                Assert.True(planner.TryGetPhrasePcm(wave, 0, out var wavePcm));
                Assert.True(planner.TryGetPhrasePcm(part, HashOf(project, part), out var synthPcm));
                Assert.True(wavePcm.pcm.Length > 0);
                Assert.True(synthPcm.pcm.Length > 0);
                var buffer = new float[4096];
                int read = result.Item1.Mix((int)(0.2 * InstrumentRenderer.SampleRate) * 2, buffer, 0, buffer.Length);
                Assert.True(read > 0);
                Assert.True(buffer.Any(sample => Math.Abs(sample) > 0.001f), "audio + instrument mix is silent");
            } finally {
                try {
                    File.Delete(wav);
                } catch (Exception) {
                    // Not worth failing the test for a temp file.
                }
            }
        }

        [Fact]
        public void EmptyInstrumentPartDoesNotBreakMixdown() {
            var project = OpenUtau.Core.Format.Ustx.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Empty" };
            project.parts.Add(part);
            project.ValidateFull();
            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            var result = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
            Assert.NotNull(result.Item1);
            Assert.False(planner.TryGetPhrasePcm(part, HashOf(project, part), out _));
        }
    }
}
