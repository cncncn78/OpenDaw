using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Format;
using OpenUtau.Core.Instruments;
using Xunit;
using DawkMidiWriter = OpenUtau.Core.Format.MidiWriter;

namespace OpenUtau.Test.Core.Format {
    public class MidiInstrumentImportTest {
        static string WriteMidi(int program, int channel = 0, int bank = 0) {
            var file = Path.Combine(Path.GetTempPath(), $"dawnou-prog-{Guid.NewGuid():N}.mid");
            var midi = new MidiFile { TimeDivision = new TicksPerQuarterNoteTimeDivision(480) };
            midi.Chunks.Add(new TrackChunk());
            var track = new TrackChunk();
            using (var mgr = new TimedObjectsManager<TimedEvent>(track.Events)) {
                int status = 0xC0 | (channel & 0xF);
                if (bank != 0) {
                    mgr.Objects.Add(new TimedEvent(new ControlChangeEvent((SevenBitNumber)bank, (SevenBitNumber)0) { Channel = (FourBitNumber)channel }, 0));
                }
                mgr.Objects.Add(new TimedEvent(new ProgramChangeEvent((SevenBitNumber)program) { Channel = (FourBitNumber)channel }, 0));
                mgr.Objects.Add(new TimedEvent(new NoteOnEvent((SevenBitNumber)60, (SevenBitNumber)100) { Channel = (FourBitNumber)channel }, 0));
                mgr.Objects.Add(new TimedEvent(new NoteOffEvent((SevenBitNumber)60, (SevenBitNumber)0) { Channel = (FourBitNumber)channel }, 480));
            }
            midi.Chunks.Add(track);
            midi.Write(file, true);
            return file;
        }

        [Fact]
        public void ReadTrackProgramDetectsProgramAndBank() {
            string file = WriteMidi(40, channel: 2);
            try {
                var (midi, _) = DawkMidiWriter.ReadMidiFileForImport(file);
                var track = midi.GetTrackChunks().Last();
                var program = DawkMidiWriter.ReadTrackProgram(track);
                Assert.NotNull(program);
                Assert.Equal(2, program.Value.Channel);
                Assert.Equal(0, program.Value.Bank);
                Assert.Equal(40, program.Value.Patch);
            } finally {
                File.Delete(file);
            }
        }

        [Fact]
        public void LoadProjectWithInstrumentsMapsGmProgram() {
            var sf2 = InstrumentManager.Inst.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            if (sf2 == null) {
                return; // no GM bank installed
            }
            var presets = SoundFontBundleInspector.ListPresets(sf2.Path);
            var preset = presets.FirstOrDefault(p => p.Bank == 0 && p.Patch == 40);
            if (preset == null) {
                return;
            }
            string file = WriteMidi(40);
            try {
                var doc = DawkMidiWriter.LoadProjectWithInstruments(file);
                Assert.Single(doc.Tracks);
                Assert.Equal(sf2.Id, doc.Tracks[0].InstrumentId);
                Assert.Equal("0:40", doc.Tracks[0].InstrumentPreset);
            } finally {
                File.Delete(file);
            }
        }

        [Fact]
        public void MozartK284ImportsTrackPrograms() {
            var file = "/home/ricky/.dsh/attachments/v1/files/28/28bfa4328e7146c3319854f63b5ff621d5686396832f751d2b6b7732bdb2c9e1/莫扎特D大调钢琴奏鸣曲 K.284.mid";
            if (!File.Exists(file)) {
                return;
            }
            var (midi, _) = DawkMidiWriter.ReadMidiFileForImport(file);
            var programs = midi.GetTrackChunks().Select(t => DawkMidiWriter.ReadTrackProgram(t)).ToList();
            Assert.Contains(programs, p => p.HasValue && p.Value.Patch == 0);
            var doc = DawkMidiWriter.LoadProjectWithInstruments(file);
            Assert.Equal(2, doc.Tracks.Length);
            Assert.All(doc.Tracks, t => Assert.False(string.IsNullOrEmpty(t.InstrumentId)));
        }
    }
}
