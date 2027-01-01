using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Render {
    /// <summary>
    /// Regression/perf checks for the content-addressed instrument cache:
    /// unchanged parts must keep their hash, any sound-affecting edit must change
    /// it, and a fresh planner (export, or a new playback pass) must reuse cached
    /// PCM instead of re-rendering the instrument.
    /// </summary>
    public class InstrumentRenderCacheTest {
        public InstrumentRenderCacheTest() {
            // These tests use sentinel hashes (1/2) and expect memory-only eviction;
            // disk persistence is covered separately in InstrumentDiskCacheTest.
            InstrumentRenderCache.DiskCacheEnabled = false;
            InstrumentRenderCache.Clear();
            InstrumentRenderCache.MaxBytes = InstrumentRenderCache.DefaultMaxBytes;
        }

        static (UProject project, UTrack track, UVoicePart part) BuildProject() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            track.InstrumentFlags = "g0 B10";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Lead" };
            var note = project.CreateNote(60, 0, 960);
            note.tuning = 7;
            part.notes.Add(note);
            project.parts.Add(part);
            project.ValidateFull();
            return (project, track, part);
        }

        static ulong HashOf(UProject project, UVoicePart part) {
            return InstrumentRenderCache.ComputeHash(project, project.tracks[part.trackNo], part);
        }

        [Fact]
        public void HashIsStableAndChangesWithSoundAffectingInputs() {
            var (project, track, part) = BuildProject();
            ulong baseline = HashOf(project, part);
            Assert.Equal(baseline, HashOf(project, part));

            // Mixer state is applied after the cached PCM, so it must not invalidate it.
            track.Volume = -9;
            track.Pan = 30;
            track.Muted = true;
            Assert.Equal(baseline, HashOf(project, part));
            track.Volume = 0;
            track.Pan = 0;
            track.Muted = false;

            // Note content.
            var (p2, t2, part2) = BuildProject();
            part2.notes.First().tone = 61;
            Assert.NotEqual(baseline, HashOf(p2, part2));
            part2.notes.First().tone = 60;
            part2.notes.First().tuning = 8;
            Assert.NotEqual(baseline, HashOf(p2, part2));

            // Instrument + flags + tempo.
            var (p3, t3, part3) = BuildProject();
            t3.InstrumentId = "builtin.crystal-bell";
            Assert.NotEqual(baseline, HashOf(p3, part3));
            var (p4, t4, part4) = BuildProject();
            t4.InstrumentFlags = "g0 B10 D50";
            Assert.NotEqual(baseline, HashOf(p4, part4));
            var (p5, t5, part5) = BuildProject();
            p5.tempos[0].bpm = 140;
            Assert.NotEqual(baseline, HashOf(p5, part5));

            // Expression curves and note expressions.
            var (p6, t6, part6) = BuildProject();
            var dyn = new UCurve(Format.Ustx.DYN) { abbr = Format.Ustx.DYN };
            dyn.xs.Add(0);
            dyn.ys.Add(60);
            part6.curves.Add(dyn);
            Assert.NotEqual(baseline, HashOf(p6, part6));
            var (p7, t7, part7) = BuildProject();
            part7.notes.First().phonemeExpressions.Add(new UExpression("vel") { index = 0, value = 80 });
            Assert.NotEqual(baseline, HashOf(p7, part7));
        }

        [Fact]
        public void FreshPlannerReusesSharedInstrumentPcm() {
            var (project, track, part) = BuildProject();
            ulong hash = HashOf(project, part);
            var sentinel = new float[] { 0.25f, -0.25f, 0.125f, 0.125f };
            InstrumentRenderCache.Put(hash, new InstrumentPartAudio {
                Pcm = sentinel,
                Channels = 2,
                OffsetMs = 0,
                DurationMs = 1000,
            });
            InstrumentRenderCache.ResetStats();

            // A new planner stands in for export or a fresh playback pass. The
            // built-in synth would render much longer than 1000 ms and with a
            // different waveform, so a 1000 ms placement proves the cache was used.
            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
            Assert.True(planner.TryGetPhrasePcm(part, hash, out var placement));
            Assert.Equal(1000, placement.durMs, 3);
            Assert.Equal(2, placement.channels);
            Assert.True(planner.IsPartReady(part, new ulong[] { hash }));
            Assert.True(InstrumentRenderCache.Hits >= 1);
            Assert.Equal(0, InstrumentRenderCache.Misses);

            // Per-track export also uses the shared cache.
            var planner2 = new MixPlanner();
            var trackMixes = engine.RenderTracks(TaskScheduler.Default, ref cts, planner2);
            Assert.NotNull(trackMixes[2]);
            Assert.True(planner2.TryGetPhrasePcm(part, hash, out var placement2));
            Assert.Equal(1000, placement2.durMs, 3);
            Assert.True(planner2.IsPartReady(part, new ulong[] { hash }));
        }

        [Fact]
        public void CacheStoresRenderedPcmAndEvictsByBudget() {
            InstrumentRenderCache.Clear();
            var audio = new InstrumentPartAudio {
                Pcm = new float[64],
                Channels = 1,
                OffsetMs = 0,
                DurationMs = 10,
            };
            InstrumentRenderCache.MaxBytes = 256;
            try {
                InstrumentRenderCache.Put(1, audio);
                Assert.True(InstrumentRenderCache.TryGet(1, out var got));
                Assert.Same(audio, got);
                Assert.Equal(64 * sizeof(float), InstrumentRenderCache.Bytes);
                // Second entry exceeds the 256-byte budget -> the older one is evicted.
                InstrumentRenderCache.Put(2, audio);
                Assert.Equal(1, InstrumentRenderCache.Count);
                Assert.False(InstrumentRenderCache.TryGet(1, out _));
                Assert.True(InstrumentRenderCache.TryGet(2, out _));
            } finally {
                InstrumentRenderCache.MaxBytes = InstrumentRenderCache.DefaultMaxBytes;
                InstrumentRenderCache.Clear();
            }
        }
    }
}
