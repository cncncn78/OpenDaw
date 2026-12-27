using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Ustx;
using SharpCompress;

namespace OpenUtau.Core {
    public abstract class PartCommand : UCommand {
        public readonly UProject project;
        public readonly UPart part;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
        };
        public PartCommand(UProject project, UPart part) {
            this.project = project;
            this.part = part;
        }
    }

    public class AddPartCommand : PartCommand {
        public AddPartCommand(UProject project, UPart part) : base(project, part) { }
        public override string ToString() => "Add part";
        public override void Execute() => project.parts.Add(part);
        public override void Unexecute() => project.parts.Remove(part);
    }

    public class RemovePartCommand : PartCommand {
        public RemovePartCommand(UProject project, UPart part) : base(project, part) { }
        public override string ToString() => "Remove parts";
        public override void Execute() => project.parts.Remove(part);
        public override void Unexecute() => project.parts.Add(part);
    }

    public class MovePartCommand : PartCommand {
        public readonly int newPos;
        public readonly int oldPos;
        public readonly int newTrackNo;
        public readonly int oldTrackNo;
        public MovePartCommand(UProject project, UPart part, int position, int trackNo) : base(project, part) {
            newPos = position;
            newTrackNo = trackNo;
            oldPos = part.position;
            oldTrackNo = part.trackNo;
        }
        public override string ToString() => "Move parts";
        public override void Execute() {
            part.position = newPos;
            part.trackNo = newTrackNo;
        }
        public override void Unexecute() {
            part.position = oldPos;
            part.trackNo = oldTrackNo;
        }
    }

    /// <summary>
    /// Copies every note of the source voice part into the target voice part as
    /// deep clones (relative positions, durations, lyrics, tuning, pitch points,
    /// vibrato, note expressions, phoneme overrides/indexes). The source part and
    /// its notes are left untouched; existing target notes stay and the target
    /// part grows only if a copied note would otherwise fall outside it.
    /// One undo entry removes the copies and restores the target duration.
    /// Part-level curves/masked curves are not copied (only notes).
    /// </summary>
    public class CopyNotesToPartCommand : UCommand {
        readonly UProject project;
        readonly UVoicePart source;
        readonly UVoicePart target;
        readonly List<UNote> copies;
        readonly int oldTargetDuration;
        public IReadOnlyList<UNote> Copies => copies;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
            Part = target,
        };
        public override Pipeline.ImpactSet Impact => Pipeline.ImpactSet.PartOf(target);
        public CopyNotesToPartCommand(UProject project, UVoicePart source, UVoicePart target) {
            this.project = project;
            this.source = source;
            this.target = target;
            this.oldTargetDuration = target.Duration;
            this.copies = ReferenceEquals(source, target)
                ? new List<UNote>()
                : source.notes
                    .Where(note => note != null)
                    .OrderBy(note => note.position)
                    .ThenBy(note => note.tone)
                    .ThenBy(note => note.duration)
                    .Select(note => note.Clone())
                    .ToList();
        }
        public override string ToString() => "Copy notes to part";
        public override void Execute() {
            if (copies.Count == 0 || ReferenceEquals(source, target)) {
                return;
            }
            lock (target) {
                foreach (var note in copies) {
                    target.notes.Add(note);
                }
                int maxEnd = copies.Max(note => note.End);
                int minDur = target.GetMinDurTickForNoteEdit(project, maxEnd);
                if (target.Duration < minDur) {
                    target.Duration = minDur;
                }
            }
        }
        public override void Unexecute() {
            if (copies.Count == 0 || ReferenceEquals(source, target)) {
                return;
            }
            lock (target) {
                foreach (var note in copies) {
                    target.notes.Remove(note);
                }
                target.Duration = oldTargetDuration;
            }
        }
    }

    public class ResizeVoicePartCommand : PartCommand {
        public readonly new UVoicePart part;
        readonly int deltaDur;
        readonly bool fromStart;
        public ResizeVoicePartCommand(UProject project, UVoicePart part, int deltaDur, bool fromStart) : base(project, part) {
            this.part = part;
            this.deltaDur = deltaDur;
            this.fromStart = fromStart;
        }
        public override string ToString() => "Change parts duration";
        public override void Execute() {
            if (fromStart) {
                part.position -= deltaDur;
                part.Duration += deltaDur;
                foreach (var note in part.notes) {
                    note.position += deltaDur;
                }
                foreach (var curve in part.curves) {
                    for (var i = 0; i < curve.xs.Count; i++) {
                        curve.xs[i] += deltaDur;
                    }
                }
            } else {
                part.Duration += deltaDur;
            }
        }
        public override void Unexecute() {
            if (fromStart) {
                part.position += deltaDur;
                part.Duration -= deltaDur;
                foreach (var note in part.notes) {
                    note.position -= deltaDur;
                }
                foreach (var curve in part.curves) {
                    for (var i = 0; i < curve.xs.Count; i++) {
                        curve.xs[i] -= deltaDur;
                    }
                }
            } else {
                part.Duration -= deltaDur;
            }
        }
    }

    public class ResizeWavePartCommand : PartCommand {
        public readonly new UWavePart part;
        readonly int deltaDur;
        readonly bool fromStart;
        public ResizeWavePartCommand(UProject project, UWavePart part, int deltaDur, bool fromStart) : base(project, part) {
            this.part = part;
            this.deltaDur = deltaDur;
            this.fromStart = fromStart;
        }
        public override string ToString() => "Change parts duration";
        public override void Execute() {
            if (fromStart) {
                part.position -= deltaDur;
                part.skip -= deltaDur;
            } else {
                part.trim -= deltaDur;
            }
        }
        public override void Unexecute() {
            if (fromStart) {
                part.position += deltaDur;
                part.skip += deltaDur;
            } else {
                part.trim += deltaDur;
            }
        }
    }

    public class PartFadeInCommand : PartCommand {
        public readonly new UWavePart part;
        readonly int fadeTick;
        readonly int oldFade;
        public PartFadeInCommand(UProject project, UWavePart part, int fadeTick) : base(project, part) {
            this.part = part;
            this.fadeTick = fadeTick;
            this.oldFade = part.fadein;
        }
        public override string ToString() => "Fade in part";
        public override void Execute() {
            part.fadein = fadeTick;
        }
        public override void Unexecute() {
            part.fadein = oldFade;
        }
    }

    public class PartFadeOutCommand : PartCommand {
        public readonly new UWavePart part;
        readonly int fadeTick;
        readonly int oldFade;
        public PartFadeOutCommand(UProject project, UWavePart part, int fadeTick) : base(project, part) {
            this.part = part;
            this.fadeTick = fadeTick;
            this.oldFade = part.fadeout;
        }
        public override string ToString() => "Fade out part";
        public override void Execute() {
            part.fadeout = fadeTick;
        }
        public override void Unexecute() {
            part.fadeout = oldFade;
        }
    }

    public class RenamePartCommand : PartCommand {
        readonly string newName, oldName;
        public RenamePartCommand(UProject project, UPart part, string name) : base(project, part) {
            newName = name;
            oldName = part.name;
        }
        public override string ToString() => "Rename part";
        public override void Execute() => part.name = newName;
        public override void Unexecute() => part.name = oldName;
    }

    public class ReplacePartCommand : PartCommand {
        public readonly int index;
        public readonly UPart newPart;
        public ReplacePartCommand(UProject project, UPart part, UPart newPart) : base(project, part) {
            index = project.parts.IndexOf(part);
            this.newPart = newPart;
        }
        public override string ToString() => "Replace part";
        public override void Execute() => project.parts[index] = newPart;
        public override void Unexecute() => project.parts[index] = part;
    }
}
