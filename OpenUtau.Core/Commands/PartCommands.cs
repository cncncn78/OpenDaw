using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Doc;

namespace OpenUtau.Core {
    public abstract class PartCommand : DocEditCommand {
        public Guid PartId { get; protected set; }
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        protected PartCommand(Guid partId) {
            PartId = partId;
        }
    }

    public class AddPartCommand : PartCommand {
        private PartDoc partDocInput;
        public AddPartCommand(PartDoc partDoc) : base(partDoc.Id) {
            partDocInput = partDoc;
        }
        public override string ToString() => "Add part";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            var pd = partDocInput;
            if (pd.Id == Guid.Empty || doc.Parts.Any(other => other.Id == pd.Id)) {
                pd = pd with { Id = Guid.NewGuid() };
            }
            if (pd is VoicePartDoc vp) {
                pd = DeduplicateNoteIds(doc, vp);
            }
            partDocInput = pd;
            PartId = pd.Id;
            return ProjectDocReducers.AddPart(doc, pd);
        }

        internal static VoicePartDoc DeduplicateNoteIds(ProjectDoc doc, VoicePartDoc vp) {
            if (vp.Notes.IsDefaultOrEmpty) {
                return vp;
            }
            var existingIds = new HashSet<Guid>();
            for (int p = 0; p < doc.Parts.Length; p++) {
                if (doc.Parts[p] is VoicePartDoc existingVp) {
                    for (int i = 0; i < existingVp.Notes.Length; i++) {
                        existingIds.Add(existingVp.Notes[i].Id);
                    }
                }
            }
            bool changed = false;
            var builder = System.Collections.Immutable.ImmutableArray.CreateBuilder<NoteDoc>(vp.Notes.Length);
            for (int i = 0; i < vp.Notes.Length; i++) {
                var n = vp.Notes[i];
                if (n.Id == Guid.Empty || !existingIds.Add(n.Id)) {
                    Guid next;
                    do {
                        next = Guid.NewGuid();
                    } while (!existingIds.Add(next));
                    builder.Add(n with { Id = next });
                    changed = true;
                } else {
                    builder.Add(n);
                }
            }
            return changed ? vp with { Notes = builder.MoveToImmutable() } : vp;
        }
    }

    public class RemovePartCommand : PartCommand {
        public RemovePartCommand(Guid partId) : base(partId) { }
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        public override string ToString() => "Remove parts";
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.RemovePart(doc, PartId);
    }

    public class MovePartCommand : PartCommand {
        public readonly int newPos;
        public readonly int newTrackNo;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        public MovePartCommand(Guid partId, int position, int trackNo) : base(partId) {
            newPos = position;
            newTrackNo = trackNo;
        }
        public override string ToString() => "Move parts";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            return ProjectDocReducers.MovePart(doc, PartId, newPos, newTrackNo);
        }
    }

    public class ResizeVoicePartCommand : PartCommand {
        readonly int deltaDur;
        readonly bool fromStart;
        public ResizeVoicePartCommand(Guid partId, int deltaDur, bool fromStart) : base(partId) {
            this.deltaDur = deltaDur;
            this.fromStart = fromStart;
        }
        public override string ToString() => "Change parts duration";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.ResizeVoicePart(doc, PartId, deltaDur, fromStart);
    }

    public class ResizeWavePartCommand : PartCommand {
        readonly int deltaDur;
        readonly bool fromStart;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        public ResizeWavePartCommand(Guid partId, int deltaDur, bool fromStart) : base(partId) {
            this.deltaDur = deltaDur;
            this.fromStart = fromStart;
        }
        public override string ToString() => "Change parts duration";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateWavePart(doc, PartId, wp =>
                fromStart
                    ? wp with { Position = wp.Position - deltaDur, Duration = Math.Max(0, wp.Duration + deltaDur), Skip = wp.Skip - deltaDur }
                    : wp with { Duration = Math.Max(0, wp.Duration + deltaDur), Trim = wp.Trim - deltaDur });
    }

    public class PartFadeInCommand : PartCommand {
        readonly int fadeTick;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        public PartFadeInCommand(Guid partId, int fadeTick) : base(partId) {
            this.fadeTick = fadeTick;
        }
        public override string ToString() => "Fade in part";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateWavePart(doc, PartId,
                wp => wp.FadeIn == fadeTick ? wp : wp with { FadeIn = fadeTick });
    }

    public class PartFadeOutCommand : PartCommand {
        readonly int fadeTick;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        public PartFadeOutCommand(Guid partId, int fadeTick) : base(partId) {
            this.fadeTick = fadeTick;
        }
        public override string ToString() => "Fade out part";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateWavePart(doc, PartId,
                wp => wp.FadeOut == fadeTick ? wp : wp with { FadeOut = fadeTick });
    }

    public class RenamePartCommand : PartCommand {
        readonly string newName;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = PartId,
        };
        public RenamePartCommand(Guid partId, string name) : base(partId) {
            newName = name;
        }
        public override string ToString() => "Rename part";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.RenamePart(doc, PartId, newName);
    }

    public class ReplacePartCommand : PartCommand {
        private PartDoc newPartDoc;
        public Guid NewPartId { get; private set; }
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            PartId = NewPartId,
        };
        public ReplacePartCommand(Guid partId, PartDoc newPart) : base(partId) {
            newPartDoc = newPart;
            NewPartId = newPart.Id;
        }
        public override string ToString() => "Replace part";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            var pd = newPartDoc;
            if (pd.Id == Guid.Empty || (pd.Id != PartId && doc.Parts.Any(other => other.Id == pd.Id))) {
                pd = pd with { Id = Guid.NewGuid() };
            }
            if (pd is VoicePartDoc newVoice) {
                pd = AddPartCommand.DeduplicateNoteIds(doc, newVoice);
            }
            newPartDoc = pd;
            NewPartId = pd.Id;
            return ProjectDocReducers.ReplacePart(doc, PartId, pd);
        }
    }
}
