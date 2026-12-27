using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenUtau.Core.Execution;
using Xunit;

namespace OpenUtau.Core.Doc.Tests {
    public class BatchNoteCommandsTest {
        private static TrackDoc MakeTrack(string name = "Track 1") => new TrackDoc(
            Id: Guid.NewGuid(),
            TrackNo: 0,
            TrackName: name,
            TrackColor: "Blue",
            Mute: false,
            Solo: false,
            Muted: false,
            Volume: 0,
            Pan: 0,
            MixFx: null);

        private static VoicePartDoc MakeVoicePart(int trackNo = 0, int position = 0, int duration = 1920) => new VoicePartDoc(
            Id: Guid.NewGuid(),
            Name: "Part",
            Comment: string.Empty,
            TrackNo: trackNo,
            Position: position,
            Duration: duration,
            Notes: ImmutableArray<NoteDoc>.Empty);

        private static NoteDoc MakeNote(int position, int duration = 480, int tone = 60) => new NoteDoc(
            Id: Guid.NewGuid(),
            Position: position,
            Duration: duration,
            Tone: tone);

        private static VoicePartDoc PartDoc(Guid partId) {
            return Assert.IsType<VoicePartDoc>(
                DocManager.Inst.ProjectDoc.Parts.Single(p => p.Id == partId));
        }

        [Fact]
        public void UpdateNotesTransformsOnlyTargetsAndPreservesOrderUnlessPositionChanges() {
            var part = MakeVoicePart();
            var doc = ProjectDoc.Empty;
            doc = ProjectDocReducers.AddTrack(doc, MakeTrack());
            doc = ProjectDocReducers.AddPart(doc, part);
            var noteA = MakeNote(0, tone: 60);
            var noteB = MakeNote(960, tone: 61);
            var noteC = MakeNote(480, tone: 62);
            doc = ProjectDocReducers.AddNotes(doc, part.Id, new[] { noteA, noteB, noteC });

            var targetIds = new HashSet<Guid> { noteA.Id, noteC.Id };
            var updated = ProjectDocReducers.UpdateNotes(doc, part.Id, targetIds,
                n => n);
            var updatedPart = Assert.IsType<VoicePartDoc>(updated.Parts[0]);
            Assert.Equal(new[] { noteA.Id, noteC.Id, noteB.Id }, updatedPart.Notes.Select(n => n.Id));
            Assert.Equal(new[] { 60, 62, 61 }, updatedPart.Notes.Select(n => n.Tone));
            Assert.Same(noteB, updatedPart.Notes[2]);

            // A no-op transform and unknown ids keep the original document reference.
            Assert.Same(updated, ProjectDocReducers.UpdateNotes(updated, part.Id, targetIds, n => n));
            Assert.Same(updated, ProjectDocReducers.UpdateNotes(updated, part.Id,
                new HashSet<Guid> { Guid.NewGuid() }, n => n));

            // Position changes still re-sort using the same NoteDoc comparer as UpdateNote.
            var moved = ProjectDocReducers.UpdateNotes(updated, part.Id,
                new HashSet<Guid> { noteB.Id }, n => n with { Position = 120 });
            var movedPart = Assert.IsType<VoicePartDoc>(moved.Parts[0]);
            Assert.Equal(new[] { noteA.Id, noteB.Id, noteC.Id }, movedPart.Notes.Select(n => n.Id));
        }

    }
}
