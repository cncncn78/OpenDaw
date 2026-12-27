using System;
using System.Collections.Immutable;
using System.IO;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using Xunit;
using DawkMidiWriter = OpenUtau.Core.Format.MidiWriter;

namespace OpenUtau.Test.Core.Format {
    public class MidiTempoImportTest {
        static string WriteMidi(double bpm, int ppq = 480) {
            var file = Path.Combine(Path.GetTempPath(), $"dawnou-tempo-{Guid.NewGuid():N}.mid");
            var midi = new MidiFile { TimeDivision = new TicksPerQuarterNoteTimeDivision((short)ppq) };
            midi.Chunks.Add(new TrackChunk());
            var notes = new TrackChunk();
            using (var objectsManager = new TimedObjectsManager<TimedEvent>(notes.Events)) {
                objectsManager.Objects.Add(new TimedEvent(new NoteOnEvent((SevenBitNumber)60, (SevenBitNumber)100), 0));
                objectsManager.Objects.Add(new TimedEvent(new NoteOffEvent((SevenBitNumber)60, (SevenBitNumber)0), ppq));
            }
            midi.Chunks.Add(notes);
            using (var tempoMapManager = midi.ManageTempoMap()) {
                tempoMapManager.SetTempo(0, Tempo.FromBeatsPerMinute(bpm));
            }
            midi.Write(file, true);
            return file;
        }

        [Fact]
        public void ReadTemposDetectsBpm() {
            string file = WriteMidi(93);
            try {
                var tempos = DawkMidiWriter.ReadTempos(file);
                Assert.Single(tempos);
                Assert.Equal(0, tempos[0].Position);
                Assert.InRange(tempos[0].Bpm, 92.99, 93.01);
            } finally {
                File.Delete(file);
            }
        }

        [Fact]
        public void LoadProjectAppliesMidiTempo() {
            string file = WriteMidi(93);
            try {
                var doc = DawkMidiWriter.LoadProject(file);
                Assert.Single(doc.TimeAxis.Tempos);
                Assert.InRange(doc.TimeAxis.Tempos[0].Bpm, 92.99, 93.01);
            } finally {
                File.Delete(file);
            }
        }

        [Fact]
        public void SetTempoMapCommandReplacesTempos() {
            var doc = ProjectDoc.Empty with {
                Tracks = ImmutableArray.Create(TrackDoc.CreateDefault(ProjectDoc.Empty, 0)),
            };
            var cmd = new SetTempoMapCommand(ImmutableArray.Create(new TempoPoint(0, 93.0)));
            var next = cmd.Reduce(doc);
            Assert.Single(next.TimeAxis.Tempos);
            Assert.Equal(93.0, next.TimeAxis.Tempos[0].Bpm);
        }
    }
}
