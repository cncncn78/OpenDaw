using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Doc;

namespace OpenUtau.Core {
    public abstract class TrackCommand : DocEditCommand {
        public Guid TrackId { get; protected set; }
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
        };
    }

    public class AddTrackCommand : TrackCommand {
        private TrackDoc trackDocInput;
        private readonly int insertAtOverride = -1;

        public AddTrackCommand(TrackDoc trackDoc, int insertAt = -1) {
            trackDocInput = trackDoc;
            insertAtOverride = insertAt;
            TrackId = trackDoc.Id;
        }
        public override string ToString() => "Add track";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            var td = trackDocInput;
            if (td.Id == Guid.Empty || doc.Tracks.Any(t => t.Id == td.Id)) {
                td = td with { Id = Guid.NewGuid() };
            }
            trackDocInput = td;
            TrackId = td.Id;
            int targetIndex = insertAtOverride >= 0 ? insertAtOverride : td.TrackNo;
            int insertAt = targetIndex >= 0 && targetIndex < doc.Tracks.Length
                ? targetIndex
                : doc.Tracks.Length;
            return ProjectDocReducers.InsertTrack(doc, td with { TrackNo = insertAt }, insertAt);
        }
    }

    public class RemoveTrackCommand : TrackCommand {
        public List<Guid> RemovedPartIds { get; } = new List<Guid>();
        public RemoveTrackCommand(Guid trackId) {
            TrackId = trackId;
        }
        public override string ToString() => "Remove track";
        public override ProjectDoc Reduce(ProjectDoc doc) {
            if (RemovedPartIds.Count == 0 && doc.TryGetTrack(TrackId, out var td)) {
                for (int i = 0; i < doc.Parts.Length; i++) {
                    if (doc.Parts[i].TrackNo == td.TrackNo) {
                        RemovedPartIds.Add(doc.Parts[i].Id);
                    }
                }
            }
            return ProjectDocReducers.RemoveTrack(doc, TrackId);
        }
    }

    public class MoveTrackCommand : TrackCommand {
        public readonly int index;
        public MoveTrackCommand(Guid trackId, int trackNo, bool up) {
            TrackId = trackId;
            index = trackNo + (up ? -1 : 0);
        }
        public override string ToString() => "Move track";
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.SwapTracks(doc, index, index + 1);
    }

    public class SetTrackNoCommand : TrackCommand {
        public readonly int oldIndex;
        public readonly int newIndex;
        public SetTrackNoCommand(Guid trackId, int oldIndex, int newIndex) {
            TrackId = trackId;
            this.oldIndex = oldIndex;
            this.newIndex = newIndex;
        }
        public override string ToString() => "Set track number";
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.MoveTrack(doc, oldIndex, newIndex);
    }

    public class RenameTrackCommand : TrackCommand {
        readonly string newName;
        public RenameTrackCommand(Guid trackId, string name) {
            TrackId = trackId;
            newName = name;
        }
        public override string ToString() => "Rename track";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId, t => t.TrackName == newName ? t : t with { TrackName = newName });
    }

    public class ChangeTrackColorCommand : TrackCommand {
        readonly string newName;
        public ChangeTrackColorCommand(Guid trackId, string colorName) {
            TrackId = trackId;
            newName = colorName;
        }
        public override string ToString() => "Change track color";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId, t => t.TrackColor == newName ? t : t with { TrackColor = newName });
    }

    /// <summary>A mixer edit. It is undone like any other edit and skips validation.</summary>
    public abstract class TrackMixCommand : TrackCommand {
        public override bool SkipsValidation => true;
    }

    public class SetTrackVolumeCommand : TrackMixCommand {
        public double Volume { get; }
        public SetTrackVolumeCommand(Guid trackId, double volume) {
            TrackId = trackId;
            Volume = volume;
        }
        public override string ToString() => "Change track volume";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId, t => t.Volume == Volume ? t : t with { Volume = Volume });
        // A drag's steps collapse into its last, so undo republishes one command.
        public override bool CanMerge(IList<UCommand> commands) =>
            commands.All(c => c is SetTrackVolumeCommand v && v.TrackId == TrackId);
        public override UCommand Merge(IList<UCommand> commands) => commands.Last();
    }

    public class SetTrackPanCommand : TrackMixCommand {
        public double Pan { get; }
        public SetTrackPanCommand(Guid trackId, double pan) {
            TrackId = trackId;
            Pan = pan;
        }
        public override string ToString() => "Change track pan";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId, t => t.Pan == Pan ? t : t with { Pan = Pan });
        public override bool CanMerge(IList<UCommand> commands) =>
            commands.All(c => c is SetTrackPanCommand p && p.TrackId == TrackId);
        public override UCommand Merge(IList<UCommand> commands) => commands.Last();
    }

    /// <summary>Mutes, unmutes, solos or unsolos any number of tracks at once.</summary>
    public class SetTracksMuteSoloCommand : TrackMixCommand {
        readonly IReadOnlyDictionary<Guid, bool>? mutes;
        readonly IReadOnlyDictionary<Guid, bool>? solos;
        public SetTracksMuteSoloCommand(IReadOnlyDictionary<Guid, bool>? mutes, IReadOnlyDictionary<Guid, bool>? solos) {
            this.mutes = mutes;
            this.solos = solos;
            TrackId = mutes?.Keys.FirstOrDefault() ?? solos?.Keys.FirstOrDefault() ?? Guid.Empty;
        }
        public override string ToString() => solos != null ? "Solo tracks" : "Mute tracks";
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.SetTracksMuteSolo(doc, mutes, solos);
    }

    public class SetTrackInstrumentCommand : TrackMixCommand {
        readonly string instrumentId;
        public SetTrackInstrumentCommand(Guid trackId, string instrumentId) {
            TrackId = trackId;
            this.instrumentId = instrumentId ?? string.Empty;
        }
        public override string ToString() => "Set track instrument";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId,
                t => t.InstrumentId == instrumentId ? t : t with { InstrumentId = instrumentId });
    }

    public class SetTrackInstrumentPresetCommand : TrackMixCommand {
        readonly string preset;
        public SetTrackInstrumentPresetCommand(Guid trackId, string preset) {
            TrackId = trackId;
            this.preset = preset ?? string.Empty;
        }
        public override string ToString() => "Set instrument preset";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId,
                t => t.InstrumentPreset == preset ? t : t with { InstrumentPreset = preset });
    }

    public class SetTrackInstrumentFlagsCommand : TrackMixCommand {
        readonly string flags;
        public SetTrackInstrumentFlagsCommand(Guid trackId, string flags) {
            TrackId = trackId;
            this.flags = flags ?? string.Empty;
        }
        public override string ToString() => "Set instrument flags";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId,
                t => t.InstrumentFlags == flags ? t : t with { InstrumentFlags = flags });
    }

    public class SetTrackMixFxCommand : TrackMixCommand {
        public MixFxDoc? MixFx { get; }
        public SetTrackMixFxCommand(Guid trackId, MixFxDoc? mixFx) {
            TrackId = trackId;
            MixFx = mixFx;
        }
        public override string ToString() => "Change track effects";
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.UpdateTrack(doc, TrackId, t => Equals(t.MixFx, MixFx) ? t : t with { MixFx = MixFx });
    }
}
