using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using OpenUtau.Core.Doc;
using Xunit;

namespace OpenUtau.Core.Format.Tests {
    public class NoteParametersFormatTest {
        private static ProjectDoc CreateProject() {
            var track = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "Track 1");
            var changed = NoteDoc.CreateDefault(60, 0, 240) with {
                Velocity = 42,
                Pan = 12,
                VolumeDb = -7.5,
                Tuning = 35,
            };
            var part = new VoicePartDoc(
                Id: Guid.NewGuid(), Name: "Part 1", Comment: string.Empty, TrackNo: 0,
                Position: 0, Duration: 1920, Notes: ImmutableArray.Create(changed));
            return ProjectDoc.Empty with {
                Id = Guid.NewGuid(), Saved = true,
                Tracks = ImmutableArray.Create(track),
                Parts = ImmutableArray.Create<PartDoc>(part),
            };
        }

        private static string CreateTempDir() {
            string dir = Path.Combine(Path.GetTempPath(), "OpenUtauNoteParamTest", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void UdxRoundTripsNoteParametersAndTuning() {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "project.dnx");
            try {
                var project = CreateProject();
                Udx.Save(path, project);
                var loaded = Udx.Load(path);
                var note = Assert.IsType<VoicePartDoc>(loaded.Parts[0]).Notes.Single();
                Assert.Equal(42, note.Velocity);
                Assert.Equal(12, note.Pan);
                Assert.Equal(-7.5, note.VolumeDb);
                Assert.Equal(35, note.Tuning);
                Assert.Equal(60.35f, note.AdjustedTone, 4);
            } finally {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        [Fact]
        public void LegacyUdxNoteWithoutParametersGetsDefaults() {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "legacy.dnx");
            try {
                string projectId = Guid.NewGuid().ToString();
                string partId = Guid.NewGuid().ToString();
                string noteId = Guid.NewGuid().ToString();
                File.WriteAllText(path, $@"format: dawnou
version: 1
id: {projectId}
name: Legacy
tracks:
- id: {Guid.NewGuid()}
  track_name: Track 1
  track_color: Blue
  volume: 0
  pan: 0
parts:
- type: voice
  id: {partId}
  name: Part 1
  track_no: 0
  position: 0
  duration: 1920
  notes:
  - id: {noteId}
    position: 0
    duration: 480
    tone: 60
");
                var loaded = Udx.Load(path);
                var note = Assert.IsType<VoicePartDoc>(loaded.Parts[0]).Notes.Single();
                Assert.Equal(NoteDoc.DefaultVelocity, note.Velocity);
                Assert.Equal(NoteDoc.DefaultPan, note.Pan);
                Assert.Equal(0, note.VolumeDb);
                Assert.Equal(0, note.Tuning);
                Assert.Equal(60f, note.AdjustedTone);
                Assert.Equal(Guid.Parse(noteId), note.Id);
            } finally {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        [Fact]
        public void MidiCarriesVelocityScaledByVolumeAndTuningAsPitch() {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "project.mid");
            try {
                var project = CreateProject();
                MidiWriter.Save(path, project);
                var parts = MidiWriter.LoadDoc(path, ProjectDoc.Empty);
                var note = parts.SelectMany(p => p.Notes).Single();
                // -7.5 dB is about 0.42 of the level, so the velocity rides on it.
                Assert.Equal(18, note.Velocity);
                // 35 cents rounds to no semitone, so the pitch stays.
                Assert.Equal(60, note.Tone);
            } finally {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        [Fact]
        public void MidiGivesSilentNotesTheLowestVelocity() {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "silent.mid");
            try {
                var project = CreateProject();
                var part = (VoicePartDoc)project.Parts[0];
                project = project with {
                    Parts = ImmutableArray.Create<PartDoc>(part with {
                        Notes = part.Notes.Select(n => n with { VolumeDb = NoteDoc.MinVolumeDb }).ToImmutableArray(),
                    }),
                };
                MidiWriter.Save(path, project);
                var parts = MidiWriter.LoadDoc(path, ProjectDoc.Empty);
                var note = parts.SelectMany(p => p.Notes).Single();
                Assert.Equal(1, note.Velocity);
            } finally {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }
    }
}
