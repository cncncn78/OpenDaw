using System.Linq;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Ustx {
    public class NotePitchEditPolicyTest {
        static UNote Note(int position, int duration, int tone = 60) {
            return new UNote { position = position, duration = duration, tone = tone };
        }

        [Fact]
        public void SingleNoteAtPositionIsEditableWithoutSelection() {
            var a = Note(0, 960);
            var notes = new[] { a };
            Assert.True(NotePitchEditPolicy.CanEditPitch(a, notes, tick: 240, selection: null, lockUnselected: true));
            Assert.True(NotePitchEditPolicy.CanEditPitch(a, notes, tick: 0, selection: null, lockUnselected: true));
        }

        [Fact]
        public void ChordsRequireTheTargetNoteToBeSelected() {
            var a = Note(0, 960, 60);
            var b = Note(0, 960, 64);
            var c = Note(0, 960, 67);
            var notes = new[] { a, b, c };
            // Nothing selected: the target is ambiguous, so no note may be edited.
            Assert.False(NotePitchEditPolicy.CanEditPitch(a, notes, tick: 240, selection: null, lockUnselected: true));
            Assert.False(NotePitchEditPolicy.CanEditPitch(b, notes, tick: 240, selection: null, lockUnselected: true));
            Assert.False(NotePitchEditPolicy.CanEditPitch(c, notes, tick: 240, selection: null, lockUnselected: true));
            // Selecting one chord tone unlocks only that note's PIT parameters.
            Assert.True(NotePitchEditPolicy.CanEditPitch(a, notes, tick: 240, selection: new[] { a }, lockUnselected: true));
            Assert.False(NotePitchEditPolicy.CanEditPitch(b, notes, tick: 240, selection: new[] { a }, lockUnselected: true));
            Assert.False(NotePitchEditPolicy.CanEditPitch(c, notes, tick: 240, selection: new[] { a }, lockUnselected: true));
        }

        [Fact]
        public void SingleNoteAtAClickedTimeAmongOtherNotesIsEditable() {
            // A chord at 0-960 and a later solo note at 1440-1920.
            var a = Note(0, 960, 60);
            var b = Note(0, 960, 64);
            var solo = Note(1440, 480, 67);
            var notes = new[] { a, b, solo };
            // Clicking the solo note's time: only one note occupies it.
            Assert.True(NotePitchEditPolicy.CanEditPitch(solo, notes, tick: 1500, selection: null, lockUnselected: true));
            // Clicking the chord's time still needs a selection.
            Assert.False(NotePitchEditPolicy.CanEditPitch(a, notes, tick: 240, selection: null, lockUnselected: true));
            // A solo note overlapping one chord note is ambiguous at the overlap.
            var overlap = Note(480, 960, 72);
            var withOverlap = new[] { a, b, overlap };
            Assert.False(NotePitchEditPolicy.CanEditPitch(overlap, withOverlap, tick: 600, selection: null, lockUnselected: true));
            Assert.True(NotePitchEditPolicy.CanEditPitch(overlap, withOverlap, tick: 1200, selection: null, lockUnselected: true));
        }

        [Fact]
        public void TurningThePreferenceOffRestoresPermissivePitchEditing() {
            var a = Note(0, 960, 60);
            var b = Note(0, 960, 64);
            Assert.True(NotePitchEditPolicy.CanEditPitch(a, new[] { a, b }, tick: 240, selection: null, lockUnselected: false));
        }

        [Fact]
        public void OverlappingInstrumentNotesStayValidAndKeepNormalColourState() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Chords" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            part.notes.Add(project.CreateNote(64, 0, 960));
            part.notes.Add(project.CreateNote(67, 480, 960));
            project.parts.Add(part);
            project.ValidateFull();
            Assert.All(part.notes, note => {
                Assert.False(note.Error, "instrument overlap must not be an error");
                Assert.False(note.OverlapError, "instrument overlap must not set OverlapError");
            });
        }

        [Fact]
        public void OverlappingVocalNotesStillReportOverlapError() {
            var project = OpenUtau.Test.TestProject.Create();
            var vocalTrack = project.tracks[1];
            vocalTrack.Singer = null;
            var part = new UVoicePart { trackNo = 1, position = 0, Duration = 1920, name = "Vocal" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            part.notes.Add(project.CreateNote(64, 240, 480));
            project.parts.Add(part);
            project.ValidateFull();
            Assert.Contains(part.notes, note => note.OverlapError);
        }
    }
}
