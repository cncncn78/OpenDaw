using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Util;
using System.Text;
using System.IO;
using UtfUnknown;
using System.Linq;

namespace OpenUtau.Core.Format {
    public class EncodingDetector {

        MemoryStream stream = new MemoryStream();

        public void ReadFile(string file) {
            var ReadingSettings = MidiWriter.BaseReadingSettings();
            
            ReadingSettings.DecodeTextCallback = new DecodeTextCallback(AddText);
            var midi = MidiFile.Read(file,ReadingSettings);
        }

        string AddText(byte[] bytes, ReadingSettings settings) {
            stream.Write(bytes);
            return "";
        }

        public Encoding Detect() {
            stream.Seek(0, SeekOrigin.Begin);
            var detectionResult = CharsetDetector.DetectFromStream(stream);
            if (detectionResult.Detected != null && detectionResult.Detected.Confidence > 0.5) {
                return detectionResult.Detected.Encoding;
            } else {
                return null;
            }
        }
    }

    public static class MidiWriter {
        //Create a blank new project and import data from midi files
        //Including tempo
        static public ProjectDoc LoadProject(string file) {
            // Detect MIDI text encoding.
            Encoding textEncoding = Encoding.UTF8;
            var encodingDetector = new EncodingDetector();
            encodingDetector.ReadFile(file);
            var encodingResult = encodingDetector.Detect();
            if (encodingResult != null) {
                textEncoding = encodingResult;
            }
            //Get midifile resolution
            var ReadingSettings = BaseReadingSettings();
            ReadingSettings.TextEncoding = textEncoding;
            var midi = MidiFile.Read(file, ReadingSettings);
            TicksPerQuarterNoteTimeDivision timeDivision = midi.TimeDivision as TicksPerQuarterNoteTimeDivision;
            var PPQ = timeDivision.TicksPerQuarterNote;
            //Parse tempo
            var tempoMap = midi.GetTempoMap();
            var timeSigs = ParseTimeSignatures(tempoMap, PPQ);
            var tempos = ParseTempos(tempoMap, PPQ);
            var timeAxis = TimeAxisDoc.Create(480, timeSigs, tempos);
            var empty = ProjectDoc.Empty with {
                Id = Guid.NewGuid(),
                FilePath = file,
                Saved = true,
                TimeAxis = timeAxis,
            };
            var parts = ParsePartDocs(midi, PPQ, empty);
            var tracks = ImmutableArray.CreateBuilder<TrackDoc>();
            var resultParts = ImmutableArray.CreateBuilder<PartDoc>();
            foreach (var part in parts) {
                var track = TrackDoc.CreateDefault(
                    empty,
                    tracks.Count,
                    part.Name != "New Part" ? part.Name : null);
                tracks.Add(track);
                resultParts.Add(part with { TrackNo = track.TrackNo });
            }
            return ProjectDocNormalizer.Normalize(empty with {
                Tracks = tracks.ToImmutable(),
                Parts = resultParts.ToImmutable(),
            });
        }

        public static ReadingSettings BaseReadingSettings() {
            return new ReadingSettings {
                InvalidChannelEventParameterValuePolicy = InvalidChannelEventParameterValuePolicy.ReadValid,
                InvalidChunkSizePolicy = InvalidChunkSizePolicy.Ignore,
                InvalidMetaEventParameterValuePolicy = InvalidMetaEventParameterValuePolicy.SnapToLimits,
                MissedEndOfTrackPolicy = MissedEndOfTrackPolicy.Ignore,
                NoHeaderChunkPolicy = NoHeaderChunkPolicy.Ignore,
                NotEnoughBytesPolicy = NotEnoughBytesPolicy.Ignore,
                UnexpectedTrackChunksCountPolicy = UnexpectedTrackChunksCountPolicy.Ignore,
                UnknownChannelEventPolicy = UnknownChannelEventPolicy.SkipStatusByteAndOneDataByte,
                UnknownChunkIdPolicy = UnknownChunkIdPolicy.ReadAsUnknownChunk,
                UnknownFileFormatPolicy = UnknownFileFormatPolicy.Ignore
            };
        }

        
        //Import tracks directly as immutable VoicePartDocs
        static public List<VoicePartDoc> LoadDoc(string file, ProjectDoc doc) {
            var (midi, ppq) = ReadMidiFile(file);
            return ParsePartDocs(midi, ppq, doc);
        }

        /// <summary>
        /// Reads the tempo map of a MIDI file without importing its notes.
        /// Tempos are scaled into this project's resolution (480 ticks/quarter).
        /// </summary>
        public static ImmutableArray<TempoPoint> ReadTempos(string file, int resolution = 480) {
            var (midi, ppq) = ReadMidiFile(file);
            return ParseTempos(midi.GetTempoMap(), ppq);
        }

        public static (MidiFile midi, short ppq) ReadMidiFileForImport(string file) => ReadMidiFile(file);

        static (MidiFile midi, short ppq) ReadMidiFile(string file) {
            // Detect MIDI text encoding.
            Encoding textEncoding = Encoding.UTF8;
            var encodingDetector = new EncodingDetector();
            encodingDetector.ReadFile(file);
            var encodingResult = encodingDetector.Detect();
            if (encodingResult != null) {
                textEncoding = encodingResult;
            }
            //Get midifile resolution
            var readingSettings = BaseReadingSettings();
            readingSettings.TextEncoding = textEncoding;
            var midi = MidiFile.Read(file, readingSettings);
            var timeDivision = (TicksPerQuarterNoteTimeDivision)midi.TimeDivision;
            return (midi, timeDivision.TicksPerQuarterNote);
        }

        /// <summary>
        /// Converts a MIDI tempo map into DAWNOU tempo points. Adaptively simplifies
        /// dense expressive tempo curves (e.g. a performed Mozart sonata with 3700+
        /// micro-changes) while keeping the timeline within a small tolerance, so the
        /// tempo markers, UI dialog and TimeAxis lookups stay usable.
        /// </summary>
        public static ImmutableArray<TempoPoint> ParseTempos(TempoMap tempoMap, short PPQ) {
            const int resolution = 480;
            const int maxPoints = 128;
            var raw = new List<TempoPoint>();
            var changes = tempoMap.GetTempoChanges();
            if (changes == null || !changes.Any()) {
                raw.Add(new TempoPoint(0, 120.0));
            } else {
                long firstTime = changes.First().Time;
                if (firstTime > 0) {
                    raw.Add(new TempoPoint(0, 120.0));
                }
                foreach (var change in changes) {
                    int pos = (int)(change.Time * resolution / PPQ);
                    double bpm = 60.0 / change.Value.MicrosecondsPerQuarterNote * 1000000.0;
                    if (raw.Count > 0 && raw[^1].Position == pos) {
                        raw[^1] = new TempoPoint(pos, bpm);
                    } else {
                        raw.Add(new TempoPoint(pos, bpm));
                    }
                }
            }
            return SimplifyTempos(raw, resolution, maxPoints);
        }

        /// <summary>
        /// Compresses a dense MIDI tempo map into at most <paramref name="maxPoints"/>
        /// tempo segments whose cumulative millisecond error against the original
        /// map is minimized. Preserves the opening BPM and the exact total duration,
        /// so playback timing and note placement stay aligned.
        /// </summary>
        internal static ImmutableArray<TempoPoint> SimplifyTempos(
                IReadOnlyList<TempoPoint> raw, int resolution, int maxPoints = 128) {
            if (raw.Count <= maxPoints) {
                return raw.ToImmutableArray();
            }
            int endTick = raw[^1].Position;
            if (endTick <= 0) {
                return raw.ToImmutableArray();
            }
            var cumulativeMs = new double[raw.Count];
            for (int i = 1; i < raw.Count; ++i) {
                int dt = raw[i].Position - raw[i - 1].Position;
                double bpm = raw[i - 1].Bpm > 0 ? raw[i - 1].Bpm : 120.0;
                cumulativeMs[i] = cumulativeMs[i - 1] + dt * 60000.0 / (bpm * resolution);
            }
            double totalMs = cumulativeMs[^1];

            // Choose segment boundaries at raw tempo ticks closest to equal
            // cumulative-ms quantiles, so the actual time curve is followed evenly
            // rather than being biased by regions with tiny BPM changes.
            var indices = new List<int> { 0, 1 };
            int remaining = Math.Max(0, maxPoints - 3);
            for (int k = 1; k <= remaining; ++k) {
                double targetMs = totalMs * k / (remaining + 1);
                int lo = 1, hi = raw.Count - 2;
                while (lo < hi) {
                    int mid = (lo + hi) / 2;
                    if (cumulativeMs[mid] < targetMs) lo = mid + 1;
                    else hi = mid;
                }
                int idx = (lo > 1 && Math.Abs(cumulativeMs[lo - 1] - targetMs) < Math.Abs(cumulativeMs[lo] - targetMs))
                    ? lo - 1 : lo;
                if (idx > indices[^1] && idx < raw.Count - 1) {
                    indices.Add(idx);
                }
            }
            indices.Add(raw.Count - 1);

            var result = ImmutableArray.CreateBuilder<TempoPoint>(indices.Count - 1);
            for (int i = 0; i + 1 < indices.Count; ++i) {
                int a = indices[i], b = indices[i + 1];
                int tickA = raw[a].Position, tickB = raw[b].Position;
                double deltaMs = cumulativeMs[b] - cumulativeMs[a];
                double avgBpm = deltaMs > 0 ? (tickB - tickA) * 60000.0 / (deltaMs * resolution) : raw[a].Bpm;
                avgBpm = Math.Clamp(avgBpm, 10.0, 1000.0);
                result.Add(new TempoPoint(tickA, avgBpm));
            }
            return result.ToImmutable();
        }

        private static double MsAtTick(
                IReadOnlyList<TempoPoint> raw, double[] cumulativeMs, int resolution,
                int tick, ref int hint) {
            int i = Math.Clamp(hint, 0, raw.Count - 1);
            if (i > 0 && raw[i].Position > tick) {
                i = 0;
            }
            while (i > 0 && raw[i].Position > tick) {
                --i;
            }
            while (i + 1 < raw.Count && raw[i + 1].Position <= tick) {
                ++i;
            }
            hint = i;
            double bpm = raw[i].Bpm > 0 ? raw[i].Bpm : 120.0;
            return cumulativeMs[i] + (tick - raw[i].Position) * 60000.0 / (bpm * resolution);
        }

        public static ImmutableArray<TimeSignaturePoint> ParseTimeSignatures(TempoMap tempoMap, short PPQ) {
            var list = ImmutableArray.CreateBuilder<TimeSignaturePoint>();
            var last = new TimeSignaturePoint(0, 4, 4);
            var changes = tempoMap.GetTimeSignatureChanges();
            if (changes != null && changes.Count() > 0) {
                if (changes.First().Time > 0) {
                    list.Add(last);
                }
                int lastTime = 0;
                foreach (var change in changes) {
                    var sig = change.Value;
                    var time = (int)(change.Time) / PPQ;
                    last = new TimeSignaturePoint(
                        last.BarPosition + (time - lastTime) * last.BeatUnit / 4 / last.BeatPerBar,
                        sig.Numerator,
                        sig.Denominator);
                    list.Add(last);
                    lastTime = time;
                }
            } else {
                list.Add(last);
            }
            return list.ToImmutable();
        }

        /// <summary>First MIDI program/bank setting on a track chunk, if any.</summary>
        public readonly record struct MidiProgram(int Channel, int Bank, int Patch);

        /// <summary>
        /// Reads the first ProgramChange and BankSelect of a track chunk. Handles
        /// both Running Status and DryWetMidi's event objects; returns null when the
        /// track has no program change.
        /// </summary>
        public static MidiProgram? ReadTrackProgram(TrackChunk trackChunk) {
            using var objectsManager = new TimedObjectsManager<TimedEvent>(trackChunk.Events);
            var events = objectsManager.Objects;
            int bankMsb = 0, bankLsb = 0;
            int? patch = null;
            int patchChannel = 0;
            foreach (var timed in events) {
                var e = timed.Event;
                if (e is ControlChangeEvent cc) {
                    int control = cc.ControlNumber;
                    if (control == 0) {
                        bankMsb = cc.ControlValue;
                    } else if (control == 32) {
                        bankLsb = cc.ControlValue;
                    }
                } else if (e is ProgramChangeEvent pc) {
                    patch = pc.ProgramNumber;
                    patchChannel = (int)pc.Channel;
                    break;
                }
            }
            if (!patch.HasValue) {
                return null;
            }
            int bank = patchChannel == 9 ? 128 : (bankMsb << 7) | bankLsb;
            return new MidiProgram(patchChannel, bank, patch.Value);
        }

        /// <summary>
        /// Resolves a MIDI program to a GM SoundFont instrument id + preset string.
        /// Returns null when no playable GM SoundFont is installed.
        /// </summary>
        public static (string InstrumentId, string Preset)? ResolveGeneralMidiInstrument(MidiProgram program) {
            if (program.Bank != 0 && program.Bank != 128) {
                return null;
            }
            var sf2 = InstrumentManager.Inst.Instruments
                .Where(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable)
                // Prefer a bank installed into DAWNOU's own Instruments folder over a
                // system one; among those prefer a full GM bank with both melodic and
                // drum presets (bank 0 and 128).
                .OrderByDescending(i => i.Id.StartsWith("sf2:", StringComparison.OrdinalIgnoreCase)
                    && !i.Id.Contains("sf2:system:", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(i => {
                    var p = SoundFontBundleInspector.ListPresets(i.Path);
                    return (p.Any(x => x.Bank == 0) ? 2 : 0) + (p.Any(x => x.Bank == 128) ? 1 : 0);
                })
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(i => {
                    var presets = SoundFontBundleInspector.ListPresets(i.Path);
                    return presets.Any(p => p.Bank == program.Bank && p.Patch == program.Patch);
                });
            if (sf2 == null) {
                return null;
            }
            return (sf2.Id, $"{program.Bank}:{program.Patch}");
        }

        static List<(VoicePartDoc Part, MidiProgram? Program)> ParsePartDocsWithPrograms(MidiFile midi, short ppq, ProjectDoc doc) {
            var resultParts = new List<(VoicePartDoc, MidiProgram?)>();
            foreach (TrackChunk trackChunk in midi.GetTrackChunks()) {
                var midiNoteList = trackChunk.GetNotes().ToList();
                if (midiNoteList.Count == 0) {
                    continue;
                }
                string partName = "New Part";
                var notes = new List<NoteDoc>(midiNoteList.Count);
                using (var objectsManager = new TimedObjectsManager<TimedEvent>(trackChunk.Events)) {
                    var events = objectsManager.Objects;
                    var trackName = events.Where(e => e.Event is SequenceTrackNameEvent)
                        .Select(e => ((SequenceTrackNameEvent)e.Event).Text).FirstOrDefault();
                    if (trackName != null) {
                        partName = trackName;
                    }
                    foreach (Melanchall.DryWetMidi.Interaction.Note midiNote in midiNoteList) {
                        notes.Add(NoteDoc.CreateDefault(
                            midiNote.NoteNumber,
                            (int)(midiNote.Time * doc.Resolution / ppq),
                            (int)(midiNote.Length * doc.Resolution / ppq)) with {
                                Velocity = NoteDoc.ClampVelocity((int)midiNote.Velocity),
                            });
                    }
                }
                notes.Sort((a, b) => {
                    int cmp = a.Position.CompareTo(b.Position);
                    return cmp != 0 ? cmp : a.Tone.CompareTo(b.Tone);
                });
                var part = new VoicePartDoc(
                    Id: Guid.NewGuid(),
                    Name: partName,
                    Comment: string.Empty,
                    TrackNo: 0,
                    Position: 0,
                    Duration: 0,
                    Notes: notes.ToImmutableArray());
                part = part with { Duration = Math.Max(0, part.GetMinDurTick(doc)) };
                resultParts.Add((part, ReadTrackProgram(trackChunk)));
            }
            return resultParts;
        }

        static List<VoicePartDoc> ParsePartDocs(MidiFile midi, short ppq, ProjectDoc doc) {
            return ParsePartDocsWithPrograms(midi, ppq, doc).Select(x => x.Part).ToList();
        }

        public static List<(VoicePartDoc Part, MidiProgram? Program)> LoadDocWithPrograms(
                MidiFile midi, short ppq, ProjectDoc doc) => ParsePartDocsWithPrograms(midi, ppq, doc);

        /// <summary>Import a MIDI file as tracks with GM instrument settings applied from ProgramChange events.</summary>
        public static ProjectDoc LoadProjectWithInstruments(string file) {
            var doc = LoadProject(file);
            var (midi, ppq) = ReadMidiFile(file);
            var parsed = ParsePartDocsWithPrograms(midi, ppq, doc);
            var tracks = doc.Tracks.ToBuilder();
            for (int i = 0; i < parsed.Count && i < tracks.Count; ++i) {
                var program = parsed[i].Program;
                if (!program.HasValue) {
                    continue;
                }
                var gm = ResolveGeneralMidiInstrument(program.Value);
                if (gm.HasValue) {
                    tracks[i] = tracks[i] with {
                        InstrumentId = gm.Value.InstrumentId,
                        InstrumentPreset = gm.Value.Preset,
                    };
                }
            }
            return doc with { Tracks = tracks.ToImmutable() };
        }

        static public void Save(string filePath, ProjectDoc doc) {
            var midiFile = new MidiFile();
            midiFile.TimeDivision = new TicksPerQuarterNoteTimeDivision((short)doc.Resolution);
            midiFile.Chunks.Add(new TrackChunk());
            using (TempoMapManager tempoMapManager = midiFile.ManageTempoMap()) {
                var lastSig = new TimeSignaturePoint(0, 4, 4);
                int lastTime = 0;
                foreach (var sig in doc.TimeAxis.TimeSignatures) {
                    int time = lastTime + (sig.BarPosition - lastSig.BarPosition) * lastSig.BeatPerBar * 4 / lastSig.BeatUnit * doc.Resolution;
                    tempoMapManager.SetTimeSignature(time, new TimeSignature(sig.BeatPerBar, sig.BeatUnit));
                    lastSig = sig;
                    lastTime = time;
                }
                foreach (var tempo in doc.TimeAxis.Tempos) {
                    tempoMapManager.SetTempo(tempo.Position, Tempo.FromBeatsPerMinute(tempo.Bpm));
                }
            }
            var trackChunks = new List<TrackChunk>();
            foreach (var track in doc.Tracks) {
                var chunk = new TrackChunk();
                using (var objectsManager = new TimedObjectsManager<TimedEvent>(chunk.Events)) {
                    objectsManager.Objects.Add(new TimedEvent(new SequenceTrackNameEvent(track.TrackName), 0));
                }
                trackChunks.Add(chunk);
            }
            foreach (var part in doc.Parts) {
                if (part is not VoicePartDoc voicePart || voicePart.TrackNo < 0 || voicePart.TrackNo >= trackChunks.Count) {
                    continue;
                }
                var trackChunk = trackChunks[voicePart.TrackNo];
                int partOffset = voicePart.Position;
                using (var objectsManager = new TimedObjectsManager<TimedEvent>(trackChunk.Events)) {
                    var events = objectsManager.Objects;
                    foreach (var note in voicePart.Notes) {
                        if (note.Tone < 0 || note.Tone > 127) {
                            continue;
                        }
                        // MIDI has no per-note volume, so the note's own volume rides on its
                        // velocity, and its tuning rides on the note's pitch. A note at the
                        // volume minimum is silent, so it gets the lowest velocity.
                        int velocity = NoteDoc.ClampVelocity(note.Velocity);
                        if (note.IsSilent) {
                            velocity = 1;
                        } else {
                            velocity = NoteDoc.ClampVelocity((int)Math.Round(
                                velocity * note.VolumeGain));
                        }
                        int tone = note.Tone + (int)Math.Round(note.Tuning / 100f);
                        if (tone < 0 || tone > 127) {
                            continue;
                        }
                        events.Add(new TimedEvent(new NoteOnEvent((SevenBitNumber)tone, (SevenBitNumber)velocity), note.Position + partOffset));
                        events.Add(new TimedEvent(new NoteOffEvent((SevenBitNumber)tone, (SevenBitNumber)0), note.Position + partOffset + note.Duration));
                    }
                }
            }
            foreach (var trackChunk in trackChunks) {
                midiFile.Chunks.Add(trackChunk);
            }
            midiFile.Write(filePath, true, settings: new WritingSettings {
                TextEncoding = Encoding.UTF8,
            });
        }
    }
}
