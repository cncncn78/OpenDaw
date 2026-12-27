using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenUtau.Core.Execution;
using Xunit;

namespace OpenUtau.Core.Doc.Tests {
    public class ProjectDocReducerTest {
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

        [Fact]
        public void PureReducersPreserveStructuralSharingAndMaintainOrder() {
            var track1 = MakeTrack("T1");
            var track2 = MakeTrack("T2");
            var part1 = MakeVoicePart(trackNo: 0);
            var part2 = MakeVoicePart(trackNo: 1);

            var doc = ProjectDoc.Empty;
            doc = ProjectDocReducers.AddTrack(doc, track1);
            doc = ProjectDocReducers.AddTrack(doc, track2);
            doc = ProjectDocReducers.AddPart(doc, part1);
            doc = ProjectDocReducers.AddPart(doc, part2);

            var noteB = MakeNote(480);
            var noteA = MakeNote(0);
            var withNotes = ProjectDocReducers.AddNotes(doc, part1.Id, new[] { noteB, noteA });

            // Unchanged track & part2 references are structurally shared.
            Assert.True(doc.Tracks == withNotes.Tracks);
            Assert.Same(doc.Parts[1], withNotes.Parts[1]);
            Assert.NotSame(doc.Parts[0], withNotes.Parts[0]);

            var vp = Assert.IsType<VoicePartDoc>(withNotes.Parts[0]);
            Assert.Equal(new[] { noteA.Id, noteB.Id }, new[] { vp.Notes[0].Id, vp.Notes[1].Id });

            // Move noteA past noteB -> re-sorted automatically.
            var moved = ProjectDocReducers.MoveNotes(withNotes, part1.Id, new HashSet<Guid> { noteA.Id }, deltaPos: 960, deltaTone: 2);
            var movedVp = Assert.IsType<VoicePartDoc>(moved.Parts[0]);
            Assert.Equal(noteB.Id, movedVp.Notes[0].Id);
            Assert.Equal(noteA.Id, movedVp.Notes[1].Id);
            Assert.Equal(62, movedVp.Notes[1].Tone);

            // Removing track1 drops its parts and renumbers track2 + part2.
            var removedTrack = ProjectDocReducers.RemoveTrack(moved, track1.Id);
            Assert.Single(removedTrack.Tracks);
            Assert.Equal(0, removedTrack.Tracks[0].TrackNo);
            Assert.Single(removedTrack.Parts);
            Assert.Equal(0, removedTrack.Parts[0].TrackNo);
        }

        [Fact]
        public void DocUndoStackCoalescesGroupsSupportsRollbackAndEnforcesLimit() {
            var stack = new DocUndoStack(() => 2);
            var d0 = ProjectDoc.Empty;

            // Grouped gesture coalesces multiple edits into 1 undo entry.
            stack.BeginGroup(d0, "command.note.move");
            var d1 = ProjectDocReducers.SetKey(d0, 1);
            stack.Record(d0, d1);
            var d2 = ProjectDocReducers.SetKey(d1, 2);
            stack.Record(d1, d2);
            Assert.True(stack.CommitGroup(d2));
            Assert.Equal(1, stack.UndoCount);
            Assert.True(stack.TryGetUndoName(out var name));
            Assert.Equal("command.note.move", name);

            // Rollback returns the pre-group snapshot without adding to undo stack.
            stack.BeginGroup(d2, "command.cancelled");
            var dTemp = ProjectDocReducers.SetKey(d2, 99);
            stack.Record(d2, dTemp);
            Assert.Same(d2, stack.RollbackGroup());
            Assert.Equal(1, stack.UndoCount);

            // Undo & redo restore exact snapshots.
            Assert.True(stack.TryUndo(out var undone));
            Assert.Same(d0, undone);
            Assert.True(stack.TryRedo(out var redone));
            Assert.Same(d2, redone);

            // Limit of 2 evicts oldest entry.
            var d3 = ProjectDocReducers.SetKey(d2, 3);
            var d4 = ProjectDocReducers.SetKey(d3, 4);
            stack.Record(d2, d3, "step3");
            stack.Record(d3, d4, "step4");
            Assert.Equal(2, stack.UndoCount);
            Assert.True(stack.TryUndo(out var u1));
            Assert.Same(d3, u1);
            Assert.True(stack.TryUndo(out var u2));
            Assert.Same(d2, u2);
            Assert.False(stack.TryUndo(out _));
        }

        [Fact]
        public void DocUndoStackTracksMonotonicEntryIdsAndTagsAcrossBranches() {
            var stack = new DocUndoStack(() => 10);
            var d0 = ProjectDoc.Empty;
            Assert.Equal(0, stack.CurrentEntryId);

            var d1 = ProjectDocReducers.SetKey(d0, 1);
            stack.BeginGroup(d0, "edit1");
            Assert.True(stack.CommitGroup(d1, tag: "tag1"));
            long id1 = stack.CurrentEntryId;
            Assert.True(id1 > 0);

            Assert.True(stack.TryUndoEntry(out var undone));
            Assert.Equal(id1, undone.Id);
            Assert.Equal("tag1", undone.Tag);
            Assert.Same(d0, undone.Before);
            Assert.Same(d1, undone.After);
            Assert.Equal(0, stack.CurrentEntryId);

            Assert.True(stack.TryRedoEntry(out var redone));
            Assert.Equal(id1, redone.Id);
            Assert.Equal("tag1", redone.Tag);
            Assert.Equal(id1, stack.CurrentEntryId);

            // Undo back and create a new branch: new entry gets a strictly greater id so savedEntryId != new branch.
            Assert.True(stack.TryUndoEntry(out _));
            var d2 = ProjectDocReducers.SetKey(d0, 2);
            stack.BeginGroup(d0, "edit2");
            Assert.True(stack.CommitGroup(d2, tag: "tag2"));
            Assert.True(stack.CurrentEntryId > id1);
            Assert.Equal(0, stack.RedoCount);
        }
    }
    public class NoteParametersReducerTest {
        private static ProjectDoc ProjectWithNotes(out VoicePartDoc part, out NoteDoc first, out NoteDoc second) {
            var track = new TrackDoc(
                Id: Guid.NewGuid(), TrackNo: 0, TrackName: "Track 1", TrackColor: "Blue",
                Mute: false, Solo: false, Muted: false, Volume: 0, Pan: 0, MixFx: null);
            first = NoteDoc.CreateDefault(60, 0, 240);
            second = NoteDoc.CreateDefault(64, 0, 480);
            part = new VoicePartDoc(
                Id: Guid.NewGuid(), Name: "Part 1", Comment: string.Empty, TrackNo: 0,
                Position: 0, Duration: 1920, Notes: ImmutableArray.Create(first, second));
            return ProjectDoc.Empty with {
                Id = Guid.NewGuid(), Saved = true,
                Tracks = ImmutableArray.Create(track),
                Parts = ImmutableArray.Create<PartDoc>(part),
            };
        }

        [Fact]
        public void NoteParametersClampToRangesAndNoOpKeepsDocument() {
            var doc = ProjectDoc.Empty;
            var note = NoteDoc.CreateDefault(60, 0, 240) with {
                Velocity = 200, Pan = -10, VolumeDb = 50, Tuning = -150,
            };
            var normalized = NoteDoc.Normalize(note);
            Assert.Equal(NoteDoc.MaxVelocity, normalized.Velocity);
            Assert.Equal(NoteDoc.MinPan, normalized.Pan);
            Assert.Equal(NoteDoc.MaxVolumeDb, normalized.VolumeDb);
            Assert.Equal(NoteDoc.MinTuningCents, normalized.Tuning);
            Assert.Equal(60 + NoteDoc.MinTuningCents / 100f, normalized.AdjustedTone);

            var low = NoteDoc.Normalize(note with { Velocity = 0, Pan = 200, VolumeDb = -99, Tuning = 200 });
            Assert.Equal(NoteDoc.MinVelocity, low.Velocity);
            Assert.Equal(NoteDoc.MaxPan, low.Pan);
            Assert.Equal(NoteDoc.MinVolumeDb, low.VolumeDb);
            Assert.Equal(NoteDoc.MaxTuningCents, low.Tuning);
            Assert.True(low.IsSilent);
            Assert.Equal(0, low.VolumeGain);
            Assert.False((low with { VolumeDb = -31.99 }).IsSilent);
            Assert.True((low with { VolumeDb = -31.99 }).VolumeGain > 0);
        }

        [Fact]
        public void SetNoteParametersOneUndoAndSilentVolume() {
            var project = ProjectWithNotes(out var part, out var first, out var second);
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            var updates = new Dictionary<Guid, NoteDoc> {
                [first.Id] = first with { Velocity = 40, Pan = 10, VolumeDb = -32, Tuning = 25 },
                [second.Id] = second with { Velocity = 120, Pan = 100, VolumeDb = 6, Tuning = -50 },
            };
            DocManager.Inst.StartUndoGroup("command.note.parameters");
            Assert.True(DocManager.Inst.ExecuteDocEdit(
                doc => ProjectDocReducers.SetNoteParameters(doc, part.Id, updates)));
            DocManager.Inst.EndUndoGroup();

            var vp = Assert.IsType<VoicePartDoc>(DocManager.Inst.ProjectDoc.Parts[0]);
            var editedFirst = vp.FindNote(first.Id)!;
            Assert.Equal(40, editedFirst.Velocity);
            Assert.Equal(10, editedFirst.Pan);
            Assert.Equal(-32, editedFirst.VolumeDb);
            Assert.True(editedFirst.IsSilent);
            Assert.Equal(0, editedFirst.VolumeGain);
            Assert.Equal(25, editedFirst.Tuning);
            Assert.Equal(60.25f, editedFirst.AdjustedTone);
            var editedSecond = vp.FindNote(second.Id)!;
            Assert.Equal(120, editedSecond.Velocity);
            Assert.Equal(100, editedSecond.Pan);
            Assert.Equal(6, editedSecond.VolumeDb);
            Assert.Equal(-50, editedSecond.Tuning);

            var current = DocManager.Inst.ProjectDoc;
            Assert.Same(current, ProjectDocReducers.SetNoteParameters(current, part.Id, updates));

            DocManager.Inst.Undo();
            vp = Assert.IsType<VoicePartDoc>(DocManager.Inst.ProjectDoc.Parts[0]);
            Assert.Equal(100, vp.FindNote(first.Id)!.Velocity);
            Assert.Equal(64, vp.FindNote(first.Id)!.Pan);
            Assert.Equal(0, vp.FindNote(first.Id)!.VolumeDb);
            Assert.Equal(0, vp.FindNote(first.Id)!.Tuning);
            Assert.Equal(100, vp.FindNote(second.Id)!.Velocity);
        }
    }

    public class DocManagerReducerTest {
        private static ProjectDoc MakeProject(out VoicePartDoc part, out NoteDoc note) {
            var track = new TrackDoc(
                Id: Guid.NewGuid(),
                TrackNo: 0,
                TrackName: "Track 1",
                TrackColor: "Blue",
                Mute: false,
                Solo: false,
                Muted: false,
                Volume: 0,
                Pan: 0,
                MixFx: null);
            note = NoteDoc.CreateDefault(60, 240, 480);
            part = new VoicePartDoc(
                Id: Guid.NewGuid(),
                Name: "Part 1",
                Comment: string.Empty,
                TrackNo: 0,
                Position: 0,
                Duration: 1920,
                Notes: ImmutableArray.Create(note));
            return ProjectDoc.Empty with {
                Id = Guid.NewGuid(),
                Saved = true,
                Tracks = ImmutableArray.Create(track),
                Parts = ImmutableArray.Create<PartDoc>(part),
            };
        }

        [Fact]
        public void ExecuteDocEditSupportsUndoRedoRollbackAndSaveState() {
            var project = MakeProject(out var part, out var note);
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            Assert.True(DocManager.Inst.ChangesSaved);

            // Direct reducer edit outside a group.
            Assert.True(DocManager.Inst.ExecuteDocEdit(
                doc => ProjectDocReducers.SetKey(doc, 5),
                nameKey: "command.key.change"));
            Assert.Equal(5, DocManager.Inst.ProjectDoc.Key);
            Assert.Equal(5, AppSession.Current.DocStore.Doc.Key);
            Assert.False(DocManager.Inst.ChangesSaved);
            Assert.True(DocManager.Inst.GetUndoState(out var undoName));
            Assert.Equal("command.key.change", undoName);

            // Undo & redo restore the published document.
            DocManager.Inst.Undo();
            Assert.Equal(0, AppSession.Current.DocStore.Doc.Key);
            Assert.True(DocManager.Inst.ChangesSaved);

            DocManager.Inst.Redo();
            Assert.Equal(5, AppSession.Current.DocStore.Doc.Key);

            // Grouped reducer edits coalesce and support RollBackUndoGroup.
            DocManager.Inst.StartUndoGroup("command.note.edit");
            var movedDoc = DocManager.Inst.ProjectDoc;
            var moved = ProjectDocReducers.MoveNotes(movedDoc, part.Id, new HashSet<Guid> { note.Id }, 120, 2);
            Assert.True(DocManager.Inst.ExecuteDocEdit(_ => moved));
            var movedNote = Assert.IsType<VoicePartDoc>(DocManager.Inst.ProjectDoc.Parts[0]).FindNote(note.Id)!;
            Assert.Equal(360, movedNote.Position);
            Assert.Equal(62, movedNote.Tone);

            DocManager.Inst.RollBackUndoGroup();
            var rolledBackNote = Assert.IsType<VoicePartDoc>(DocManager.Inst.ProjectDoc.Parts[0]).FindNote(note.Id)!;
            Assert.Equal(240, rolledBackNote.Position);
            Assert.Equal(60, rolledBackNote.Tone);

            Assert.True(DocManager.Inst.ExecuteDocEdit(
                doc => ProjectDocReducers.UpdateNote(doc, part.Id, note.Id, n => n with { Tone = n.Tone })));
            DocManager.Inst.EndUndoGroup();
            Assert.Equal(60, Assert.IsType<VoicePartDoc>(DocManager.Inst.ProjectDoc.Parts[0]).FindNote(note.Id)!.Tone);

            DocManager.Inst.Undo();
            Assert.Equal(60, Assert.IsType<VoicePartDoc>(DocManager.Inst.ProjectDoc.Parts[0]).FindNote(note.Id)!.Tone);
            Assert.Equal(5, DocManager.Inst.ProjectDoc.Key);
        }

        [Fact]
        public void UndoKeepsSaveLocationAndSelectorsButUndoesMixerEdits() {
            var project = MakeProject(out var part, out var note);
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            var trackId = DocManager.Inst.ProjectDoc.Tracks[0].Id;

            Assert.True(DocManager.Inst.ExecuteDocEdit(
                doc => ProjectDocReducers.SetKey(doc, 5),
                nameKey: "command.key.change"));
            // The save location is edited without undo steps.
            DocManager.Inst.ApplyTransientDocEdit(
                doc => doc with { FilePath = "saved-as.dnx", Saved = true },
                notify: false);

            void AssertKept() {
                var doc = DocManager.Inst.ProjectDoc;
                Assert.Equal("saved-as.dnx", doc.FilePath);
                Assert.True(doc.Saved);
            }

            DocManager.Inst.Undo();
            Assert.Equal(0, DocManager.Inst.ProjectDoc.Key);
            AssertKept();
            DocManager.Inst.Redo();
            Assert.Equal(5, DocManager.Inst.ProjectDoc.Key);
            AssertKept();

            // A fader drag is one undo step; Muted follows Mute and Solo.
            DocManager.Inst.StartUndoGroup("command.track.volume");
            DocManager.Inst.ExecuteCmd(new SetTrackVolumeCommand(trackId, -3));
            DocManager.Inst.ExecuteCmd(new SetTrackVolumeCommand(trackId, -6));
            DocManager.Inst.EndUndoGroup();
            DocManager.Inst.StartUndoGroup("command.track.mute");
            DocManager.Inst.ExecuteCmd(new SetTracksMuteSoloCommand(new Dictionary<Guid, bool> { [trackId] = true }, null));
            DocManager.Inst.EndUndoGroup();
            Assert.Equal(-6, DocManager.Inst.ProjectDoc.Tracks[0].Volume);
            Assert.True(DocManager.Inst.ProjectDoc.Tracks[0].Muted);

            DocManager.Inst.Undo();
            Assert.False(DocManager.Inst.ProjectDoc.Tracks[0].Mute);
            Assert.False(DocManager.Inst.ProjectDoc.Tracks[0].Muted);
            Assert.Equal(-6, DocManager.Inst.ProjectDoc.Tracks[0].Volume);
            DocManager.Inst.Undo();
            Assert.Equal(0, DocManager.Inst.ProjectDoc.Tracks[0].Volume);
            Assert.Equal(5, DocManager.Inst.ProjectDoc.Key);
            DocManager.Inst.Redo();
            Assert.Equal(-6, DocManager.Inst.ProjectDoc.Tracks[0].Volume);
            AssertKept();

            // Rolling back a gesture keeps the save location set during it.
            DocManager.Inst.StartUndoGroup("command.note.edit");
            Assert.True(DocManager.Inst.ExecuteDocEdit(
                doc => ProjectDocReducers.UpdateNote(doc, part.Id, note.Id, n => n with { Tone = n.Tone })));
            DocManager.Inst.ApplyTransientDocEdit(doc => doc with { FilePath = "moved.dnx" }, notify: false);
            DocManager.Inst.RollBackUndoGroup();
            DocManager.Inst.EndUndoGroup();
            Assert.Equal(60, Assert.IsType<VoicePartDoc>(DocManager.Inst.ProjectDoc.Parts[0]).FindNote(note.Id)!.Tone);
            Assert.Equal("moved.dnx", DocManager.Inst.ProjectDoc.FilePath);
        }

        [Fact]
        public void ExecuteDocEditMultiStepReducersAndUndoParity() {
            var project = MakeProject(out var part, out var note);
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));

            DocManager.Inst.StartUndoGroup("test.reducers");
            DocManager.Inst.ExecuteDocEdit(doc => ProjectDocReducers.SetKey(doc, 2));
            DocManager.Inst.ExecuteDocEdit(doc => ProjectDocReducers.SetTempo(doc, 0, 135));
            DocManager.Inst.ExecuteDocEdit(doc => ProjectDocReducers.MovePart(doc, part.Id, 480, 0));
            DocManager.Inst.ExecuteDocEdit(doc => ProjectDocReducers.RenamePart(doc, part.Id, "Renamed"));
            DocManager.Inst.ExecuteDocEdit(doc => ProjectDocReducers.MoveNotes(doc, part.Id, new HashSet<Guid> { note.Id }, 120, 3));
            DocManager.Inst.ExecuteDocEdit(doc => ProjectDocReducers.ResizeNotes(doc, part.Id, new HashSet<Guid> { note.Id }, 240));
            DocManager.Inst.ExecuteDocEdit(doc => ProjectDocReducers.UpdateNote(doc, part.Id, note.Id, n => n));
            DocManager.Inst.EndUndoGroup();

            var doc = AppSession.Current.DocStore.Doc;
            Assert.Equal(2, doc.Key);
            Assert.Equal(135, doc.TimeAxis.Tempos[0].Bpm);
            var vp = Assert.IsType<VoicePartDoc>(doc.Parts[0]);
            Assert.Equal(480, vp.Position);
            Assert.Equal("Renamed", vp.Name);
            Assert.Single(vp.Notes);
            Assert.Equal(360, vp.Notes[0].Position);
            Assert.Equal(720, vp.Notes[0].Duration);
            Assert.Equal(63, vp.Notes[0].Tone);
            Assert.Equal(63, vp.Notes[0].Tone);

            // Undo restores the immutable document cleanly.
            DocManager.Inst.Undo();
            var undoneDoc = AppSession.Current.DocStore.Doc;
            Assert.Equal(0, undoneDoc.Key);
            Assert.Equal(120, undoneDoc.TimeAxis.Tempos[0].Bpm);
            var undoneVp = Assert.IsType<VoicePartDoc>(undoneDoc.Parts[0]);
            Assert.Equal(0, undoneVp.Position);
            Assert.Equal("Part 1", undoneVp.Name);
            Assert.Equal(240, undoneVp.Notes[0].Position);
            Assert.Equal(480, undoneVp.Notes[0].Duration);
            Assert.Equal(60, undoneVp.Notes[0].Tone);
            Assert.Equal(60, undoneVp.Notes[0].Tone);
        }

    }
}
