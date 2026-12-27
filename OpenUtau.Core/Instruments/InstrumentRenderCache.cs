using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using K4os.Hash.xxHash;
using OpenUtau.Core.Ustx;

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
        public const int HashVersion = 1;
        public const long DefaultMaxBytes = 256L * 1024 * 1024;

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
        }

        /// <summary>
        /// Stable hash of everything that determines an instrument part's PCM.
        /// Track volume/pan/FX, mute/solo and selection are intentionally excluded:
        /// they are applied after the cached PCM by the fader/FX chain.
        /// </summary>
        public static ulong ComputeHash(UProject project, UTrack track, UVoicePart part) {
            var sb = new StringBuilder(512);
            sb.Append("odaw-inst-v").Append(HashVersion).Append('\n');
            sb.Append("id:").Append(track.InstrumentId ?? string.Empty).Append('\n');
            sb.Append("type:").Append((int)track.TrackType).Append('\n');
            sb.Append("flags:").Append(track.InstrumentFlags ?? string.Empty).Append('\n');
            // SoundFont preset selection changes the rendered samples.
            sb.Append("preset:").Append(track.InstrumentPreset ?? string.Empty).Append('\n');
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
            Interlocked.Increment(ref misses);
            audio = null!;
            return false;
        }

        public static void Put(ulong hash, InstrumentPartAudio audio) {
            if (audio == null || audio.Pcm == null || audio.Pcm.Length == 0) {
                return;
            }
            long bytes = (long)audio.Pcm.Length * sizeof(float);
            long limit = MaxBytes;
            if (bytes > limit || limit <= 0) {
                return;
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
        }

        public static void Clear() {
            lock (lockObj) {
                entries.Clear();
                lru.Clear();
                totalBytes = 0;
            }
            ResetStats();
        }
    }
}
