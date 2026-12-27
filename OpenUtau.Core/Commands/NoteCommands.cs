using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenUtau.Core.Doc;

namespace OpenUtau.Core {
    public abstract class NoteCommand : DocEditCommand {
        public Guid PartId { get; }
        public Guid[] TargetNoteIds { get; }
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        protected NoteCommand(Guid partId, Guid noteId) {
            PartId = partId;
            TargetNoteIds = new Guid[] { noteId };
        }
        protected NoteCommand(Guid partId, IEnumerable<Guid> noteIds) {
            PartId = partId;
            TargetNoteIds = noteIds.ToArray();
        }
        protected HashSet<Guid> NoteIds() {
            var ids = new HashSet<Guid>(TargetNoteIds.Length);
            for (int i = 0; i < TargetNoteIds.Length; i++) {
                ids.Add(TargetNoteIds[i]);
            }
            return ids;
        }
        protected static ProjectDoc EnsurePartDurationForLastNote(ProjectDoc doc, Guid partId, Guid lastNoteId) {
            if (!doc.TryGetPart(partId, out var part) || part is not VoicePartDoc vp) {
                return doc;
            }
            for (int i = vp.Notes.Length - 1; i >= 0; i--) {
                if (vp.Notes[i].Id == lastNoteId) {
                    doc.TimeAxis.TickPosToBarBeat(vp.Position + vp.Notes[i].End - 1, out int bar, out int _, out int _);
                    int minDurTick = doc.TimeAxis.BarBeatToTickPos(bar + 2, 0) - vp.Position;
                    return vp.Duration < minDurTick ? ProjectDocReducers.ResizePart(doc, partId, minDurTick) : doc;
                }
            }
            return doc;
        }
    }

    public class AddNoteCommand : NoteCommand {
        readonly NoteDoc[] docNotes;
        public AddNoteCommand(Guid partId, NoteDoc note) : base(partId, note.Id) {
            docNotes = new[] { note };
        }
        public AddNoteCommand(Guid partId, IReadOnlyList<NoteDoc> notes) : base(partId, notes.Select(n => n.Id)) {
            docNotes = notes.ToArray();
        }
        public override string ToString() => "Add note";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            var existingIds = new HashSet<Guid>();
            for (int p = 0; p < doc.Parts.Length; p++) {
                if (doc.Parts[p] is VoicePartDoc vp) {
                    for (int i = 0; i < vp.Notes.Length; i++) {
                        existingIds.Add(vp.Notes[i].Id);
                    }
                }
            }
            var noteDocs = new NoteDoc[docNotes.Length];
            for (int i = 0; i < docNotes.Length; i++) {
                var n = docNotes[i];
                if (n.Id == Guid.Empty || !existingIds.Add(n.Id)) {
                    Guid next;
                    do {
                        next = Guid.NewGuid();
                    } while (!existingIds.Add(next));
                    n = n with { Id = next };
                    docNotes[i] = n;
                    TargetNoteIds[i] = next;
                }
                noteDocs[i] = n;
            }
            var nextDoc = ProjectDocReducers.AddNotes(doc, PartId, noteDocs);
            if (noteDocs.Length > 0) {
                nextDoc = EnsurePartDurationForLastNote(nextDoc, PartId, noteDocs[^1].Id);
            }
            return nextDoc;
        }
    }

    public class RemoveNoteCommand : NoteCommand {
        public RemoveNoteCommand(Guid partId, Guid noteId) : base(partId, noteId) { }
        public RemoveNoteCommand(Guid partId, IEnumerable<Guid> noteIds) : base(partId, noteIds) { }
        public override string ToString() => "Remove note";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.RemoveNotes(doc, PartId, NoteIds());
    }

    public class ChangeNoteParametersCommand : NoteCommand {
        readonly Dictionary<Guid, NoteDoc> targetNotes;
        public ChangeNoteParametersCommand(Guid partId, IReadOnlyDictionary<Guid, NoteDoc> notes)
            : base(partId, notes.Keys) {
            targetNotes = new Dictionary<Guid, NoteDoc>(notes);
        }
        public override string ToString() => $"Change {targetNotes.Count} notes parameters";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.SetNoteParameters(doc, PartId, targetNotes);
    }

    public class MoveNoteCommand : NoteCommand {
        readonly int DeltaPos, DeltaNoteNum;
        public MoveNoteCommand(Guid partId, Guid noteId, int deltaPos, int deltaNoteNum) : base(partId, noteId) {
            DeltaPos = deltaPos;
            DeltaNoteNum = deltaNoteNum;
        }
        public MoveNoteCommand(Guid partId, IEnumerable<Guid> noteIds, int deltaPos, int deltaNoteNum) : base(partId, noteIds) {
            DeltaPos = deltaPos;
            DeltaNoteNum = deltaNoteNum;
        }
        public override string ToString() => $"Move {TargetNoteIds.Length} notes";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            var next = ProjectDocReducers.MoveNotes(doc, PartId, NoteIds(), DeltaPos, DeltaNoteNum);
            if (TargetNoteIds.Length > 0) {
                next = EnsurePartDurationForLastNote(next, PartId, TargetNoteIds[^1]);
            }
            return next;
        }
    }

    public class ResizeNoteCommand : NoteCommand {
        readonly int DeltaDur;
        public ResizeNoteCommand(Guid partId, Guid noteId, int deltaDur) : base(partId, noteId) {
            DeltaDur = deltaDur;
        }
        public ResizeNoteCommand(Guid partId, IEnumerable<Guid> noteIds, int deltaDur) : base(partId, noteIds) {
            DeltaDur = deltaDur;
        }
        public override string ToString() => $"Change {TargetNoteIds.Length} notes duration";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            var next = ProjectDocReducers.ResizeNotes(doc, PartId, NoteIds(), DeltaDur);
            if (TargetNoteIds.Length > 0) {
                next = EnsurePartDurationForLastNote(next, PartId, TargetNoteIds[^1]);
            }
            return next;
        }
    }
}
