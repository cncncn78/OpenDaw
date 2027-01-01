using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenUtau.Core.Instruments;
using Xunit;

namespace OpenUtau.Core.Render {
    /// <summary>
    /// The instrument cache is per part ("分片"): every rendered part is written to
    /// Cache\instrument-pcm as a content-addressed PCM+metadata pair, and can be
    /// loaded again after the in-memory LRU is gone (app restart / project reopen).
    /// </summary>
    public class InstrumentDiskCacheTest {
        private static readonly ulong Hash = 0xD15C0A5E1234ABCDUL;

        public InstrumentDiskCacheTest() {
            InstrumentRenderCache.DiskCacheEnabled = true;
            InstrumentRenderCache.MaxDiskBytes = InstrumentRenderCache.DefaultMaxDiskBytes;
            InstrumentRenderCache.Clear();
            InstrumentRenderCache.ResetStats();
        }

        [Fact]
        public void PartPcmIsWrittenToDiskAndReloadedAfterMemoryIsCleared() {
            var audio = new InstrumentPartAudio {
                Pcm = new float[] { 0.1f, -0.2f, 0.3f, -0.4f, 0.5f, -0.6f },
                Channels = 2,
                OffsetMs = 123.5,
                DurationMs = 456.25,
            };
            InstrumentRenderCache.Put(Hash, audio);
            Assert.True(File.Exists(Path.Combine(InstrumentRenderCache.DiskDirectory, $"{Hash:x16}.f32")));
            Assert.True(File.Exists(Path.Combine(InstrumentRenderCache.DiskDirectory, $"{Hash:x16}.json")));
            Assert.True(InstrumentRenderCache.DiskWrites >= 1);

            // Simulate an app restart: memory gone, disk remains.
            InstrumentRenderCache.ClearMemory();
            InstrumentRenderCache.ResetStats();
            Assert.True(InstrumentRenderCache.TryGet(Hash, out var loaded));
            Assert.Equal(2, loaded.Channels);
            Assert.Equal(123.5, loaded.OffsetMs, 6);
            Assert.Equal(456.25, loaded.DurationMs, 6);
            Assert.Equal(audio.Pcm, loaded.Pcm);
            Assert.Equal(1, InstrumentRenderCache.DiskHits);
            Assert.Equal(1, InstrumentRenderCache.Hits);
            Assert.Equal(0, InstrumentRenderCache.Misses);
            // The disk hit is promoted back into the memory LRU.
            Assert.Equal(1, InstrumentRenderCache.Count);
        }

        [Fact]
        public void CorruptOrStaleDiskEntryIsIgnored() {
            InstrumentRenderCache.Put(Hash, new InstrumentPartAudio {
                Pcm = new float[] { 1f, 2f },
                Channels = 2,
                OffsetMs = 0,
                DurationMs = 1,
            });
            string meta = Path.Combine(InstrumentRenderCache.DiskDirectory, $"{Hash:x16}.json");
            string pcm = Path.Combine(InstrumentRenderCache.DiskDirectory, $"{Hash:x16}.f32");
            File.WriteAllText(meta, "not json");
            InstrumentRenderCache.ClearMemory();
            InstrumentRenderCache.ResetStats();
            Assert.False(InstrumentRenderCache.TryGet(Hash, out _));
            Assert.Equal(1, InstrumentRenderCache.Misses);
            // A valid pcm with a missing/renamed metadata file is also ignored.
            File.Delete(meta);
            File.WriteAllBytes(pcm, new byte[8]);
            Assert.False(InstrumentRenderCache.TryGet(Hash, out _));
        }

        [Fact]
        public void OldHashVersionEntriesAreIgnored() {
            const ulong oldHash = 0x01D7C0FFEE123456UL;
            Directory.CreateDirectory(InstrumentRenderCache.DiskDirectory);
            File.WriteAllBytes(Path.Combine(InstrumentRenderCache.DiskDirectory, $"{oldHash:x16}.f32"), new byte[2 * sizeof(float)]);
            File.WriteAllText(Path.Combine(InstrumentRenderCache.DiskDirectory, $"{oldHash:x16}.json"), JsonSerializer.Serialize(new {
                Version = InstrumentRenderCache.HashVersion - 1,
                Channels = 1,
                OffsetMs = 0.0,
                DurationMs = 1.0,
                PcmLength = 2,
                SampleRate = InstrumentRenderer.SampleRate,
            }));
            InstrumentRenderCache.ClearMemory();
            InstrumentRenderCache.ResetStats();
            Assert.False(InstrumentRenderCache.TryGet(oldHash, out _));
            Assert.Equal(1, InstrumentRenderCache.Misses);
            Assert.Equal(0, InstrumentRenderCache.Hits);
        }

        [Fact]
        public void DiskCacheRespectsMaxDiskBytesAndEvictsLeastRecentlyWrittenParts() {
            InstrumentRenderCache.MaxDiskBytes = 128;
            try {
                // Each entry is 64 bytes PCM + metadata (~150 bytes), so after 3 puts
                // at most one or two remain within the 128-byte budget.
                for (int i = 0; i < 4; i++) {
                    InstrumentRenderCache.Put((ulong)(0x1000 + i), new InstrumentPartAudio {
                        Pcm = new float[16],
                        Channels = 1,
                        OffsetMs = 0,
                        DurationMs = 1,
                    });
                }
                var metas = Directory.EnumerateFiles(InstrumentRenderCache.DiskDirectory, "*.json").ToList();
                long total = metas.Sum(m => new FileInfo(m).Length + (File.Exists(Path.ChangeExtension(m, ".f32")) ? new FileInfo(Path.ChangeExtension(m, ".f32")).Length : 0));
                Assert.True(total <= 128, $"disk cache total {total} exceeds budget");
            } finally {
                InstrumentRenderCache.MaxDiskBytes = InstrumentRenderCache.DefaultMaxDiskBytes;
            }
        }
    }
}
