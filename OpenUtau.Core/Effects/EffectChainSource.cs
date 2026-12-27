using System;
using System.Collections.Generic;
using OpenUtau.Core.SignalChain;
using OpenUtau.Core.Ustx;
using Serilog;

namespace OpenUtau.Core.Effects {
    /// <summary>
    /// Applies the effect tracks targeting one audio/vocal/instrument track, in
    /// project track order, with each effect track's chain running serially.
    /// Effect tracks themselves produce no audio; only the target is processed.
    /// </summary>
    public sealed class EffectChainSource : ISignalSource, IDisposable {
        private readonly ISignalSource inner;
        private readonly List<IEffectProcessor> processors;
        private float[] scratch = Array.Empty<float>();
        private bool disposed;

        public EffectChainSource(ISignalSource inner, List<IEffectProcessor> processors) {
            this.inner = inner;
            this.processors = processors;
        }

        ~EffectChainSource() {
            Dispose(false);
        }

        public bool IsReady(int position, int count) => inner.IsReady(position, count);

        public int Mix(int position, float[] buffer, int index, int count) {
            if (processors.Count == 0 || count <= 0) {
                return inner.Mix(position, buffer, index, count);
            }
            if (scratch.Length < count) {
                scratch = new float[count];
            } else {
                Array.Clear(scratch, 0, count);
            }
            int result = inner.Mix(position, scratch, 0, count);
            int frames = count / 2;
            foreach (var processor in processors) {
                try {
                    processor.Process(scratch, 0, frames);
                } catch (Exception e) {
                    Log.Warning(e, "Effect processing failed; continuing with remaining effects");
                }
            }
            for (int i = 0; i < count; ++i) {
                buffer[index + i] += scratch[i];
            }
            return result;
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing) {
            if (disposed) {
                return;
            }
            disposed = true;
            foreach (var processor in processors) {
                try {
                    processor.Dispose();
                } catch {
                }
            }
            processors.Clear();
        }
    }

    public static class EffectChainBuilder {
        /// <summary>True when the track can be a target of effect tracks.</summary>
        public static bool IsValidTarget(UTrack track) {
            return track != null &&
                (track.TrackType == UTrackType.Audio || track.TrackType == UTrackType.Vocal || track.TrackType == UTrackType.Instrument);
        }

        /// <summary>Wraps the target track's source with its effect chain; returns the source unchanged when there is nothing to apply.</summary>
        public static ISignalSource Wrap(ISignalSource source, UProject project, int targetTrackNo) {
            // Effect tracks themselves are never targets; only audio/vocal/instrument tracks are processed.
            if (targetTrackNo < 0 || targetTrackNo >= project.tracks.Count || !IsValidTarget(project.tracks[targetTrackNo])) {
                return source;
            }
            var processors = new List<IEffectProcessor>();
            for (int i = 0; i < project.tracks.Count; ++i) {
                var effectTrack = project.tracks[i];
                if (effectTrack.TrackType != UTrackType.Effects || effectTrack.Muted) {
                    continue;
                }
                if (effectTrack.EffectTargetTrackNo != targetTrackNo) {
                    continue;
                }
                if (effectTrack.EffectChain == null) {
                    continue;
                }
                foreach (var entry in effectTrack.EffectChain) {
                    if (entry == null || !entry.Enabled || string.IsNullOrWhiteSpace(entry.EffectId)) {
                        continue;
                    }
                    var effect = EffectManager.Inst.Get(entry.EffectId);
                    if (effect == null) {
                        Log.Warning("Effect not found: {EffectId}", entry.EffectId);
                        continue;
                    }
                    var processor = EffectProcessorFactory.TryCreate(effect);
                    if (processor != null) {
                        processors.Add(processor);
                    }
                }
            }
            if (processors.Count == 0) {
                return source;
            }
            return new EffectChainSource(source, processors);
        }
    }
}
