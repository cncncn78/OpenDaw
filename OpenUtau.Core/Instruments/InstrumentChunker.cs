using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core.Instruments {
    /// <summary>One note-group chunk inside a part ("分片"): a subset of notes rendered and cached separately.</summary>
    public sealed class InstrumentChunk {
        public int Index { get; init; }
        public int StartTick { get; init; }
        public int EndTick { get; init; }
        public ulong Hash { get; init; }
        public UVoicePart Part { get; init; } = null!;
    }

    /// <summary>
    /// Splits an instrument part into note groups like DiffSinger phrases: a rest
    /// (gap) starts a new chunk; gaps up to Preferences.MergePhrasesSec are merged;
    /// very long/very dense chunks are capped so a continuous legato passage still
    /// becomes several small cache units. Notes crossing a boundary stay whole in
    /// their own chunk; chunks may overlap slightly in time and are summed when the
    /// part PCM is reassembled.
    /// </summary>
    public static class InstrumentChunker {
        public const double MaxChunkMs = 8000.0;
        public const int MaxChunkNotes = 64;

        public static List<InstrumentChunk> Split(UProject project, UTrack track, UVoicePart part) {
            var result = new List<InstrumentChunk>();
            var notes = part.notes
                .Where(n => n != null && n.duration > 0)
                .OrderBy(n => n.position)
                .ThenBy(n => n.tone)
                .ThenBy(n => n.duration)
                .ThenBy(n => n.lyric, StringComparer.Ordinal)
                .ToList();
            if (notes.Count == 0) {
                return result;
            }
            var axis = project.timeAxis;
            // Deterministic across the main process and render workers: any rest splits a
            // chunk (DiffSinger-style phrase boundary); no preference-dependent merging.
            double mergeMs = 0.0;
            var groups = new List<List<UNote>>();
            var current = new List<UNote>();
            int chunkStartTick = notes[0].position;
            int chunkMaxEnd = notes[0].End;
            double chunkStartMs = axis.TickPosToMsPos(part.position + chunkStartTick);
            foreach (var note in notes) {
                bool split = false;
                if (current.Count > 0) {
                    double noteStartMs = axis.TickPosToMsPos(part.position + note.position);
                    double prevEndMs = axis.TickPosToMsPos(part.position + chunkMaxEnd);
                    double gapMs = noteStartMs - prevEndMs;
                    if (gapMs > mergeMs + 1e-6) {
                        split = true; // a rest: DiffSinger-style phrase boundary
                    } else if (noteStartMs - chunkStartMs >= MaxChunkMs || current.Count >= MaxChunkNotes) {
                        split = true; // cap a very long / dense chord run
                    }
                }
                if (split) {
                    groups.Add(current);
                    current = new List<UNote>();
                    chunkStartTick = note.position;
                    chunkMaxEnd = note.End;
                    chunkStartMs = axis.TickPosToMsPos(part.position + chunkStartTick);
                }
                current.Add(note);
                if (note.End > chunkMaxEnd) {
                    chunkMaxEnd = note.End;
                }
            }
            if (current.Count > 0) {
                groups.Add(current);
            }
            for (int i = 0; i < groups.Count; ++i) {
                var group = groups[i];
                var chunkPart = new UVoicePart {
                    trackNo = part.trackNo,
                    position = part.position,
                    Duration = part.Duration,
                    name = part.name,
                };
                foreach (var note in group) {
                    chunkPart.notes.Add(note);
                }
                foreach (var curve in part.curves) {
                    chunkPart.curves.Add(curve);
                }
                ulong hash = InstrumentRenderCache.ComputeHash(project, track, chunkPart);
                result.Add(new InstrumentChunk {
                    Index = i,
                    StartTick = group.Min(n => n.position),
                    EndTick = group.Max(n => n.End),
                    Hash = hash,
                    Part = chunkPart,
                });
            }
            return result;
        }

        /// <summary>
        /// Places each chunk's PCM at its absolute offset and sums overlapping tails.
        /// Mono chunk PCM is expanded to the widest chunk channel count.
        /// </summary>
        public static InstrumentPartAudio Assemble(IReadOnlyList<InstrumentPartAudio> chunks) {
            if (chunks == null || chunks.Count == 0) {
                return new InstrumentPartAudio();
            }
            int channels = Math.Max(1, chunks.Max(c => Math.Max(1, c.Channels)));
            double startMs = chunks.Min(c => c.OffsetMs);
            double endMs = chunks.Max(c => c.OffsetMs + Math.Max(0, c.DurationMs));
            int frames = Math.Max(1, (int)Math.Ceiling((endMs - startMs) * InstrumentRenderer.SampleRate / 1000.0));
            if (frames * channels > int.MaxValue / 4) {
                // Guard against an absurd project length; fall back to the first chunk.
                return chunks[0];
            }
            var pcm = new float[frames * channels];
            foreach (var c in chunks) {
                if (c.Pcm == null || c.Pcm.Length == 0) {
                    continue;
                }
                int srcChannels = Math.Max(1, c.Channels);
                int srcFrames = c.Pcm.Length / srcChannels;
                int startFrame = (int)Math.Round((c.OffsetMs - startMs) * InstrumentRenderer.SampleRate / 1000.0);
                for (int f = 0; f < srcFrames; ++f) {
                    int dst = startFrame + f;
                    if (dst < 0 || dst >= frames) {
                        continue;
                    }
                    for (int ch = 0; ch < channels; ++ch) {
                        float v = c.Pcm[f * srcChannels + Math.Min(ch, srcChannels - 1)];
                        pcm[dst * channels + ch] += v;
                    }
                }
            }
            return new InstrumentPartAudio {
                Pcm = pcm,
                Channels = channels,
                OffsetMs = startMs,
                DurationMs = frames * 1000.0 / InstrumentRenderer.SampleRate,
            };
        }
    }
}
