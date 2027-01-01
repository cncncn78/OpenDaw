using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Api;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core {
    public abstract class TrackCommand : UCommand {
        public UProject project;
        public UTrack track;
        public override ValidateOptions ValidateOptions => new ValidateOptions {
            SkipTiming = true,
        };
        public void UpdateTrackNo() {
            Dictionary<int, int> trackNoRemapTable = new Dictionary<int, int>();
            for (int i = 0; i < project.tracks.Count; i++) {
                if (project.tracks[i].TrackNo != i) {
                    trackNoRemapTable.Add(project.tracks[i].TrackNo, i);
                    project.tracks[i].TrackNo = i;
                }
            }

            foreach (var part in project.parts) {
                if (trackNoRemapTable.Keys.Contains(part.trackNo))
                    part.trackNo = trackNoRemapTable[part.trackNo];
            }
        }
    }

    public class AddTrackCommand : TrackCommand {
        public AddTrackCommand(UProject project, UTrack track) { this.project = project; this.track = track; }
        public override string ToString() { return "Add track"; }
        public override void Execute() {
            if (track.TrackNo < project.tracks.Count) project.tracks.Insert(track.TrackNo, track);
            else project.tracks.Add(track);
            UpdateTrackNo();
        }
        public override void Unexecute() { project.tracks.Remove(track); UpdateTrackNo(); }
    }

    public class RemoveTrackCommand : TrackCommand {
        public List<UPart> removedParts = new List<UPart>();
        public RemoveTrackCommand(UProject project, UTrack track) {
            this.project = project;
            this.track = track;
            foreach (var part in project.parts) {
                if (part.trackNo == track.TrackNo)
                    removedParts.Add(part);
            }
        }
        public override string ToString() { return "Remove track"; }
        public override void Execute() {
            project.tracks.Remove(track);
            foreach (var part in removedParts) {
                project.parts.Remove(part);
                part.trackNo = -1;
            }
            UpdateTrackNo();
        }
        public override void Unexecute() {
            if (track.TrackNo < project.tracks.Count)
                project.tracks.Insert(track.TrackNo, track);
            else
                project.tracks.Add(track);
            foreach (var part in removedParts)
                project.parts.Add(part);
            track.TrackNo = -1;
            UpdateTrackNo();
        }
    }

    public class MoveTrackCommand : TrackCommand {
        public readonly int index;
        public MoveTrackCommand(UProject project, UTrack track, bool up) {
            this.project = project;
            this.track = track;
            index = track.TrackNo + (up ? -1 : 0);
        }
        public override string ToString() => "Move track";
        public override void Execute() {
            project.tracks.Reverse(index, 2);
            UpdateTrackNo();
        }
        public override void Unexecute() {
            project.tracks.Reverse(index, 2);
            UpdateTrackNo();
        }
    }

    public class SetTrackNoCommand : TrackCommand {
        public readonly int oldIndex;
        public readonly int newIndex;
        public SetTrackNoCommand(UProject project, UTrack track, int idx) {
            this.project = project;
            this.track = track;
            newIndex = idx;
            oldIndex = track.TrackNo;
        }
        public override string ToString() => "Set track number";
        public override void Execute() {
            UTrack item = project.tracks[oldIndex];
            project.tracks.RemoveAt(oldIndex);
            project.tracks.Insert(newIndex, item);
            UpdateTrackNo();
        }
        public override void Unexecute() {
            UTrack item = project.tracks[newIndex];
            project.tracks.RemoveAt(newIndex);
            project.tracks.Insert(oldIndex, item);
            UpdateTrackNo();
        }
    }

    public class RenameTrackCommand : TrackCommand {
        readonly string newName, oldName;
        public RenameTrackCommand(UProject project, UTrack track, string name) {
            this.project = project;
            this.track = track;
            newName = name;
            oldName = track.TrackName;
        }
        public override string ToString() => "Rename track";
        public override void Execute() => track.TrackName = newName;
        public override void Unexecute() => track.TrackName = oldName;
    }

    public class ChangeTrackColorCommand : TrackCommand {
        readonly string newName, oldName;
        public ChangeTrackColorCommand(UProject project, UTrack track, string colorName) {
            this.project = project;
            this.track = track;
            newName = colorName;
            oldName = track.TrackColor;
        }
        public override string ToString() => "Change track color";
        public override void Execute() => track.TrackColor = newName;
        public override void Unexecute() => track.TrackColor = oldName;
    }

    public class TrackChangeSingerCommand : TrackCommand {
        readonly USinger newSinger, oldSinger;
        public TrackChangeSingerCommand(UProject project, UTrack track, USinger newSinger) {
            this.project = project;
            this.track = track;
            this.newSinger = newSinger;
            this.oldSinger = track.Singer;
        }
        public override string ToString() { return "Change singer"; }
        public override void Execute() { track.Singer = newSinger; }
        public override void Unexecute() { track.Singer = oldSinger; }
    }

    public class TrackChangePhonemizerCommand : TrackCommand {
        readonly Phonemizer newPhonemizer, oldPhonemizer;
        public TrackChangePhonemizerCommand(UProject project, UTrack track, Phonemizer newPhonemizer) {
            this.project = project;
            this.track = track;
            this.newPhonemizer = newPhonemizer;
            this.oldPhonemizer = track.Phonemizer;
        }
        public override string ToString() { return "Change phonemizer"; }
        public override void Execute() {
            track.Phonemizer = newPhonemizer;
        }
        public override void Unexecute() {
            track.Phonemizer = oldPhonemizer;
        }
    }

    /// <summary>Selects the instrument played by an instrument track.</summary>
    public class TrackChangeInstrumentCommand : TrackCommand {
        readonly string newInstrumentId;
        readonly string oldInstrumentId;
        readonly Dictionary<string, double> oldParams;
        readonly Dictionary<string, double> newParams;
        readonly Dictionary<string, List<UAutomationPoint>> oldAutomation;
        readonly Dictionary<string, List<UAutomationPoint>> newAutomation;
        readonly string oldPreset;
        readonly string newPreset;
        readonly string oldState;
        readonly string newState;
        /// <summary>
        /// Switches the instrument source. Native parameter values, automation
        /// envelopes, the SoundFont preset and the stored plug-in state belong to the
        /// previous instrument, so they are cleared (or replaced with
        /// newParams/newAutomation/newPreset/newState when supplied) and restored on undo.
        /// </summary>
        public TrackChangeInstrumentCommand(UProject project, UTrack track, string newInstrumentId,
                IReadOnlyDictionary<string, double>? newParams = null,
                IReadOnlyDictionary<string, List<UAutomationPoint>>? newAutomation = null,
                string? newPreset = null,
                string? newState = null) {
            this.project = project;
            this.track = track;
            this.newInstrumentId = newInstrumentId ?? string.Empty;
            this.oldInstrumentId = track.InstrumentId ?? string.Empty;
            this.oldPreset = track.InstrumentPreset ?? string.Empty;
            this.newPreset = newPreset ?? string.Empty;
            this.oldState = track.InstrumentState ?? string.Empty;
            this.newState = newState ?? string.Empty;
            this.oldParams = track.InstrumentParams == null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(track.InstrumentParams);
            this.newParams = newParams == null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(newParams);
            this.oldAutomation = InstrumentAutomation.Clone(track.InstrumentAutomation);
            this.newAutomation = InstrumentAutomation.Clone(newAutomation);
        }
        public override string ToString() => "Change instrument";
        public override void Execute() {
            track.InstrumentId = newInstrumentId;
            track.InstrumentParams = new Dictionary<string, double>(newParams);
            track.InstrumentAutomation = InstrumentAutomation.Clone(newAutomation);
            track.InstrumentPreset = newPreset;
            track.InstrumentState = newState;
        }
        public override void Unexecute() {
            track.InstrumentId = oldInstrumentId;
            track.InstrumentParams = new Dictionary<string, double>(oldParams);
            track.InstrumentAutomation = InstrumentAutomation.Clone(oldAutomation);
            track.InstrumentPreset = oldPreset;
            track.InstrumentState = oldState;
        }
    }

    /// <summary>Stores/clears a VST3/VST2 plug-in state or preset image on a track (undoable).</summary>
    public class TrackChangeInstrumentStateCommand : TrackCommand {
        readonly string newState;
        readonly string oldState;
        public TrackChangeInstrumentStateCommand(UProject project, UTrack track, string newState) {
            this.project = project;
            this.track = track;
            this.newState = newState ?? string.Empty;
            this.oldState = track.InstrumentState ?? string.Empty;
        }
        public override string ToString() => "Change plug-in state";
        public override void Execute() => track.InstrumentState = newState;
        public override void Unexecute() => track.InstrumentState = oldState;
    }

    /// <summary>Changes the selected SoundFont preset ("bank:patch") of a track.</summary>
    public class TrackChangeInstrumentPresetCommand : TrackCommand {
        readonly string newPreset;
        readonly string oldPreset;
        public TrackChangeInstrumentPresetCommand(UProject project, UTrack track, string newPreset) {
            this.project = project;
            this.track = track;
            this.newPreset = newPreset ?? string.Empty;
            this.oldPreset = track.InstrumentPreset ?? string.Empty;
        }
        public override string ToString() => "Change SoundFont preset";
        public override void Execute() => track.InstrumentPreset = newPreset;
        public override void Unexecute() => track.InstrumentPreset = oldPreset;
    }

    /// <summary>Changes the target track and serial effect chain of an effect track (undoable).</summary>
    public class TrackChangeEffectSettingsCommand : TrackCommand {
        readonly int oldTarget;
        readonly int newTarget;
        readonly List<UTrackEffect> oldChain;
        readonly List<UTrackEffect> newChain;
        public TrackChangeEffectSettingsCommand(UProject project, UTrack track, int targetTrackNo, IEnumerable<UTrackEffect> chain) {
            this.project = project;
            this.track = track;
            this.oldTarget = track.EffectTargetTrackNo;
            this.newTarget = targetTrackNo;
            this.oldChain = CloneChain(track.EffectChain);
            this.newChain = CloneChain(chain);
        }
        public static List<UTrackEffect> CloneChain(IEnumerable<UTrackEffect>? chain) {
            var result = new List<UTrackEffect>();
            if (chain != null) {
                foreach (var e in chain) {
                    if (e == null || string.IsNullOrWhiteSpace(e.EffectId)) continue;
                    result.Add(new UTrackEffect { EffectId = e.EffectId, Name = e.Name, Enabled = e.Enabled });
                }
            }
            return result;
        }
        public override string ToString() => "Change effect track";
        public override void Execute() {
            track.EffectTargetTrackNo = newTarget;
            track.EffectChain = CloneChain(newChain);
        }
        public override void Unexecute() {
            track.EffectTargetTrackNo = oldTarget;
            track.EffectChain = CloneChain(oldChain);
        }
    }

    /// <summary>Changes the stored native parameter values of an instrument track.</summary>
    public class TrackChangeInstrumentParamsCommand : TrackCommand {
        readonly Dictionary<string, double> newParams;
        readonly Dictionary<string, double> oldParams;
        public TrackChangeInstrumentParamsCommand(UProject project, UTrack track, IReadOnlyDictionary<string, double> newParams) {
            this.project = project;
            this.track = track;
            this.newParams = new Dictionary<string, double>(newParams);
            this.oldParams = track.InstrumentParams == null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(track.InstrumentParams);
        }
        public override string ToString() => "Change instrument parameters";
        public override void Execute() => track.InstrumentParams = new Dictionary<string, double>(newParams);
        public override void Unexecute() => track.InstrumentParams = new Dictionary<string, double>(oldParams);
    }

    /// <summary>Replaces the native parameter automation envelopes of an instrument track.</summary>
    public class TrackChangeInstrumentAutomationCommand : TrackCommand {
        readonly Dictionary<string, List<UAutomationPoint>> newAutomation;
        readonly Dictionary<string, List<UAutomationPoint>> oldAutomation;
        public TrackChangeInstrumentAutomationCommand(UProject project, UTrack track,
                IReadOnlyDictionary<string, List<UAutomationPoint>> newAutomation) {
            this.project = project;
            this.track = track;
            this.newAutomation = InstrumentAutomation.Clone(newAutomation);
            this.oldAutomation = InstrumentAutomation.Clone(track.InstrumentAutomation);
        }
        public override string ToString() => "Change instrument automation";
        public override void Execute() => track.InstrumentAutomation = InstrumentAutomation.Clone(newAutomation);
        public override void Unexecute() => track.InstrumentAutomation = InstrumentAutomation.Clone(oldAutomation);
    }

    /// <summary>Changes the UTAU-style flag string of an instrument track.</summary>
    public class TrackChangeInstrumentFlagsCommand : TrackCommand {
        readonly string newFlags;
        readonly string oldFlags;
        public TrackChangeInstrumentFlagsCommand(UProject project, UTrack track, string newFlags) {
            this.project = project;
            this.track = track;
            this.newFlags = (newFlags ?? string.Empty).Trim();
            this.oldFlags = track.InstrumentFlags ?? string.Empty;
        }
        public override string ToString() => "Change instrument flags";
        public override void Execute() => track.InstrumentFlags = newFlags;
        public override void Unexecute() => track.InstrumentFlags = oldFlags;
    }

    /// <summary>
    /// Switches a track between the Vocal and Instrument kinds. The existing
    /// UVoicePart notes stay in place; vocal settings (singer, phonemizer,
    /// renderer, expression graph) and instrument settings (instrument id,
    /// flags) are all kept on the track, so switching back restores the other
    /// side's setup. When the track becomes an Instrument without a selected
    /// instrument, the default built-in instrument is assigned (and the old
    /// empty id is restored on undo). Audio tracks are not converted here.
    /// </summary>
    public class TrackChangeTypeCommand : TrackCommand {
        readonly UTrackType newType, oldType;
        readonly string newInstrumentId, oldInstrumentId;
        public TrackChangeTypeCommand(UProject project, UTrack track, UTrackType type) {
            this.project = project;
            this.track = track;
            oldType = track.TrackType;
            oldInstrumentId = track.InstrumentId ?? string.Empty;
            newType = type;
            newInstrumentId = type == UTrackType.Instrument && string.IsNullOrWhiteSpace(oldInstrumentId)
                ? InstrumentManager.DefaultInstrumentId
                : oldInstrumentId;
        }
        public override string ToString() => "Change track type";
        public override void Execute() {
            track.TrackType = newType;
            if (newType == UTrackType.Instrument) {
                track.InstrumentId = newInstrumentId;
            }
        }
        public override void Unexecute() {
            track.TrackType = oldType;
            track.InstrumentId = oldInstrumentId;
        }
    }

    public class TrackChangeRenderSettingCommand : TrackCommand {
        readonly URenderSettings newSettings;
        readonly URenderSettings oldSettings;
        public TrackChangeRenderSettingCommand(UProject project, UTrack track, URenderSettings newSettings) {
            this.project = project;
            this.track = track;
            this.newSettings = newSettings.Clone();
            this.oldSettings = track.RendererSettings.Clone();
        }
        public override string ToString() { return "Change render setting"; }
        public override void Execute() {
            track.RendererSettings = newSettings.Clone();
            track.RendererSettings.Validate(track);
        }
        public override void Unexecute() {
            track.RendererSettings = oldSettings.Clone();
            track.RendererSettings.Validate(track);
        }
    }
}
