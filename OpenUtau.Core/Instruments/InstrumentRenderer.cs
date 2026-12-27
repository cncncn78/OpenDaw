using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Util;

namespace OpenUtau.Core.Instruments {
    /// <summary>A rendered instrument part placed at an absolute time in the project.</summary>
    public sealed class InstrumentPartAudio {
        /// <summary>Interleaved float32 frames: 1 channel for built-in synths, 2 for hosted instruments.</summary>
        public float[] Pcm { get; init; } = Array.Empty<float>();
        public int Channels { get; init; } = 1;
        public double OffsetMs { get; init; }
        public double DurationMs { get; init; }
    }

    /// <summary>
    /// Renders an instrument track's VoicePartDoc to PCM with the DAWNOU native
    /// synth engine. Notes feed the same renderer the piano roll edits; flags and
    /// per-note velocity/volume/pan/tuning shape the built-in synthesis.
    /// </summary>
    public static class InstrumentRenderer {
        public const int SampleRate = 44100;
        private const double TwoPi = Math.PI * 2;
        private const int BlockSize = 32;

        public static bool CanRender(TrackDoc track) {
            var instrument = InstrumentManager.Inst.Get(track.InstrumentId);
            return instrument != null && instrument.IsPlayable;
        }

        public static int GetChannels(TrackDoc track) {
            var instrument = InstrumentManager.Inst.Get(track.InstrumentId);
            if (instrument == null || !instrument.IsPlayable) {
                return 1;
            }
            return instrument.SourceType == InstrumentSourceType.Builtin ? 1 : 2;
        }

        public static bool TryEstimate(ProjectDoc doc, TrackDoc track, VoicePartDoc part, out double offsetMs, out double estimatedLengthMs) {
            offsetMs = 0;
            estimatedLengthMs = 0;
            if (string.IsNullOrWhiteSpace(track.InstrumentId)) {
                return false;
            }
            var instrument = InstrumentManager.Inst.Get(track.InstrumentId);
            if (instrument == null || !instrument.IsPlayable) {
                return false;
            }
            if (instrument.SourceType == InstrumentSourceType.VST3) {
                return Vst3InstrumentRenderer.TryEstimate(doc, track, part, out offsetMs, out estimatedLengthMs);
            }
            if (instrument.SourceType == InstrumentSourceType.VST) {
                return Vst2InstrumentRenderer.TryEstimate(doc, track, part, out offsetMs, out estimatedLengthMs);
            }
            if (instrument.SourceType == InstrumentSourceType.SoundFont) {
                return SoundFontInstrumentRenderer.TryEstimate(doc, track, part, out offsetMs, out estimatedLengthMs);
            }
            NoteDoc? first = null;
            NoteDoc? last = null;
            foreach (var note in part.Notes) {
                if (note == null || note.Duration <= 0) {
                    continue;
                }
                if (first == null || note.Position < first.Position || (note.Position == first.Position && note.Tone < first.Tone)) {
                    first = note;
                }
                if (last == null || note.End > last.End || (note.End == last.End && note.Tone > last.Tone)) {
                    last = note;
                }
            }
            if (first == null || last == null) {
                return false;
            }
            var axis = doc.TimeAxis;
            double startMs = axis.TickPosToMsPos(part.Position + first.Position);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * SampleRate / 1000.0));
            offsetMs = startSample * 1000.0 / SampleRate;
            double endMs = axis.TickPosToMsPos(part.Position + last.End);
            double releaseMs = Math.Max(300.0, instrument.ReleaseMs * 2.05 + 300.0);
            estimatedLengthMs = Math.Max(1.0, endMs - offsetMs + releaseMs + 100.0);
            return true;
        }

        public static bool TryRenderPart(ProjectDoc doc, TrackDoc track, VoicePartDoc part, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            if (string.IsNullOrWhiteSpace(track.InstrumentId)) {
                return false;
            }
            var instrument = InstrumentManager.Inst.Get(track.InstrumentId);
            if (instrument == null || !instrument.IsPlayable) {
                return false;
            }
            if (instrument.SourceType == InstrumentSourceType.VST3) {
                return Vst3InstrumentRenderer.TryRenderPart(doc, track, part, instrument, out audio);
            }
            if (instrument.SourceType == InstrumentSourceType.VST) {
                return Vst2InstrumentRenderer.TryRenderPart(doc, track, part, instrument, out audio);
            }
            if (instrument.SourceType == InstrumentSourceType.SoundFont) {
                return SoundFontInstrumentRenderer.TryRenderPart(doc, track, part, instrument, out audio);
            }
            var notes = part.Notes
                .Where(note => note != null && note.Duration > 0)
                .OrderBy(note => note.Position)
                .ThenBy(note => note.Tone)
                .ToList();
            if (notes.Count == 0) {
                return false;
            }
            var axis = doc.TimeAxis;
            int minPos = notes.Min(note => note.Position);
            int maxEnd = notes.Max(note => note.End);
            double startMs = axis.TickPosToMsPos(part.Position + minPos);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * SampleRate / 1000.0));
            double alignedStartMs = startSample * 1000.0 / SampleRate;
            double maxReleaseMs = Math.Max(300.0, instrument.ReleaseMs * 2.05 + 300.0);
            double approxEndMs = axis.TickPosToMsPos(part.Position + maxEnd) + maxReleaseMs + 100.0;
            int totalSamples = Math.Max(1, (int)Math.Ceiling(approxEndMs * SampleRate / 1000.0) - startSample);
            var buffer = new float[totalSamples];

            var flags = InstrumentFlags.Parse(track.InstrumentFlags);
            int noteIndex = 0;
            foreach (var note in notes) {
                RenderNote(doc, part, note, instrument, flags, startSample, buffer, noteIndex++);
            }

            int last = buffer.Length;
            while (last > 0 && Math.Abs(buffer[last - 1]) < 1e-4f) {
                last--;
            }
            last = Math.Min(buffer.Length, last + 441);
            if (last < 1) {
                last = 1;
            }
            if (last < buffer.Length) {
                Array.Resize(ref buffer, last);
            }
            for (int i = 0; i < buffer.Length; ++i) {
                buffer[i] = (float)(Math.Tanh(buffer[i] * 0.9) * 0.95);
            }

            audio = new InstrumentPartAudio {
                Pcm = buffer,
                OffsetMs = alignedStartMs,
                DurationMs = buffer.Length * 1000.0 / SampleRate,
            };
            return true;
        }

        private static void RenderNote(
                ProjectDoc doc,
                VoicePartDoc part,
                NoteDoc note,
                UInstrument instrument,
                InstrumentFlagValues flags,
                int bufferStartSample,
                float[] buffer,
                int noteIndex) {
            var axis = doc.TimeAxis;
            double noteStartMs = axis.TickPosToMsPos(part.Position + note.Position);
            double noteEndMs = axis.TickPosToMsPos(part.Position + note.End);
            double durationMs = noteEndMs - noteStartMs;
            if (durationMs <= 1 || double.IsNaN(durationMs) || double.IsInfinity(durationMs)) {
                return;
            }
            double durationSec = durationMs / 1000.0;

            float vel = Math.Clamp(note.Velocity, 1, 127) / 127f * 100f;
            float noteVol = 100f + (float)(note.VolumeDb * 8.0);
            noteVol = Math.Clamp(noteVol, 0f, 200f);

            float releaseSec = Math.Max(0.008f, instrument.ReleaseMs * flags.Release / 100f / 1000f);
            float totalSec = (float)(durationSec + releaseSec + 0.045);
            int noteStartSample = (int)Math.Round(noteStartMs * SampleRate / 1000.0);
            int offset = noteStartSample - bufferStartSample;
            if (offset < 0) {
                offset = 0;
            }
            int count = (int)Math.Ceiling(totalSec * SampleRate);
            count = Math.Min(count, buffer.Length - offset);
            if (count <= 0) {
                return;
            }

            double velAmp = Math.Pow(Math.Clamp(vel, 0f, 200f) / 100.0, 1.35);
            double drive = 0.65 + flags.Normalize / 100.0 * 1.15;
            double partialNorm = 1.0;
            double[] harmonicBase = Array.Empty<double>();
            double[] partialRatios = Array.Empty<double>();
            int partialCount = 0;
            if (instrument.Engine is InstrumentEngine.Additive or InstrumentEngine.Pluck or InstrumentEngine.Bell) {
                partialCount = instrument.Harmonics.Length > 0 ? instrument.Harmonics.Length : 8;
                harmonicBase = new double[partialCount];
                partialRatios = new double[partialCount];
                double sum = 0;
                double brightness = Math.Clamp(instrument.Brightness, 0f, 1f);
                for (int h = 0; h < partialCount; ++h) {
                    double amp = instrument.Harmonics.Length > 0 ? instrument.Harmonics[h] : 1.0 / (h + 1);
                    double bright = Math.Pow(0.75 + 0.5 * brightness, h);
                    harmonicBase[h] = amp * bright;
                    sum += Math.Abs(harmonicBase[h]);
                    partialRatios[h] = instrument.Engine == InstrumentEngine.Bell
                        ? (h == 0 ? 1.0 : 1.0 + 0.42 * ((h + 1) * (h + 1) - 1))
                        : h + 1;
                }
                partialNorm = sum > 0.0001 ? 1.0 / sum : 1.0;
            }
            double partialDecaySec = instrument.PartialDecayMs / 1000.0;

            uint rng = unchecked(0x9E3779B9u ^ (uint)(note.Tone * 2654435761u) ^ (uint)(note.Position * 40503u + noteIndex * 9781 + 1));
            if (rng == 0) {
                rng = 1;
            }
            double prevWhite = 0;

            double phase = 0;
            double phase2 = 0;
            double phase3 = 0;
            double subPhase = 0;
            double modPhase = 0;
            double mod2Phase = 0;
            double tinePhase = 0;
            double[] partialPhases = new double[partialCount];
            double ic1 = 0;
            double ic2 = 0;
            double prevGain = 0;

            double detuneRatio = Math.Pow(2.0, instrument.DetuneCents / 1200.0);
            double waveMix = instrument.Wave switch {
                InstrumentWave.Sine => 0.0,
                InstrumentWave.Triangle => 1.0,
                InstrumentWave.Saw => 2.0,
                InstrumentWave.Square => 3.0,
                _ => 2.0,
            };

            for (int pos = 0; pos < count; pos += BlockSize) {
                int block = Math.Min(BlockSize, count - pos);
                double msAbs = noteStartMs + pos * 1000.0 / SampleRate;
                double t = pos / (double)SampleRate;

                double gen = Math.Clamp(flags.Gender, -100, 100);
                double bre = Math.Clamp(flags.Breath, 0, 100);
                double lpf = Math.Clamp(flags.Lowpass, 0, 100);
                double atk = Math.Clamp(flags.Attack, 0, 200);
                double dec = Math.Clamp(flags.Decay, 0, 100);
                double norm = Math.Clamp(flags.Normalize, 0, 100);
                double modDepth = 0;
                double dynDb = 0.0;
                double vol = noteVol;

                double attack = Math.Max(0.0005, instrument.AttackMs * atk / 100.0 / 1000.0);
                double decayTime = Math.Max(0.001, instrument.DecayMs * Math.Max(0.08, 1.0 - dec / 100.0 * 0.9) / 1000.0);
                double sustain = Math.Clamp(instrument.SustainLevel * flags.Sustain / 100.0, 0.0, 1.0);
                double release = Math.Max(0.008, instrument.ReleaseMs * flags.Release / 100.0 / 1000.0);
                double env = Envelope(t, durationSec, attack, decayTime, sustain, release);

                double dynGain = Math.Pow(10.0, Math.Clamp(dynDb, -40.0, 14.0) / 20.0);
                double targetGain = instrument.Gain * velAmp * (vol / 100.0) * dynGain * env;
                drive = 0.65 + norm / 100.0 * 1.15;

                double cents = note.Tone * 100.0 + note.Tuning;
                double vibratoDepth = flags.Vibrato + modDepth;
                if (vibratoDepth > 0.001) {
                    double tSec = (msAbs - noteStartMs) / 1000.0;
                    double rampIn = Math.Clamp(tSec / 0.16, 0.0, 1.0);
                    double rampOut = Math.Clamp((noteEndMs - msAbs) / 0.07, 0.0, 1.0);
                    cents += Math.Sin(TwoPi * 5.3 * tSec) * vibratoDepth * rampIn * rampOut;
                }
                double freq = 440.0 * Math.Pow(2.0, (cents - 6900.0) / 1200.0);
                freq = Math.Clamp(freq, 8.0, 16000.0);
                double dt = freq / SampleRate;

                double filterEnv = Math.Exp(-t / Math.Max(0.01, instrument.FilterDecayMs / 1000.0 / 2.5));
                double bright = Math.Clamp(1.0 + gen / 100.0 * 0.65, 0.25, 2.2);
                double cutoff = instrument.CutoffHz
                    * Math.Pow(2.0, gen / 100.0 * 1.45)
                    * Math.Pow(2.0, -lpf / 100.0 * 2.15)
                    * (0.65 + 0.35 * vel / 100.0)
                    * Math.Pow(2.0, instrument.FilterEnvAmount * filterEnv * 1.8);
                cutoff = Math.Clamp(cutoff, 35.0, 17500.0);
                double gFilter = Math.Tan(Math.PI * cutoff / SampleRate);
                double kFilter = 0.85;
                double a1 = 1.0 / (1.0 + gFilter * (gFilter + kFilter));
                double a2 = gFilter * a1;
                double a3 = gFilter * a2;

                double fmT = t / Math.Max(0.005, instrument.FmDecayMs / 1000.0 / 3.0);
                double fmEnv = Math.Exp(-fmT);
                double tineEnv = Math.Exp(-t / Math.Max(0.005, instrument.FmDecayMs / 1000.0 / 2.2));
                double fmIndex = instrument.FmIndex * (0.35 + 0.75 * (vel / 100.0)) * (0.6 + 0.55 * bright) * fmEnv;
                fmIndex = Math.Clamp(fmIndex, 0, 9);
                double fmSecondIndex = instrument.FmSecondIndex * (0.4 + 0.7 * (vel / 100.0)) * (0.6 + 0.5 * bright) * tineEnv;
                fmSecondIndex = Math.Clamp(fmSecondIndex, 0, 9);

                double[]? partialWeights = null;
                if (partialCount > 0) {
                    partialWeights = new double[partialCount];
                    for (int h = 0; h < partialCount; ++h) {
                        double decay = 1.0;
                        if (partialDecaySec > 0.0001) {
                            decay = Math.Exp(-t / (partialDecaySec / (1.0 + 0.35 * h)));
                        }
                        partialWeights[h] = harmonicBase[h] * decay * partialNorm;
                    }
                }

                double noiseLevel = Math.Clamp(instrument.NoiseLevel + bre / 100.0 * 0.16, 0.0, 0.35);
                double subLevel = instrument.SubLevel;
                double dt2 = dt * detuneRatio;
                double dt3 = dt / detuneRatio;
                double dtSub = dt * 0.5;

                double gainStart = prevGain;
                double gainEnd = targetGain;
                for (int i = 0; i < block; ++i) {
                    double mix;
                    phase += dt;
                    if (phase >= 1.0) phase -= Math.Floor(phase);
                    phase2 += dt2;
                    if (phase2 >= 1.0) phase2 -= Math.Floor(phase2);
                    phase3 += dt3;
                    if (phase3 >= 1.0) phase3 -= Math.Floor(phase3);
                    subPhase += dtSub;
                    if (subPhase >= 1.0) subPhase -= Math.Floor(subPhase);

                    switch (instrument.Engine) {
                        case InstrumentEngine.FM: {
                            modPhase += dt * instrument.FmRatio;
                            if (modPhase >= 1.0) modPhase -= Math.Floor(modPhase);
                            mod2Phase += dt * instrument.FmSecondRatio;
                            if (mod2Phase >= 1.0) mod2Phase -= Math.Floor(mod2Phase);
                            double mod = Math.Sin(TwoPi * modPhase) * fmIndex;
                            if (fmSecondIndex > 0.0001) {
                                mod += Math.Sin(TwoPi * mod2Phase) * fmSecondIndex;
                            }
                            mix = Math.Sin(TwoPi * phase + mod);
                            mix += Math.Sin(TwoPi * phase * 2) * 0.08;
                            break;
                        }
                        case InstrumentEngine.ElectricPiano: {
                            modPhase += dt * instrument.FmRatio;
                            if (modPhase >= 1.0) modPhase -= Math.Floor(modPhase);
                            tinePhase += dt * instrument.FmSecondRatio;
                            if (tinePhase >= 1.0) tinePhase -= Math.Floor(tinePhase);
                            double body = Math.Sin(TwoPi * phase + Math.Sin(TwoPi * modPhase) * Math.Clamp(instrument.FmIndex * (0.45 + 0.55 * fmEnv) * (0.6 + 0.45 * bright), 0, 7));
                            double tine = Math.Sin(TwoPi * tinePhase) * Math.Clamp(instrument.FmSecondIndex * 2.4 * tineEnv * (0.5 + 0.7 * bright), 0, 3);
                            mix = body * 0.82 + tine * 0.34 + Math.Sin(TwoPi * phase * 2 + 0.2) * 0.07;
                            break;
                        }
                        case InstrumentEngine.Additive:
                        case InstrumentEngine.Pluck:
                        case InstrumentEngine.Bell: {
                            double sum = 0;
                            for (int h = 0; h < partialCount; ++h) {
                                if (partialWeights![h] == 0) {
                                    continue;
                                }
                                double ratio = partialRatios[h];
                                if (freq * ratio > SampleRate * 0.45) {
                                    continue;
                                }
                                partialPhases[h] += dt * ratio;
                                if (partialPhases[h] >= 1.0) partialPhases[h] -= Math.Floor(partialPhases[h]);
                                sum += Math.Sin(TwoPi * partialPhases[h]) * partialWeights[h];
                            }
                            mix = sum;
                            if (instrument.Engine == InstrumentEngine.Pluck) {
                                mix += Math.Sin(TwoPi * phase) * 0.15;
                            }
                            break;
                        }
                        case InstrumentEngine.Pad: {
                            double wave1 = WaveSample(waveMix, phase, dt);
                            double wave2 = WaveSample(waveMix, phase2, dt2);
                            double wave3 = WaveSample(waveMix, phase3, dt3);
                            mix = (wave1 + wave2 + wave3) * 0.29 + Math.Sin(TwoPi * subPhase) * subLevel;
                            break;
                        }
                        case InstrumentEngine.Bass: {
                            double wave1 = WaveSample(waveMix, phase, dt);
                            double wave2 = WaveSample(waveMix, phase2, dt2);
                            mix = wave1 * 0.55 + wave2 * 0.25 + Math.Sin(TwoPi * subPhase) * subLevel;
                            break;
                        }
                        case InstrumentEngine.Subtractive:
                        default: {
                            double wave1 = WaveSample(waveMix, phase, dt);
                            double wave2 = WaveSample(waveMix, phase2, dt2);
                            mix = wave1 * 0.62 + wave2 * 0.32 + Math.Sin(TwoPi * subPhase) * subLevel;
                            break;
                        }
                    }

                    if (noiseLevel > 0.0001) {
                        rng ^= rng << 13;
                        rng ^= rng >> 17;
                        rng ^= rng << 5;
                        double white = (rng / (double)uint.MaxValue) * 2.0 - 1.0;
                        double air = white * 0.7 + prevWhite * 0.3;
                        prevWhite = white;
                        mix += air * noiseLevel;
                    }

                    double v3 = mix - ic2;
                    double v1 = a1 * ic1 + a2 * v3;
                    double v2 = ic2 + a2 * ic1 + a3 * v3;
                    ic1 = 2.0 * v1 - ic1;
                    ic2 = 2.0 * v2 - ic2;
                    double shaped = Math.Tanh(v2 * drive) / Math.Max(1.0, drive * 0.8);
                    double gain = gainStart + (gainEnd - gainStart) * ((i + 1) / (double)block);
                    buffer[offset + pos + i] += (float)(shaped * gain);
                }
                prevGain = targetGain;
            }
        }

        private static double Envelope(double t, double duration, double attack, double decay, double sustain, double release) {
            double tGate = Math.Min(t, duration);
            double ads;
            if (tGate < attack) {
                ads = tGate / attack;
            } else if (tGate < attack + decay) {
                double x = (tGate - attack) / decay;
                double shape = (1.0 - Math.Exp(-4.0 * x)) / (1.0 - Math.Exp(-4.0));
                ads = 1.0 + (sustain - 1.0) * shape;
            } else {
                ads = sustain;
            }
            if (t <= duration) {
                return ads;
            }
            double p = Math.Clamp((t - duration) / release, 0.0, 1.0);
            double rel = Math.Pow(1.0 - p, 2.1);
            return ads * rel;
        }

        private static double WaveSample(double wave, double phase, double dt) {
            switch ((int)wave) {
                case 0:
                    return Math.Sin(TwoPi * phase);
                case 1:
                    return 1.0 - 4.0 * Math.Abs(phase - 0.5);
                case 2: {
                    double v = 2.0 * phase - 1.0;
                    return v - PolyBlep(phase, dt);
                }
                case 3: {
                    double v = phase < 0.5 ? 1.0 : -1.0;
                    double p2 = phase + 0.5;
                    if (p2 >= 1.0) p2 -= 1.0;
                    return v + PolyBlep(phase, dt) - PolyBlep(p2, dt);
                }
                default:
                    return Math.Sin(TwoPi * phase);
            }
        }

        private static double PolyBlep(double t, double dt) {
            if (dt <= 0) {
                return 0;
            }
            if (t < dt) {
                t /= dt;
                return t + t - t * t - 1.0;
            }
            if (t > 1.0 - dt) {
                t = (t - 1.0) / dt;
                return t * t + t + t + 1.0;
            }
            return 0;
        }
    }
}
