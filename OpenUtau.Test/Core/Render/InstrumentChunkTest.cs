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
    /// Sub-part note-group chunking ("分片内部再切成音符组小块", DiffSinger-style):
    /// rests split a part into chunks; each chunk has an independent hash/cache entry
    /// and the assembled PCM covers the whole part; editing one chunk's notes does
    /// not invalidate the other chunks.
    /// </summary>
    public class InstrumentChunkTest {
        public InstrumentChunkTest() {
            InstrumentRenderCache.DiskCacheEnabled = false;
            InstrumentRenderCache.Clear();
            InstrumentRenderCache.MaxBytes = InstrumentRenderCache.DefaultMaxBytes;
        }

        static (UProject project, UTrack track, UVoicePart part) BuildProject(params (int pos, int dur, int tone)[] notes) {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            track.InstrumentFlags = "g0 B10";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 3840, name = "Lead" };
            foreach (var (pos, dur, tone) in notes) {
                part.notes.Add(project.CreateNote(tone, pos, dur));
            }
            project.parts.Add(part);
            project.ValidateFull();
            return (project, track, part);
        }

        [Fact]
        public void RestsSplitChunksAndOverlapsStayTogether() {
            var (project, track, part) = BuildProject(
                (0, 480, 60), (480, 480, 62),          // contiguous -> same chunk
                (1200, 960, 64),                        // gap 240 ticks -> new chunk
                (1440, 480, 67));                       // overlaps the previous note -> same chunk
            var chunks = InstrumentChunker.Split(project, track, part);
            Assert.Equal(2, chunks.Count);
            Assert.Equal(2, chunks[0].Part.notes.Count);
            Assert.Equal(2, chunks[1].Part.notes.Count);
            Assert.Equal(0, chunks[0].StartTick);
            Assert.Equal(1200, chunks[1].StartTick);
            // Chunk parts keep the original part's timing/curves so absolute offsets stay valid.
            Assert.Equal(part.position, chunks[0].Part.position);
            Assert.Equal(part.Duration, chunks[0].Part.Duration);
        }

        [Fact]
        public void LongContinuousRunIsCappedIntoMultipleChunks() {
            // 80 contiguous 16th notes: the 64-note cap must split it even without rests.
            var notes = Enumerable.Range(0, 80).Select(i => (i * 120, 120, 60 + (i % 12))).ToArray();
            var (project, track, part) = BuildProject(notes);
            var chunks = InstrumentChunker.Split(project, track, part);
            Assert.True(chunks.Count >= 2, $"expected capped chunks, got {chunks.Count}");
            Assert.All(chunks, c => Assert.InRange(c.Part.notes.Count, 1, InstrumentChunker.MaxChunkNotes));
            Assert.Equal(80, chunks.Sum(c => c.Part.notes.Count));
        }

        [Fact]
        public void EditingOneChunkOnlyChangesThatChunksHash() {
            var (project, track, part) = BuildProject((0, 480, 60), (1200, 480, 64), (2400, 480, 67));
            var before = InstrumentChunker.Split(project, track, part);
            Assert.Equal(3, before.Count);
            part.notes.First(n => n.position == 1200).tone = 65;
            var after = InstrumentChunker.Split(project, track, part);
            Assert.Equal(before[0].Hash, after[0].Hash);
            Assert.NotEqual(before[1].Hash, after[1].Hash);
            Assert.Equal(before[2].Hash, after[2].Hash);
        }

        [Fact]
        public void AssemblePlacesChunksAtAbsoluteOffsetsAndSumsOverlap() {
            var (project, track, part) = BuildProject((0, 480, 60), (1200, 480, 64));
            var chunks = InstrumentChunker.Split(project, track, part);
            Assert.True(InstrumentRenderer.TryRenderChunks(project, track, part, new[] { 0, 1 }, out var audios));
            Assert.Equal(2, audios.Count);
            Assert.All(audios, a => Assert.Contains(a.Pcm, s => Math.Abs(s) > 1e-4f));
            var assembled = InstrumentChunker.Assemble(audios);
            Assert.True(assembled.Pcm.Length > 0);
            Assert.True(assembled.DurationMs > audios.Max(a => a.DurationMs));
            Assert.Equal(audios.Min(a => a.OffsetMs), assembled.OffsetMs, 6);
        }

        [Fact]
        public void ChunkedRenderMixdownPublishesPartAndCachesChunksIndependently() {
            var (project, track, part) = BuildProject((0, 480, 60), (1200, 480, 64), (2400, 480, 67));
            var chunks = InstrumentChunker.Split(project, track, part);
            ulong partHash = InstrumentRenderCache.ComputeHash(project, track, part);
            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            CancellationTokenSource cts = new CancellationTokenSource();
            engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
            Assert.True(planner.TryGetPhrasePcm(part, partHash, out var placement));
            Assert.True(placement.durMs > 0);
            Assert.True(planner.IsPartReady(part, new ulong[] { partHash }));
            // Every chunk was rendered and written to the shared cache.
            foreach (var chunk in chunks) {
                Assert.True(InstrumentRenderCache.TryGet(chunk.Hash, out var cached), "chunk missing from cache");
                Assert.NotEmpty(cached.Pcm);
            }
            // Edit the middle chunk: only its hash changes; the other two chunks stay cached.
            part.notes.First(n => n.position == 1200).tone = 65;
            var after = InstrumentChunker.Split(project, track, part);
            Assert.Equal(chunks[0].Hash, after[0].Hash);
            Assert.NotEqual(chunks[1].Hash, after[1].Hash);
            Assert.Equal(chunks[2].Hash, after[2].Hash);
            Assert.True(InstrumentRenderCache.TryGet(after[0].Hash, out _));
            Assert.True(InstrumentRenderCache.TryGet(after[2].Hash, out _));
        }
    }
}
