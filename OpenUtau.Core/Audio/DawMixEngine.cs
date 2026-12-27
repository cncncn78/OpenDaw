using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Execution;
using OpenUtau.Core.SignalChain;
using OpenUtau.Core.Util;

namespace OpenUtau.Core.Audio {
    /// <summary>
    /// Audio-only DAW mixdown engine. Builds the per-track signal graph from
    /// <see cref="WavePartDoc"/> clips and the session's <see cref="WavePartCache"/>.
    /// Mixed audio is built only from wave parts and the project signal chain.
    /// </summary>
    internal sealed class DawMixEngine {
        readonly ProjectDoc doc;
        readonly int startTick;
        readonly int endTick;
        readonly int trackNo;

        public DawMixEngine(
                ProjectDoc doc,
                int startTick = 0,
                int endTick = -1,
                int trackNo = -1) {
            this.doc = doc ?? throw new ArgumentNullException(nameof(doc));
            this.startTick = startTick;
            this.endTick = endTick;
            this.trackNo = trackNo;
        }

        public Task<(WaveMix Mix, List<Fader> Faders)> RenderMixdownAsync(
                CancellationTokenSource cancellation, bool wait, bool applyMixFx, MixPlanner planner) {
            cancellation.Token.ThrowIfCancellationRequested();
            var faders = new List<Fader>();
            var trackOutputs = new List<ISignalSource>();

            var specs = new List<MixPlanner.SlotSpec>();
            Dictionary<Guid, (int trackNo, double offsetMs, double estimatedLengthMs, int channels, float[] pcm)>? waveTrims = null;
            foreach (var part in doc.Parts) {
                if (part is not WavePartDoc wavePart) {
                    continue;
                }
                if (trackNo != -1 && wavePart.TrackNo != trackNo) {
                    continue;
                }
                if (!AppSession.Current.WaveParts.TryGet(wavePart.Id, out var waveData) ||
                    waveData.Missing || waveData.Samples.IsEmpty) {
                    continue;
                }
                var trim = BuildTrimmedWaveSamples(wavePart, waveData, doc.TimeAxis);
                waveTrims ??= new Dictionary<Guid, (int, double, double, int, float[])>();
                waveTrims[wavePart.Id] = (wavePart.TrackNo, trim.offsetMs, trim.estimatedLengthMs, trim.channels, trim.pcm);
                specs.Add(new MixPlanner.SlotSpec(wavePart.Id, wavePart.TrackNo, 0, trim.offsetMs, trim.estimatedLengthMs, trim.channels));
            }
            var instrumentSpecs = new List<MixPlanner.SlotSpec>();
            InstrumentTrackRenderer.PrepareAndRender(doc, planner, instrumentSpecs, trackNo);
            specs.AddRange(instrumentSpecs);
            planner.BeginSession(specs);

            for (int i = 0; i < doc.Tracks.Length; ++i) {
                if (trackNo != -1 && trackNo != i) {
                    continue;
                }
                var track = doc.Tracks[i];
                if (waveTrims != null) {
                    foreach (var kv in waveTrims) {
                        if (kv.Value.trackNo != i) {
                            continue;
                        }
                        var trim = kv.Value;
                        planner.RegisterWavePcm(kv.Key, trim.offsetMs, trim.estimatedLengthMs, trim.channels, trim.pcm);
                    }
                }
                var fader = new Fader(planner.GetTrackSource(i));
                fader.Scale = PlaybackManager.DecibelToVolume(track.Muted ? -24 : track.Volume);
                fader.Pan = (float)track.Pan;
                fader.SetScaleToTarget();
                faders.Add(fader);

                ISignalSource trackOut = !applyMixFx ? fader
                    : wait ? MixFxSource.WrapWith(fader, track.MixFx)
                    : MixFxSource.WrapLive(fader, track.Id);
                trackOutputs.Add(trackOut);
            }

            var resultMix = new WaveMix(trackOutputs);
            return Task.FromResult<(WaveMix, List<Fader>)>((resultMix, faders));
        }

        public Task<List<SlotMixSource>> RenderTracksAsync(CancellationTokenSource cancellation, MixPlanner planner) {
            cancellation.Token.ThrowIfCancellationRequested();
            var trackMixes = new List<SlotMixSource>();
            var specs = new List<MixPlanner.SlotSpec>();
            Dictionary<Guid, (int trackNo, double offsetMs, double estimatedLengthMs, int channels, float[] pcm)>? waveTrims = null;
            foreach (var part in doc.Parts) {
                if (part is not WavePartDoc wavePart) {
                    continue;
                }
                if (!AppSession.Current.WaveParts.TryGet(wavePart.Id, out var waveData) ||
                    waveData.Missing || waveData.Samples.IsEmpty) {
                    continue;
                }
                var trim = BuildTrimmedWaveSamples(wavePart, waveData, doc.TimeAxis);
                waveTrims ??= new Dictionary<Guid, (int, double, double, int, float[])>();
                waveTrims[wavePart.Id] = (wavePart.TrackNo, trim.offsetMs, trim.estimatedLengthMs, trim.channels, trim.pcm);
                specs.Add(new MixPlanner.SlotSpec(wavePart.Id, wavePart.TrackNo, 0, trim.offsetMs, trim.estimatedLengthMs, trim.channels));
            }
            var instrumentSpecs = new List<MixPlanner.SlotSpec>();
            InstrumentTrackRenderer.PrepareAndRender(doc, planner, instrumentSpecs, -1);
            specs.AddRange(instrumentSpecs);
            planner.BeginSession(specs);
            for (int i = 0; i < doc.Tracks.Length; ++i) {
                var track = doc.Tracks[i];
                if (waveTrims != null) {
                    foreach (var kv in waveTrims) {
                        if (kv.Value.trackNo != i) {
                            continue;
                        }
                        var trim = kv.Value;
                        planner.RegisterWavePcm(kv.Key, trim.offsetMs, trim.estimatedLengthMs, trim.channels, trim.pcm);
                    }
                }
                trackMixes.Add(planner.GetTrackSource(i));
            }
            return Task.FromResult(trackMixes);
        }

        private static (double offsetMs, double estimatedLengthMs, int channels, float[] pcm) BuildTrimmedWaveSamples(
                WavePartDoc part, WavePartData waveData, TimeAxisDoc timeAxis) {
            double offsetMs = timeAxis.TickPosToMsPos(part.Position);
            double estimatedLengthMs = timeAxis.TickPosToMsPos(part.End) - offsetMs;
            int channels = waveData.Channels;
            int sampleRate = waveData.SampleRate;
            var samples = waveData.Samples.Span;
            double skipMs = timeAxis.MsBetweenTickPos(part.Position - part.Skip, part.Position);
            double trimMs = timeAxis.MsBetweenTickPos(part.End, part.End + part.Trim);
            int skipCount = Math.Max(0, (int)(skipMs * sampleRate / 1000) * channels);
            int trimCount = Math.Max(0, (int)(trimMs * sampleRate / 1000) * channels);
            int remainingCount = samples.Length - skipCount - trimCount;
            if (remainingCount <= 0 || channels <= 0) {
                return (offsetMs, estimatedLengthMs, channels, Array.Empty<float>());
            }
            float[] trimmedSamples = new float[remainingCount];
            samples.Slice(skipCount, remainingCount).CopyTo(trimmedSamples);

            int fadeinFrames = (int)(timeAxis.MsBetweenTickPos(part.Position, part.Position + part.FadeIn) * sampleRate / 1000);
            for (int i = 0; i < fadeinFrames && i * channels < remainingCount; i++) {
                float gain = (float)i / fadeinFrames;
                for (int j = 0; j < channels; j++) {
                    trimmedSamples[i * channels + j] *= gain;
                }
            }
            int fadeoutFrames = (int)(timeAxis.MsBetweenTickPos(part.End - part.FadeOut, part.End) * sampleRate / 1000);
            for (int i = 0; i < fadeoutFrames && i * channels < remainingCount; i++) {
                float gain = (float)i / fadeoutFrames;
                for (int j = 0; j < channels; j++) {
                    int targetIdx = remainingCount - 1 - (i * channels + (channels - 1 - j));
                    if (targetIdx >= 0) {
                        trimmedSamples[targetIdx] *= gain;
                    }
                }
            }
            return (offsetMs, estimatedLengthMs, channels, trimmedSamples);
        }
    }
}
