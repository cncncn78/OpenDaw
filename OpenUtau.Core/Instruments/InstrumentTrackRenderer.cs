using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenUtau.Core.Doc;
using OpenUtau.Core.SignalChain;
using K4os.Hash.xxHash;
using Serilog;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Renders instrument-track voice parts into the mix planner as content-addressed
    /// slots. The hash covers the instrument id, its flags and the notes/placement,
    /// so editing any of those invalidates the cached PCM and triggers a re-render,
    /// while an unchanged track reuses its cached slot for playback and export.
    /// </summary>
    public static class InstrumentTrackRenderer {
        public static ulong ComputeHash(TrackDoc track, VoicePartDoc part) {
            var sb = new StringBuilder();
            sb.Append(track.InstrumentId).Append('\n');
            sb.Append(track.InstrumentFlags).Append('\n');
            sb.Append(track.InstrumentPreset).Append('\n');
            sb.Append(part.Position).Append('|').Append(part.Duration).Append('\n');
            foreach (var note in part.Notes) {
                sb.Append(note.Position).Append(',')
                  .Append(note.Duration).Append(',')
                  .Append(note.Tone).Append(',')
                  .Append(note.Velocity).Append(',')
                  .Append(note.VolumeDb).Append(',')
                  .Append(note.Tuning).Append(';');
            }
            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            return XXH64.DigestOf(bytes);
        }

        public static bool HasInstrument(TrackDoc track) {
            return !string.IsNullOrWhiteSpace(track.InstrumentId);
        }

        /// <summary>
        /// Adds slot specs for instrument voice parts, renders any missing PCM and
        /// publishes it into <paramref name="planner"/> before playback starts.
        /// </summary>
        public static void PrepareAndRender(
                ProjectDoc doc,
                MixPlanner planner,
                List<MixPlanner.SlotSpec> specs,
                int trackNoFilter) {
            var pending = new List<(TrackDoc track, VoicePartDoc part, ulong hash)>();
            foreach (var part in doc.Parts) {
                if (part is not VoicePartDoc voicePart) {
                    continue;
                }
                if (trackNoFilter != -1 && voicePart.TrackNo != trackNoFilter) {
                    continue;
                }
                if (voicePart.TrackNo < 0 || voicePart.TrackNo >= doc.Tracks.Length) {
                    continue;
                }
                var track = doc.Tracks[voicePart.TrackNo];
                if (!HasInstrument(track)) {
                    continue;
                }
                var instrument = InstrumentManager.Inst.Get(track.InstrumentId);
                if (instrument == null || !instrument.IsPlayable) {
                    continue;
                }
                if (!InstrumentRenderer.TryEstimate(doc, track, voicePart, out double offsetMs, out double estimatedLengthMs)) {
                    continue;
                }
                int channels = InstrumentRenderer.GetChannels(track);
                ulong hash = ComputeHash(track, voicePart);
                specs.Add(new MixPlanner.SlotSpec(
                    voicePart.Id, voicePart.TrackNo, hash, offsetMs, estimatedLengthMs, channels));
                pending.Add((track, voicePart, hash));
            }

            foreach (var (track, part, hash) in pending) {
                if (planner.TryGetPhrasePcm(part.Id, hash, out _)) {
                    continue;
                }
                try {
                    if (InstrumentRenderer.TryRenderPart(doc, track, part, out var audio) && audio.Pcm.Length > 0) {
                        planner.RegisterPcm(part.Id, hash, audio.OffsetMs, audio.DurationMs, audio.Channels, audio.Pcm);
                    } else {
                        planner.MarkFailed(part.Id, hash);
                    }
                } catch (Exception e) {
                    Log.Error(e, "Failed to render instrument part {Part} on track {Track}", part.Id, part.TrackNo);
                    planner.MarkFailed(part.Id, hash);
                }
            }
        }
    }
}
