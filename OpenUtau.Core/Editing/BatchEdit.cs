using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenUtau.Core.Doc;

namespace OpenUtau.Core.Editing {
    public interface BatchEdit {
        string Name { get; }
        bool IsAsync => false;
        void Run(ProjectDoc doc, Guid partId, IReadOnlyList<Guid> selectedNoteIds, DocManager docManager);

        void RunAsync(
            ProjectDoc doc, Guid partId, IReadOnlyList<Guid> selectedNoteIds, DocManager docManager,
            Action<int, int> setProgressCallback, CancellationToken cancellationToken) {
            Run(doc, partId, selectedNoteIds, docManager);
        }
    }

    internal static class BatchEditHelpers {
        public static bool TryGetVoicePart(ProjectDoc doc, Guid partId, out VoicePartDoc part) {
            if (doc.TryGetPart(partId, out var found) && found is VoicePartDoc vp) {
                part = vp;
                return true;
            }
            part = null!;
            return false;
        }

        public static HashSet<Guid> ResolveTargetNoteIds(VoicePartDoc part, IReadOnlyList<Guid> selectedNoteIds) {
            if (selectedNoteIds != null && selectedNoteIds.Count > 0) {
                return new HashSet<Guid>(selectedNoteIds);
            }
            var all = new HashSet<Guid>(part.Notes.Length);
            for (int i = 0; i < part.Notes.Length; i++) {
                all.Add(part.Notes[i].Id);
            }
            return all;
        }

        public static List<NoteDoc> ResolveTargetNotes(VoicePartDoc part, IReadOnlyList<Guid> selectedNoteIds) {
            if (selectedNoteIds == null || selectedNoteIds.Count == 0) {
                return part.Notes.ToList();
            }
            var selected = new HashSet<Guid>(selectedNoteIds);
            var list = new List<NoteDoc>(selected.Count);
            for (int i = 0; i < part.Notes.Length; i++) {
                if (selected.Contains(part.Notes[i].Id)) {
                    list.Add(part.Notes[i]);
                }
            }
            return list;
        }

        public static ValidateOptions PartValidateOptions(Guid partId) {
            return new ValidateOptions {
                SkipTiming = true,
                PartId = partId,
            };
        }

        public static VoicePartDoc EnsureDuration(VoicePartDoc vp, int resolution) {
            int maxEnd = 0;
            for (int i = 0; i < vp.Notes.Length; i++) {
                if (vp.Notes[i].End > maxEnd) {
                    maxEnd = vp.Notes[i].End;
                }
            }
            int minDur = Math.Max(resolution, maxEnd);
            return vp.Duration < minDur ? vp with { Duration = minDur } : vp;
        }

    }
}
