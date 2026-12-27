using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using OpenUtau.Core.Doc;

namespace OpenUtau.Core.Editing {
    public class Transpose : BatchEdit {
        public string Name => name;

        private readonly int deltaNoteNum;
        private readonly string name;

        public Transpose(int deltaNoteNum, string name) {
            this.deltaNoteNum = deltaNoteNum;
            this.name = name;
        }

        public void Run(ProjectDoc doc, Guid partId, IReadOnlyList<Guid> selectedNoteIds, DocManager docManager) {
            if (!BatchEditHelpers.TryGetVoicePart(doc, partId, out var part) || part.Notes.Length == 0) {
                return;
            }
            var targetIds = BatchEditHelpers.ResolveTargetNoteIds(part, selectedNoteIds);
            docManager.ExecuteDocEdit(
                current => ProjectDocReducers.MoveNotes(current, partId, targetIds, 0, deltaNoteNum),
                nameKey: "command.batch.note",
                validateOptions: BatchEditHelpers.PartValidateOptions(partId));
        }
    }

    public class QuantizeNotes : BatchEdit {
        public virtual string Name => name;

        private readonly int quantize;
        private readonly string name;

        public QuantizeNotes(int quantize) {
            this.quantize = quantize;
            name = $"pianoroll.menu.notes.quantize";
        }

        public void Run(ProjectDoc doc, Guid partId, IReadOnlyList<Guid> selectedNoteIds, DocManager docManager) {
            if (!BatchEditHelpers.TryGetVoicePart(doc, partId, out var part) || part.Notes.Length == 0) {
                return;
            }
            var targetIds = BatchEditHelpers.ResolveTargetNoteIds(part, selectedNoteIds);
            docManager.ExecuteDocEdit(current => ProjectDocReducers.UpdateVoicePart(current, partId, vp => {
                var list = new List<NoteDoc>(vp.Notes.Length);
                bool changed = false;
                for (int i = 0; i < vp.Notes.Length; i++) {
                    var note = vp.Notes[i];
                    if (targetIds.Contains(note.Id)) {
                        int pos = note.Position;
                        int end = note.End;
                        int newPos = (int)Math.Round(1.0 * pos / quantize) * quantize;
                        int newEnd = (int)Math.Round(1.0 * end / quantize) * quantize;
                        if (newPos != pos || newEnd != end) {
                            note = note with { Position = newPos, Duration = newEnd - newPos };
                            changed = true;
                        }
                    }
                    list.Add(note);
                }
                if (!changed) {
                    return vp;
                }
                list.Sort(ProjectDocReducers.CompareNotes);
                return BatchEditHelpers.EnsureDuration(vp with { Notes = list.ToImmutableArray() }, current.Resolution);
            }), nameKey: "command.batch.note", validateOptions: BatchEditHelpers.PartValidateOptions(partId));
        }
    }

    public class RandomizeTiming : BatchEdit {
        public virtual string Name => name;
        private readonly string name = "pianoroll.menu.notes.randomizetiming";

        public void Run(ProjectDoc doc, Guid partId, IReadOnlyList<Guid> selectedNoteIds, DocManager docManager) {
            if (!BatchEditHelpers.TryGetVoicePart(doc, partId, out var part) || part.Notes.Length == 0) {
                return;
            }
            var targetIds = BatchEditHelpers.ResolveTargetNoteIds(part, selectedNoteIds);
            docManager.ExecuteDocEdit(current => ProjectDocReducers.UpdateVoicePart(current, partId, vp => {
                const int maxTick = 20;
                var random = new Random();
                var list = vp.Notes.ToList();
                bool changed = false;
                for (int i = 0; i < list.Count; i++) {
                    var note = list[i];
                    if (!targetIds.Contains(note.Id)) {
                        continue;
                    }
                    int delta;
                    bool hasAdjacentPrev = i > 0 && list[i - 1].End == note.Position;
                    if (random.Next(2) == 0) { // +
                        var max = Math.Min(maxTick, (int)Math.Round(note.Duration / 4f));
                        delta = random.Next(max / 4, max + 1);
                    } else { // -
                        var max = maxTick;
                        if (hasAdjacentPrev) {
                            max = Math.Min(maxTick, (int)Math.Round(list[i - 1].Duration / 4f));
                        }
                        delta = -random.Next(max / 4, max + 1);
                    }
                    if (delta == 0) {
                        continue;
                    }
                    if (hasAdjacentPrev) {
                        list[i - 1] = list[i - 1] with { Duration = list[i - 1].Duration + delta };
                    }
                    list[i] = note with { Position = note.Position + delta, Duration = note.Duration - delta };
                    changed = true;
                }
                if (!changed) {
                    return vp;
                }
                list.Sort(ProjectDocReducers.CompareNotes);
                return vp with { Notes = list.ToImmutableArray() };
            }), nameKey: "command.batch.note", validateOptions: BatchEditHelpers.PartValidateOptions(partId));
        }
    }

}
