using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using K4os.Hash.xxHash;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Content-addressed cache and hash for rendered instrument parts.
    ///
    /// Rendering a VST3 / VST2 / SF2 / built-in part is expensive (host
    /// instantiation, plug-in initialization, sample synthesis). The render result
    /// depends only on the instrument source, the track flags, the project timing
    /// map and the part's notes/curves, so those inputs are hashed into a stable key.
    /// An unchanged part can then be reused by:
    ///  - the MixPlanner session cache (pre-render -> playback), and
    ///  - this small shared LRU cache (playback -> export, repeated export, or a new
    ///    playback pass after stop), even though export uses its own MixPlanner.
    ///
    /// The hash version must be bumped whenever instrument rendering changes in a
    /// way that could alter PCM without changing the hashed inputs.
    /// </summary>
    public static class InstrumentRenderCache {
        // Bumped in 1.7.11: stored VST3/VST2 plug-in state changes rendered output; version 4
        // (and earlier) cache entries must not be reused after state persistence lands.
        public const int HashVersion = 5;
        public const long DefaultMaxBytes = 256L * 1024 * 1024;
        public const long DefaultMaxDiskBytes = 1024L * 1024 * 1024;

        /// <summary>
        /// Persistent per-part (= per "分片") PCM cache. The in-memory LRU above only
        /// survives one process; the disk layer lets reopening the app / reloading a
        /// project reuse rendered instrument audio without re-running VST3/VST2/SF2 or
        /// built-in synths. Files live in Cache\instrument-pcm and are evicted LRU.
        /// </summary>
        public static bool DiskCacheEnabled { get; set; } =
            Environment.GetEnvironmentVariable("OPENDAW_DISABLE_INSTRUMENT_DISK_CACHE") != "1";
        private static long maxDiskBytes = DefaultMaxDiskBytes;
        public static long MaxDiskBytes {
            get => Interlocked.Read(ref maxDiskBytes);
            set => Interlocked.Exchange(ref maxDiskBytes, Math.Max(0, value));
        }
        public static string DiskDirectory => Path.Combine(PathManager.Inst.CachePath, "instrument-pcm");
        public static long DiskHits => Interlocked.Read(ref diskHits);
        public static long DiskWrites => Interlocked.Read(ref diskWrites);
        private static long diskHits;
        private static long diskWrites;
        private sealed class DiskMeta {
            public int Version { get; set; }
            public int Channels { get; set; }
            public double OffsetMs { get; set; }
            public double DurationMs { get; set; }
            public int PcmLength { get; set; }
            public int SampleRate { get; set; }
        }

        private sealed class Entry {
            public InstrumentPartAudio Audio = null!;
            public long Bytes;
            public LinkedListNode<ulong> Node = null!;
        }

        private static readonly object lockObj = new object();
        private static readonly Dictionary<ulong, Entry> entries = new Dictionary<ulong, Entry>();
        private static readonly LinkedList<ulong> lru = new LinkedList<ulong>(); // MRU at front
        private static long totalBytes;
        private static long maxBytes = DefaultMaxBytes;

        /// <summary>Total cache budget. Mainly for tests/diagnostics.</summary>
        public static long MaxBytes {
            get => Interlocked.Read(ref maxBytes);
            set => Interlocked.Exchange(ref maxBytes, Math.Max(0, value));
        }

        /// <summary>Shared-cache lookups that returned PCM (diagnostics).</summary>
        public static long Hits => Interlocked.Read(ref hits);
        /// <summary>Shared-cache lookups that missed (diagnostics).</summary>
        public static long Misses => Interlocked.Read(ref misses);
        private static long hits;
        private static long misses;

        public static int Count {
            get { lock (lockObj) { return entries.Count; } }
        }

        public static long Bytes {
            get { lock (lockObj) { return totalBytes; } }
        }

        public static void ResetStats() {
            Interlocked.Exchange(ref hits, 0);
            Interlocked.Exchange(ref misses, 0);
            Interlocked.Exchange(ref diskHits, 0);
            Interlocked.Exchange(ref diskWrites, 0);
        }

        /// <summary>
        /// Stable hash of everything that determines an instrument part's PCM.
        /// Track volume/pan/FX, mute/solo and selection are intentionally excluded:
        /// they are applied after the cached PCM by the fader/FX chain.
        /// </summary>
        public static ulong ComputeHash(UProject project, UTrack track, UVoicePart part) {
            var sb = new StringBuilder(512);
            sb.Append("odaw-inst-v").Append(HashVersion).Append('\n');
            // Instrument X state patches use the project end for its render range.
            sb.Append("sr:").Append(InstrumentRenderer.SampleRate).Append(" end:").Append(project.EndTick).Append('\n');
            sb.Append("id:").Append(track.InstrumentId ?? string.Empty).Append('\n');
            sb.Append("type:").Append((int)track.TrackType).Append('\n');
            sb.Append("flags:").Append(track.InstrumentFlags ?? string.Empty).Append('\n');
            // SoundFont preset selection changes the rendered samples.
            sb.Append("preset:").Append(track.InstrumentPreset ?? string.Empty).Append('\n');
            // VST3/VST2 plug-in state / preset loaded into the project changes the PCM.
            sb.Append("state:").Append(track.InstrumentState ?? string.Empty).Append('\n');
            // Native instrument parameter values change the PCM, so include them.
            sb.Append("params:");
            if (track.InstrumentParams != null) {
                foreach (var kv in track.InstrumentParams.OrderBy(k => k.Key, StringComparer.Ordinal)) {
                    sb.Append(kv.Key).Append('=').Append(kv.Value.ToString("R")).Append(';');
                }
            }
            sb.Append('\n');
            // Automation envelopes: any point change invalidates the cached PCM.
            sb.Append("automation:");
            if (track.InstrumentAutomation != null) {
                foreach (var lane in track.InstrumentAutomation.OrderBy(k => k.Key, StringComparer.Ordinal)) {
                    if (lane.Value == null || lane.Value.Count == 0) {
                        continue;
                    }
                    sb.Append(lane.Key).Append('[');
                    foreach (var point in lane.Value.OrderBy(p => p.position)) {
                        sb.Append(point.position).Append(':').Append(point.value.ToString("R")).Append(',');
                    }
                    sb.Append("];");
                }
            }
            sb.Append('\n');

            // Source file identity: replacing a plug-in/SF2 on disk with the same id
            // must invalidate the cache. (Built-in synths have no source file.)
            var instrument = InstrumentManager.Inst.Get(track.InstrumentId);
            sb.Append("src:").Append((int)(instrument?.SourceType ?? InstrumentSourceType.Builtin));
            string? path = instrument?.Path;
            if (!string.IsNullOrEmpty(path)) {
                sb.Append('|').Append(path);
                AppendFileStamp(sb, path);
            }
            sb.Append('\n');

            // Timing map: ticks -> milliseconds affects every note/curve position.
            sb.Append("tempos:");
            foreach (var tempo in project.tempos.OrderBy(t => t.position).ThenBy(t => t.bpm)) {
                sb.Append(tempo.position).Append('=').Append(tempo.bpm.ToString("R")).Append(';');
            }
            sb.Append('\n');
            sb.Append("timesigs:");
            foreach (var sig in project.timeSignatures.OrderBy(t => t.barPosition)) {
                sb.Append(sig.barPosition).Append('=').Append(sig.beatPerBar).Append('/').Append(sig.beatUnit).Append(';');
            }
            sb.Append('\n');

            sb.Append("part:").Append(part.position).Append('|').Append(part.Duration).Append('\n');

            // Instrument renderers read expression curves from the part.
            foreach (var curve in part.curves
                    .Where(c => c != null)
                    .OrderBy(c => c.abbr, StringComparer.Ordinal)) {
                sb.Append("curve:").Append(curve.abbr).Append(':');
                for (int i = 0; i < curve.xs.Count; ++i) {
                    if (i < curve.ys.Count) {
                        sb.Append(curve.xs[i]).Append(',').Append(curve.ys[i]).Append(';');
                    }
                }
                sb.Append('\n');
            }

            // Every note field the built-in and hosted renderers consume.
            foreach (var note in part.notes
                    .Where(n => n != null)
                    .OrderBy(n => n.position)
                    .ThenBy(n => n.tone)
                    .ThenBy(n => n.duration)
                    .ThenBy(n => n.lyric, StringComparer.Ordinal)) {
                sb.Append("note:").Append(note.position).Append(',').Append(note.duration)
                  .Append(',').Append(note.tone).Append(',').Append(note.tuning);
                var v = note.vibrato;
                if (v != null) {
                    sb.Append(";v=").Append(v.length.ToString("R")).Append(',').Append(v.period.ToString("R"))
                      .Append(',').Append(v.depth.ToString("R")).Append(',').Append(v.@in.ToString("R"))
                      .Append(',').Append(v.@out.ToString("R")).Append(',').Append(v.shift.ToString("R"))
                      .Append(',').Append(v.drift.ToString("R")).Append(',').Append(v.volLink.ToString("R"));
                }
                var pitch = note.pitch;
                if (pitch?.data != null && pitch.data.Count > 0) {
                    sb.Append(";p=");
                    foreach (var p in pitch.data) {
                        sb.Append(p.X.ToString("R")).Append(',').Append(p.Y.ToString("R"))
                          .Append(',').Append((int)p.shape).Append(';');
                    }
                }
                var exps = note.phonemeExpressions
                    .Where(e => e != null)
                    .OrderBy(e => e.descriptor?.abbr ?? e.abbr, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.index ?? 0);
                foreach (var exp in exps) {
                    sb.Append(";x=").Append(exp.descriptor?.abbr ?? exp.abbr ?? string.Empty)
                      .Append(':').Append(exp.index ?? 0).Append('=').Append(exp.value.ToString("R"));
                }
                sb.Append('\n');
            }

            return XXH64.DigestOf(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        /// <summary>
        /// Stamps a plug-in/SF2 path so replacing it on disk invalidates cached PCM.
        /// VST3 bundles are directories whose binary lives several levels down; a
        /// plain FileInfo would report them as missing, so walk their files too.
        /// </summary>
        private static void AppendFileStamp(StringBuilder sb, string path) {
            try {
                if (File.Exists(path)) {
                    var info = new FileInfo(path);
                    sb.Append("|f|").Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
                    return;
                }
                if (Directory.Exists(path)) {
                    sb.Append("|d");
                    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                            .Take(32)) {
                        var info = new FileInfo(file);
                        sb.Append('|').Append(info.Name).Append(':').Append(info.Length)
                          .Append(':').Append(info.LastWriteTimeUtc.Ticks);
                    }
                    return;
                }
                sb.Append("|missing");
            } catch {
                sb.Append("|unreadable");
            }
        }

        public static bool TryGet(ulong hash, out InstrumentPartAudio audio) {
            lock (lockObj) {
                if (entries.TryGetValue(hash, out var entry)) {
                    if (entry.Node != lru.First) {
                        lru.Remove(entry.Node);
                        lru.AddFirst(entry.Node);
                    }
                    audio = entry.Audio;
                    Interlocked.Increment(ref hits);
                    return true;
                }
            }
            if (DiskCacheEnabled && TryLoadFromDisk(hash, out audio)) {
                Interlocked.Increment(ref diskHits);
                Interlocked.Increment(ref hits);
                PutMemory(hash, audio);
                return true;
            }
            Interlocked.Increment(ref misses);
            audio = null!;
            return false;
        }

        private static bool PutMemory(ulong hash, InstrumentPartAudio audio) {
            if (audio == null || audio.Pcm == null || audio.Pcm.Length == 0) {
                return false;
            }
            long bytes = (long)audio.Pcm.Length * sizeof(float);
            long limit = MaxBytes;
            if (bytes > limit || limit <= 0) {
                return false;
            }
            lock (lockObj) {
                if (entries.TryGetValue(hash, out var old)) {
                    lru.Remove(old.Node);
                    totalBytes -= old.Bytes;
                    entries.Remove(hash);
                }
                var node = lru.AddFirst(hash);
                entries[hash] = new Entry { Audio = audio, Bytes = bytes, Node = node };
                totalBytes += bytes;
                while (totalBytes > limit && lru.Last != null) {
                    ulong victim = lru.Last.Value;
                    lru.RemoveLast();
                    if (entries.TryGetValue(victim, out var removed)) {
                        totalBytes -= removed.Bytes;
                        entries.Remove(victim);
                    }
                }
            }
            return true;
        }

        public static void Put(ulong hash, InstrumentPartAudio audio) {
            if (audio == null || audio.Pcm == null || audio.Pcm.Length == 0) {
                return;
            }
            PutMemory(hash, audio);
            if (DiskCacheEnabled) {
                TryWriteDisk(hash, audio);
            }
        }

        private static string DiskMetaPath(ulong hash) => Path.Combine(DiskDirectory, $"{hash:x16}.json");
        private static string DiskPcmPath(ulong hash) => Path.Combine(DiskDirectory, $"{hash:x16}.f32");

        private static bool TryLoadFromDisk(ulong hash, out InstrumentPartAudio audio) {
            audio = null!;
            try {
                string metaPath = DiskMetaPath(hash);
                string pcmPath = DiskPcmPath(hash);
                if (!File.Exists(metaPath) || !File.Exists(pcmPath)) {
                    return false;
                }
                var meta = JsonSerializer.Deserialize<DiskMeta>(File.ReadAllText(metaPath, Encoding.UTF8));
                if (meta == null || meta.Version != HashVersion || meta.SampleRate != InstrumentRenderer.SampleRate
                    || meta.Channels < 1 || meta.PcmLength <= 0) {
                    return false;
                }
                byte[] raw = File.ReadAllBytes(pcmPath);
                if (raw.Length != meta.PcmLength * sizeof(float) || raw.Length % sizeof(float) != 0) {
                    return false;
                }
                var pcm = new float[raw.Length / sizeof(float)];
                Buffer.BlockCopy(raw, 0, pcm, 0, raw.Length);
                audio = new InstrumentPartAudio {
                    Pcm = pcm,
                    Channels = meta.Channels,
                    OffsetMs = meta.OffsetMs,
                    DurationMs = meta.DurationMs,
                };
                return true;
            } catch {
                return false;
            }
        }

        private static void TryWriteDisk(ulong hash, InstrumentPartAudio audio) {
            long bytes = (long)audio.Pcm.Length * sizeof(float);
            long limit = MaxDiskBytes;
            if (limit <= 0 || bytes > limit) {
                return;
            }
            try {
                Directory.CreateDirectory(DiskDirectory);
                string metaPath = DiskMetaPath(hash);
                string pcmPath = DiskPcmPath(hash);
                string id = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
                string pcmTemp = Path.Combine(DiskDirectory, $".{id}.f32.tmp");
                string metaTemp = Path.Combine(DiskDirectory, $".{id}.json.tmp");
                byte[] raw = new byte[bytes];
                Buffer.BlockCopy(audio.Pcm, 0, raw, 0, (int)bytes);
                File.WriteAllBytes(pcmTemp, raw);
                var meta = new DiskMeta {
                    Version = HashVersion,
                    Channels = audio.Channels,
                    OffsetMs = audio.OffsetMs,
                    DurationMs = audio.DurationMs,
                    PcmLength = audio.Pcm.Length,
                    SampleRate = InstrumentRenderer.SampleRate,
                };
                File.WriteAllText(metaTemp, JsonSerializer.Serialize(meta), Encoding.UTF8);
                File.Move(pcmTemp, pcmPath, overwrite: true);
                File.Move(metaTemp, metaPath, overwrite: true);
                Interlocked.Increment(ref diskWrites);
                PruneDisk();
            } catch {
                // A cache write failure must never fail playback/export.
            }
        }

        private static void PruneDisk() {
            try {
                if (!Directory.Exists(DiskDirectory)) {
                    return;
                }
                long limit = MaxDiskBytes;
                var metas = Directory.EnumerateFiles(DiskDirectory, "*.json")
                    .Select(f => new FileInfo(f))
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();
                long total = 0;
                var sizes = new Dictionary<string, (string pcm, long size)>(StringComparer.OrdinalIgnoreCase);
                foreach (var meta in metas) {
                    string pcm = Path.ChangeExtension(meta.FullName, ".f32");
                    long size = (File.Exists(pcm) ? new FileInfo(pcm).Length : 0) + meta.Length;
                    sizes[meta.FullName] = (pcm, size);
                    total += size;
                }
                foreach (var meta in metas) {
                    if (total <= limit) {
                        break;
                    }
                    var (pcm, size) = sizes[meta.FullName];
                    try {
                        if (File.Exists(pcm)) {
                            File.Delete(pcm);
                        }
                        if (meta.Exists) {
                            meta.Delete();
                        }
                        total -= size;
                    } catch {
                    }
                }
            } catch {
            }
        }

        /// <summary>Clears only the in-memory LRU (used by tests to simulate a process restart).</summary>
        public static void ClearMemory() {
            lock (lockObj) {
                entries.Clear();
                lru.Clear();
                totalBytes = 0;
            }
        }

        public static void Clear() {
            ClearMemory();
            ResetStats();
            if (DiskCacheEnabled) {
                try {
                    if (Directory.Exists(DiskDirectory)) {
                        Directory.Delete(DiskDirectory, recursive: true);
                    }
                } catch {
                }
            }
        }
    }
}
