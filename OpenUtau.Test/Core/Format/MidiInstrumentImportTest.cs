using System;
using System.IO;
using System.Linq;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using Xunit;
using DawMidiWriter = OpenUtau.Core.Format.MidiWriter;

namespace OpenUtau.Test.Core.Format {
    /// <summary>
    /// MIDI ProgramChange/BankSelect import: read the program of a MIDI track and
    /// map new-project MIDI tracks to the first playable SoundFont's matching
    /// bank:patch preset (adapted from PR #1's MIDI instrument import).
    /// </summary>
    public class MidiInstrumentImportTest {
        static string WriteMidi(int program, int channel = 0, int bank = 0) {
            var file = Path.Combine(Path.GetTempPath(), $"opendaw-prog-{Guid.NewGuid():N}.mid");
            var midi = new MidiFile { TimeDivision = new TicksPerQuarterNoteTimeDivision(480) };
            midi.Chunks.Add(new TrackChunk());
            var track = new TrackChunk();
            using (var mgr = new TimedObjectsManager<TimedEvent>(track.Events)) {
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

        static string? FindRepoRoot() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null) {
                if (Directory.Exists(Path.Combine(dir.FullName, "tools", "vsttest", "sf2"))) {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        [Fact]
        public void ReadTrackProgramDetectsProgramBankAndChannel() {
            string file = WriteMidi(40, channel: 2);
            try {
                var midi = MidiFile.Read(file, DawMidiWriter.BaseReadingSettings());
                var track = midi.GetTrackChunks().Last();
                var program = DawMidiWriter.ReadTrackProgram(track);
                Assert.NotNull(program);
                Assert.Equal(2, program!.Value.Channel);
                Assert.Equal(0, program.Value.Bank);
                Assert.Equal(40, program.Value.Patch);
            } finally {
                File.Delete(file);
            }
            string drums = WriteMidi(0, channel: 9, bank: 0);
            try {
                var midi = MidiFile.Read(drums, DawMidiWriter.BaseReadingSettings());
                var program = DawMidiWriter.ReadTrackProgram(midi.GetTrackChunks().Last());
                Assert.NotNull(program);
                Assert.Equal(128, program!.Value.Bank);
                Assert.Equal(9, program.Value.Channel);
            } finally {
                File.Delete(drums);
            }
        }

        [Fact]
        public void LoadProjectWithInstrumentsMapsGmProgramToSoundFontPreset() {
            string? root = FindRepoRoot();
            if (root == null) {
                return;
            }
            var manager = InstrumentManager.Inst;
            manager.InstallInstruments(Path.Combine(root, "tools", "vsttest", "sf2"));
            manager.Refresh();
            var sf2 = manager.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            if (sf2 == null) {
                return;
            }
            var presets = SoundFontBundleInspector.ListPresets(sf2.Path);
            var preset = presets.FirstOrDefault(p => p.Bank == 0 && p.Patch == 40);
            if (preset == null) {
                return;
            }
            string file = WriteMidi(40);
            try {
                var project = DawMidiWriter.LoadProjectWithInstruments(file);
                Assert.Single(project.tracks);
                Assert.Equal(UTrackType.Instrument, project.tracks[0].TrackType);
                Assert.Equal(sf2.Id, project.tracks[0].InstrumentId);
                Assert.Equal("0:40", project.tracks[0].InstrumentPreset);
                Assert.Single(project.parts);
                Assert.NotEmpty(((UVoicePart)project.parts[0]).notes);
            } finally {
                File.Delete(file);
            }
        }

        [Fact]
        public void PlainLoadProjectKeepsTracksVocal() {
            string file = WriteMidi(40);
            try {
                var project = DawMidiWriter.LoadProject(file);
                Assert.Single(project.tracks);
                Assert.Equal(UTrackType.Vocal, project.tracks[0].TrackType);
                Assert.Equal(string.Empty, project.tracks[0].InstrumentPreset);
            } finally {
                File.Delete(file);
            }
        }
    }
}
