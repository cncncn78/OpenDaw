using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    /// <summary>
    /// Instrument tracks are polyphonic: drawing a new note over existing notes (or
    /// dragging an edge into a neighbour) must not auto-shorten the other notes.
    /// Vocal tracks keep the original monophonic auto-shortening behaviour.
    /// </summary>
    public class NoteOverlapEditPolicyTest {
        [Fact]
        public void InstrumentTrackKeepsOverlappingNotesWhenDrawing() {
            var project = OpenUtau.Test.TestProject.Create();
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Inst" };
            var oldNote = project.CreateNote(60, 0, 960);
            var newNote = project.CreateNote(64, 480, 480);
            part.notes.Add(oldNote);
            part.notes.Add(newNote);
            project.parts.Add(part);

            Assert.False(NoteOverlapEditPolicy.AutoShortenOverlappingNotes(project, part));
            Assert.Null(NoteOverlapEditPolicy.PreviousNoteToShorten(project, part, newNote));
        }

        [Fact]
        public void VocalTrackStillShortensTheNoteUnderTheNewNote() {
            var project = OpenUtau.Test.TestProject.Create();
            var part = new UVoicePart { trackNo = 1, position = 0, Duration = 1920, name = "Vox" };
            var oldNote = project.CreateNote(60, 0, 960);
            var newNote = project.CreateNote(64, 480, 480);
            part.notes.Add(oldNote);
            part.notes.Add(newNote);
            project.parts.Add(part);

            Assert.True(NoteOverlapEditPolicy.AutoShortenOverlappingNotes(project, part));
            Assert.Same(oldNote, NoteOverlapEditPolicy.PreviousNoteToShorten(project, part, newNote));
        }

        [Fact]
        public void OnlyInstrumentTracksDisableAutoShortening() {
            Assert.False(NoteOverlapEditPolicy.AutoShortenOverlappingNotes(UTrackType.Instrument));
            Assert.True(NoteOverlapEditPolicy.AutoShortenOverlappingNotes(UTrackType.Vocal));
            Assert.True(NoteOverlapEditPolicy.AutoShortenOverlappingNotes(UTrackType.Audio));
        }

        [Fact]
        public void NoPreviousNoteMeansNothingToShorten() {
            var project = OpenUtau.Test.TestProject.Create();
            var part = new UVoicePart { trackNo = 1, position = 0, Duration = 1920, name = "Vox" };
            var newNote = project.CreateNote(64, 480, 480);
            part.notes.Add(newNote);
            project.parts.Add(part);
            Assert.Null(NoteOverlapEditPolicy.PreviousNoteToShorten(project, part, newNote));
        }
    }
}
