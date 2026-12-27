using System;
using System.Collections.Immutable;
using System.Linq;
using OpenUtau.Core.Doc;

namespace OpenUtau.Core {
    public abstract class ProjectCommand : DocEditCommand {
    }

    public class BpmCommand : ProjectCommand {
        public readonly double newBpm;
        public readonly double oldBpm;
        public BpmCommand(ProjectDoc? project, double bpm) {
            newBpm = Math.Clamp(bpm, 10, 1000);
            oldBpm = project?.TimeAxis.Tempos is { Length: > 0 } tempos ? tempos[0].Bpm : 0;
        }
        public BpmCommand(double bpm) : this((ProjectDoc?)null, bpm) { }
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.SetTempo(doc, 0, newBpm);
        public override string ToString() => $"Change BPM from {newBpm} to {oldBpm}";
    }

    /// <summary>Replaces the project's tempo map as one undoable edit (MIDI import).</summary>
    public class SetTempoMapCommand : ProjectCommand {
        readonly ImmutableArray<TempoPoint> newTempos;
        public SetTempoMapCommand(ImmutableArray<TempoPoint> tempos) {
            newTempos = tempos;
        }
        public override ProjectDoc Reduce(ProjectDoc doc) => doc with {
            TimeAxis = TimeAxisDoc.Create(doc.Resolution, doc.TimeAxis.TimeSignatures, newTempos),
        };
        public override string ToString() => "Set tempo map";
    }

    public class AddTempoChangeCommand : ProjectCommand {
        protected int tick;
        protected double bpm;
        protected AddTempoChangeCommand() { }
        public AddTempoChangeCommand(ProjectDoc? project, int tick, double bpm) {
            this.tick = tick;
            this.bpm = bpm;
        }
        public AddTempoChangeCommand(int tick, double bpm) : this((ProjectDoc?)null, tick, bpm) { }
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.SetTempo(doc, tick, bpm);
        public override string ToString() => $"Add tempo change {bpm} at {tick}";
    }

    public class DelTempoChangeCommand : AddTempoChangeCommand {
        public DelTempoChangeCommand(ProjectDoc? project, int tick) {
            this.tick = tick;
            bpm = project?.TimeAxis.Tempos.FirstOrDefault(tempo => tempo.Position == tick).Bpm ?? 0;
        }
        public DelTempoChangeCommand(int tick) : this((ProjectDoc?)null, tick) { }
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.RemoveTempo(doc, tick);
        public override string ToString() => $"Del tempo change {bpm} at {tick}";
    }

    public class AddTimeSigCommand : ProjectCommand {
        protected int bar;
        protected int beatPerBar;
        protected int beatUnit;
        protected AddTimeSigCommand() { }
        public AddTimeSigCommand(ProjectDoc? project, int bar, int beatPerBar, int beatUnit) {
            this.bar = bar;
            this.beatPerBar = beatPerBar;
            this.beatUnit = beatUnit;
        }
        public AddTimeSigCommand(int bar, int beatPerBar, int beatUnit) : this((ProjectDoc?)null, bar, beatPerBar, beatUnit) { }
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.SetTimeSignature(doc, bar, beatPerBar, beatUnit);
        public override string ToString() => $"Add time sig change {beatPerBar}/{beatUnit} at bar {bar}";
    }

    public class DelTimeSigCommand : AddTimeSigCommand {
        public DelTimeSigCommand(ProjectDoc? project, int bar) {
            this.bar = bar;
            var timeSig = project?.TimeAxis.TimeSignatures.FirstOrDefault(timSig => timSig.BarPosition == bar);
            beatPerBar = timeSig?.BeatPerBar ?? 0;
            beatUnit = timeSig?.BeatUnit ?? 0;
        }
        public DelTimeSigCommand(int bar) : this((ProjectDoc?)null, bar) { }
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.RemoveTimeSignature(doc, bar);
        public override string ToString() => $"Del time sig change {beatPerBar}/{beatUnit} at bar {bar}";
    }

    public class TimeSignatureCommand : ProjectCommand {
        public readonly int oldBeatPerBar;
        public readonly int oldBeatUnit;
        public readonly int newBeatPerBar;
        public readonly int newBeatUnit;
        public TimeSignatureCommand(ProjectDoc? project, int beatPerBar, int beatUnit) {
            oldBeatPerBar = project?.TimeAxis.TimeSignatures is { Length: > 0 } timeSignatures ? timeSignatures[0].BeatPerBar : 0;
            oldBeatUnit = project?.TimeAxis.TimeSignatures is { Length: > 0 } beatUnits ? beatUnits[0].BeatUnit : 0;
            newBeatPerBar = beatPerBar;
            newBeatUnit = beatUnit;
        }
        public override ProjectDoc Reduce(ProjectDoc doc) =>
            ProjectDocReducers.SetTimeSignature(doc, 0, newBeatPerBar, newBeatUnit);
        public override string ToString() => $"Change time signature for {oldBeatPerBar}/{oldBeatUnit} to {newBeatPerBar}/{newBeatUnit}";
    }

    public class KeyCommand : ProjectCommand {
        public readonly int oldKey;
        public readonly int newKey;
        public KeyCommand(ProjectDoc? project, int key) {
            oldKey = project?.Key ?? 0;
            newKey = key;
        }
        public override ProjectDoc Reduce(ProjectDoc doc) => ProjectDocReducers.SetKey(doc, newKey);
        public override string ToString() => $"Change key from {oldKey} to {newKey}";
    }

}
