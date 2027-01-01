using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;

namespace OpenUtau.Core.Instruments {
    /// <summary>A rendered instrument part placed at an absolute time in the project.</summary>
    public sealed class InstrumentPartAudio {
        /// <summary>Interleaved float32 frames: 1 channel for built-in synths, 2 for hosted VST3 instruments.</summary>
        public float[] Pcm { get; init; } = Array.Empty<float>();
        public int Channels { get; init; } = 1;
        public double OffsetMs { get; init; }
        public double DurationMs { get; init; }
    }

    /// <summary>
    /// Renders an instrument track's UVoicePart to PCM with the OpenDaw native
    /// synth engine. The same notes, pitch points, pitch deviation curve,
    /// expression curves and flag string the piano roll edits feed this renderer,
    /// so instrument tracks are tuned with the original OpenUtau parameter UI.
    /// </summary>
    public static class InstrumentRenderer {
        public const int SampleRate = 44100;
        private const double TwoPi = Math.PI * 2;
        private const int BlockSize = 32;

        /// <summary>
        /// Velocity of a note: a drawn VEL curve at the note onset wins when that lane
        /// has points; otherwise the per-note VEL expression; otherwise 100 (0..200).
        /// Shared by built-in, VST3, VST2 and SoundFont instrument renderers.
        /// </summary>
        public static float NoteVelocity(UVoicePart part, UNote note, IReadOnlyDictionary<string, UCurve>? curves) {
            if (curves != null && curves.TryGetValue(Format.Ustx.VEL, out var curve) && curve != null && curve.xs.Count > 0) {
                return Math.Clamp(curve.Sample(note.position), 0f, 200f);
            }
            foreach (var exp in note.phonemeExpressions) {
                if ((exp.descriptor?.abbr == Format.Ustx.VEL || exp.abbr == Format.Ustx.VEL) && (exp.index ?? 0) == 0) {
                    return Math.Clamp(exp.value, 0f, 200f);
                }
            }
            return 100f;
        }

        public static bool CanRender(UTrack track) {
            if (track.TrackType != UTrackType.Instrument) {
                return false;
            }
            var instrument = InstrumentManager.Inst.Get(track.InstrumentId);
            return instrument != null && instrument.IsPlayable;
        }

        /// <summary>
        /// Channel count of the PCM an instrument track renders: built-in synths
        /// produce mono, hosted VST3 / VST2 / SoundFont sources produce stereo.
        /// The mix planner needs this up front so a stereo source is not read as a
        /// mono slot and stretched across twice its length.
        /// </summary>
        public static int GetChannels(UTrack track) {
            var instrument = InstrumentManager.Inst.GetOrDefault(track.InstrumentId);
            if (!instrument.IsPlayable) {
                return 1;
            }
            return instrument.SourceType == InstrumentSourceType.Builtin ? 1 : 2;
        }

        /// <summary>
        /// Placement of an instrument part in the transport, before rendering.
        /// Offset matches the sample grid the renderer uses so the session slot
        /// and the cached PCM line up.
        /// </summary>
        public static bool TryEstimate(UProject project, UTrack track, UVoicePart part, out double offsetMs, out double estimatedLengthMs) {
            offsetMs = 0;
            estimatedLengthMs = 0;
            if (track.TrackType != UTrackType.Instrument) {
                return false;
            }
            var instrument = InstrumentManager.Inst.GetOrDefault(track.InstrumentId);
            if (!instrument.IsPlayable) {
                return false;
            }
            if (instrument.SourceType == InstrumentSourceType.VST3) {
                return Vst3InstrumentRenderer.TryEstimate(project, track, part, out offsetMs, out estimatedLengthMs);
            }
            if (instrument.SourceType == InstrumentSourceType.VST) {
                return Vst2InstrumentRenderer.TryEstimate(project, track, part, out offsetMs, out estimatedLengthMs);
            }
            if (instrument.SourceType == InstrumentSourceType.SoundFont) {
                return SoundFontInstrumentRenderer.TryEstimate(project, track, part, out offsetMs, out estimatedLengthMs);
            }
            UNote? first = null;
            UNote? last = null;
            foreach (var note in part.notes) {
                if (note == null || note.duration <= 0) {
                    continue;
                }
                if (first == null || note.position < first.position || (note.position == first.position && note.tone < first.tone)) {
                    first = note;
                }
                if (last == null || note.End > last.End || (note.End == last.End && note.tone > last.tone)) {
                    last = note;
                }
            }
            if (first == null || last == null) {
                return false;
            }
            var axis = project.timeAxis;
            double startMs = axis.TickPosToMsPos(part.position + first.position);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * SampleRate / 1000.0));
            offsetMs = startSample * 1000.0 / SampleRate;
            double endMs = axis.TickPosToMsPos(part.position + last.End);
            double releaseMs = Math.Max(300.0, instrument.ReleaseMs * 2.05 + 300.0);
            estimatedLengthMs = Math.Max(1.0, endMs - offsetMs + releaseMs + 100.0);
            return true;
        }

        /// <summary>
        /// Renders every note in the part. Returns false when the track is not an
        /// instrument track, the selected instrument cannot be hosted, or there
        /// are no notes.
        /// </summary>
        /// <summary>
        /// Renders selected note-group chunks (indices into InstrumentChunker.Split)
        /// of a part. VST3 chunks share one plug-in instance; other sources use the
        /// normal per-chunk renderer. Returned audios are aligned with <paramref name="indices"/>.
        /// </summary>
        public static bool TryRenderChunks(UProject project, UTrack track, UVoicePart part,
                IReadOnlyList<int> indices, out List<InstrumentPartAudio> audios) {
            audios = new List<InstrumentPartAudio>();
            if (track.TrackType != UTrackType.Instrument || indices == null || indices.Count == 0) {
                return false;
            }
            var instrument = InstrumentManager.Inst.GetOrDefault(track.InstrumentId);
            if (!instrument.IsPlayable) {
                return false;
            }
            var chunks = InstrumentChunker.Split(project, track, part);
            if (chunks.Count == 0) {
                return false;
            }
            var selected = new List<UVoicePart>();
            foreach (int index in indices) {
                if (index < 0 || index >= chunks.Count) {
                    return false;
                }
                selected.Add(chunks[index].Part);
            }
            if (instrument.SourceType == InstrumentSourceType.VST3) {
                return Vst3InstrumentRenderer.TryRenderChunks(project, track, instrument, selected, out audios);
            }
            foreach (var chunkPart in selected) {
                if (!TryRenderPart(project, track, chunkPart, out var audio)) {
                    return false;
                }
                audios.Add(audio);
            }
            return true;
        }

        public static bool TryRenderPart(UProject project, UTrack track, UVoicePart part, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            if (track.TrackType != UTrackType.Instrument) {
                return false;
            }
            var instrument = InstrumentManager.Inst.GetOrDefault(track.InstrumentId);
            if (!instrument.IsPlayable) {
                return false;
            }
            if (instrument.SourceType == InstrumentSourceType.VST3) {
                return Vst3InstrumentRenderer.TryRenderPart(project, track, part, instrument, out audio);
            }
            if (instrument.SourceType == InstrumentSourceType.VST) {
                return Vst2InstrumentRenderer.TryRenderPart(project, track, part, instrument, out audio);
            }
            if (instrument.SourceType == InstrumentSourceType.SoundFont) {
                return SoundFontInstrumentRenderer.TryRenderPart(project, track, part, instrument, out audio);
            }
            var notes = part.notes
                .Where(note => note != null && note.duration > 0)
                .OrderBy(note => note.position)
                .ThenBy(note => note.tone)
                .ToList();
            if (notes.Count == 0) {
                return false;
            }

            var axis = project.timeAxis;
            int minPos = notes.Min(note => note.position);
            int maxEnd = notes.Max(note => note.End);
            double startMs = axis.TickPosToMsPos(part.position + minPos);
            int startSample = Math.Max(0, (int)Math.Floor(startMs * SampleRate / 1000.0));
            double alignedStartMs = startSample * 1000.0 / SampleRate;
            double maxReleaseMs = Math.Max(300.0, instrument.ReleaseMs * 2.05 + 300.0);
            double approxEndMs = axis.TickPosToMsPos(part.position + maxEnd) + maxReleaseMs + 100.0;
            int totalSamples = Math.Max(1, (int)Math.Ceiling(approxEndMs * SampleRate / 1000.0) - startSample);
            var buffer = new float[totalSamples];

            var flags = InstrumentFlags.Parse(track.InstrumentFlags);
            var curves = new Dictionary<string, UCurve>(StringComparer.OrdinalIgnoreCase);
            foreach (var curve in part.curves) {
                if (curve != null && !string.IsNullOrEmpty(curve.abbr) && curve.xs.Count > 0) {
                    curves[curve.abbr] = curve;
                }
            }

            int noteIndex = 0;
            foreach (var note in notes) {
                RenderNote(project, part, note, instrument, flags, curves, startSample, buffer, noteIndex++);
            }

            // Trim trailing silence so the slot and waveform end with the sound.
            int last = buffer.Length;
            while (last > 0 && Math.Abs(buffer[last - 1]) < 1e-4f) {
                last--;
            }
            last = Math.Min(buffer.Length, last + 441); // keep 10 ms of tail
            if (last < 1) {
                last = 1;
            }
            if (last < buffer.Length) {
                Array.Resize(ref buffer, last);
            }

            // A gentle master soft clip keeps dense chords from clipping the bus.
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
                UProject project,
                UVoicePart part,
                UNote note,
                UInstrument instrument,
                InstrumentFlagValues flags,
                Dictionary<string, UCurve> curves,
                int bufferStartSample,
                float[] buffer,
                int noteIndex) {
            var axis = project.timeAxis;
            double noteStartMs = axis.TickPosToMsPos(part.position + note.position);
            double noteEndMs = axis.TickPosToMsPos(part.position + note.End);
            double durationMs = noteEndMs - noteStartMs;
            if (durationMs <= 1 || double.IsNaN(durationMs) || double.IsInfinity(durationMs)) {
                return;
            }
            double durationSec = durationMs / 1000.0;

            float? NoteExp(string abbr) {
                foreach (var exp in note.phonemeExpressions) {
                    if ((exp.descriptor?.abbr == abbr || exp.abbr == abbr) && (exp.index ?? 0) == 0) {
                        return exp.value;
                    }
                }
                return null;
            }

            float vel = InstrumentRenderer.NoteVelocity(part, note, curves);
            float noteVol = Math.Clamp(NoteExp("vol") ?? 100f, 0f, 200f);
            float noteAtk = Math.Clamp(NoteExp("atk") ?? flags.Attack, 0f, 200f);
            float noteDec = Math.Clamp(NoteExp("dec") ?? flags.Decay, 0f, 100f);
            float noteGen = Math.Clamp(NoteExp("gen") ?? flags.Gender, -100f, 100f);
            float noteBre = Math.Clamp(NoteExp("bre") ?? flags.Breath, 0f, 100f);
            float noteLpf = Math.Clamp(NoteExp("lpf") ?? flags.Lowpass, 0f, 100f);
            float noteNorm = Math.Clamp(NoteExp("norm") ?? flags.Normalize, 0f, 100f);
            float noteMod = Math.Clamp(NoteExp("mod") ?? 0f, 0f, 100f);
            float noteShft = Math.Clamp(NoteExp("shft") ?? 0f, -36f, 36f);

            // Total length is based on the longest possible envelope; the actual
            // A/D/S/R values are resolved per block because curves may shape them.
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
            double drive = 0.65 + noteNorm / 100.0 * 1.15;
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

            uint rng = unchecked(0x9E3779B9u ^ (uint)(note.tone * 2654435761u) ^ (uint)(note.position * 40503u + noteIndex * 9781 + 1));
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
                int localTick = axis.MsPosToTickPos(msAbs) - part.position;

                float? Curve(string abbr) => curves.TryGetValue(abbr, out var curve) ? curve.Sample(localTick) : null;

                // Curves override note-level values when they have been drawn.
                double gen = noteGen;
                if (Curve(Format.Ustx.GENC) is float genc) {
                    gen = genc;
                } else if (Curve(Format.Ustx.GEN) is float genCurve) {
                    gen = genCurve;
                }
                double bre = noteBre;
                if (Curve(Format.Ustx.BREC) is float brec) {
                    bre = brec;
                } else if (Curve(Format.Ustx.BRE) is float breCurve) {
                    bre = breCurve;
                }
                double lpf = noteLpf;
                if (Curve(Format.Ustx.LPF) is float lpfCurve) {
                    lpf = lpfCurve;
                }
                double atk = noteAtk;
                if (Curve(Format.Ustx.ATK) is float atkCurve) {
                    atk = atkCurve;
                }
                double dec = noteDec;
                if (Curve(Format.Ustx.DEC) is float decCurve) {
                    dec = decCurve;
                }
                double norm = noteNorm;
                if (Curve(Format.Ustx.NORM) is float normCurve) {
                    norm = normCurve;
                }
                double modDepth = noteMod;
                if (Curve(Format.Ustx.MOD) is float modCurve) {
                    modDepth = modCurve;
                }
                double dynDb = Curve(Format.Ustx.DYN) is float dyn ? dyn / 10.0 : 0.0;
                double vol = noteVol;
                if (Curve(Format.Ustx.VOL) is float volCurve) {
                    vol = volCurve;
                }
                double shftCents = noteShft * 100.0;
                if (Curve(Format.Ustx.SHFT) is float shftCurve) {
                    shftCents = shftCurve * 100.0;
                }
                if (Curve(Format.Ustx.SHFC) is float shfc) {
                    shftCents += shfc;
                }
                gen = Math.Clamp(gen, -100, 100);
                bre = Math.Clamp(bre, 0, 100);
                lpf = Math.Clamp(lpf, 0, 100);
                atk = Math.Clamp(atk, 0, 200);
                dec = Math.Clamp(dec, 0, 100);
                norm = Math.Clamp(norm, 0, 100);
                modDepth = Math.Max(0, modDepth);
                vol = Math.Clamp(vol, 0, 200);

                double attack = Math.Max(0.0005, instrument.AttackMs * atk / 100.0 / 1000.0);
                double decayTime = Math.Max(0.001, instrument.DecayMs * Math.Max(0.08, 1.0 - dec / 100.0 * 0.9) / 1000.0);
                double sustain = Math.Clamp(instrument.SustainLevel * flags.Sustain / 100.0, 0.0, 1.0);
                double release = Math.Max(0.008, instrument.ReleaseMs * flags.Release / 100.0 / 1000.0);
                double env = Envelope(t, durationSec, attack, decayTime, sustain, release);

                double dynGain = Math.Pow(10.0, Math.Clamp(dynDb, -40.0, 14.0) / 20.0);
                double targetGain = instrument.Gain * velAmp * (vol / 100.0) * dynGain * env;
                drive = 0.65 + norm / 100.0 * 1.15;

                // --- pitch ---
                double cents = note.tone * 100.0 + note.tuning + shftCents;
                // Note vibrato (same envelope the vocal pitch renderer uses).
                if (note.vibrato != null && note.vibrato.length > 0 && durationMs > 1) {
                    double nPos = Math.Clamp((msAbs - noteStartMs) / durationMs, 0.0, 1.0);
                    float nPeriod = (float)(note.vibrato.period / durationMs);
                    if (nPeriod > 0.0001f) {
                        var v = note.vibrato.Evaluate((float)nPos, nPeriod, note);
                        cents += (v.Y - note.AdjustedTone) * 100.0;
                    }
                }
                // Instrument tracks do not expose anchor pitch points / PITD:
                // pitch is note.tone + tuning + tone-shift expressions only.
                // Additional vibrato (V flag + note MOD / MOD curve).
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

                // --- filter ---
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

                // --- engine block parameters ---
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

                // Linear ramp from the previous block's gain to this one avoids zipper noise.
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
                                // A short pluck transient is mostly noise; the regular noise mix adds the rest.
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

                    // Breath / air noise, deterministic per note so renders cache cleanly.
                    if (noiseLevel > 0.0001) {
                        rng ^= rng << 13;
                        rng ^= rng >> 17;
                        rng ^= rng << 5;
                        double white = (rng / (double)uint.MaxValue) * 2.0 - 1.0;
                        double air = white * 0.7 + prevWhite * 0.3;
                        prevWhite = white;
                        mix += air * noiseLevel;
                    }

                    // Two-pole state-variable low-pass (TPT form).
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
                // Smooth decay from 1 to sustain level.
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

        /// <summary>Direct pitch points on a note block, in cents relative to the note tone.</summary>
        private static double EvaluatePitchPoints(UNote note, double noteStartMs, double currentMs) {
            var data = note.pitch?.data;
            if (data == null || data.Count == 0) {
                return 0;
            }
            double firstMs = noteStartMs + data[0].X;
            if (currentMs <= firstMs) {
                return data[0].Y * 10.0;
            }
            for (int i = 0; i < data.Count - 1; ++i) {
                double x1 = noteStartMs + data[i].X;
                double x2 = noteStartMs + data[i + 1].X;
                if (currentMs <= x2) {
                    if (x2 - x1 < 0.0001) {
                        return data[i + 1].Y * 10.0;
                    }
                    double y = MusicMath.InterpolateShape(x1, x2, data[i].Y, data[i + 1].Y, currentMs, data[i].shape);
                    return y * 10.0;
                }
            }
            return data[^1].Y * 10.0;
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
