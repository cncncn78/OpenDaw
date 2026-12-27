using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace OpenUtau.Core.Doc {
    // --- Project Root ---

    /// <summary>
    /// Immutable authored project document root. Safe to read lock-free from any execution lane.
    /// </summary>
    public sealed record ProjectDoc(
            Guid Id,
            string Name,
            string Comment,
            string FilePath,
            bool Saved,
            int Key,
            TimeAxisDoc TimeAxis,
            ImmutableArray<TrackDoc> Tracks,
            ImmutableArray<PartDoc> Parts) {
        private sealed class IndexCache<T> {
            public readonly ImmutableArray<T> Source;
            public readonly Dictionary<Guid, T> Map;

            public IndexCache(ImmutableArray<T> source, Dictionary<Guid, T> map) {
                Source = source;
                Map = map;
            }
        }

        public static ProjectDoc Empty { get; } = new ProjectDoc(
            Id: Guid.Empty,
            Name: "New Project",
            Comment: string.Empty,
            FilePath: string.Empty,
            Saved: false,
            Key: 0,
            TimeAxis: TimeAxisDoc.Default,
            Tracks: ImmutableArray<TrackDoc>.Empty,
            Parts: ImmutableArray<PartDoc>.Empty);

        public int Resolution => TimeAxis.Resolution;

        public int EndTick {
            get {
                int end = 0;
                for (int i = 0; i < Parts.Length; i++) {
                    int partEnd = Parts[i].End;
                    if (partEnd > end) {
                        end = partEnd;
                    }
                }
                return end;
            }
        }

        // Self-validating lazy lookup caches: reused across `with` expressions
        // and incremental edits whenever Tracks/Parts didn't change.
        private volatile IndexCache<TrackDoc>? tracksIndex;
        private volatile IndexCache<PartDoc>? partsIndex;

        public bool TryGetTrack(Guid id, [NotNullWhen(true)] out TrackDoc? track) {
            var cache = tracksIndex;
            if (cache == null || cache.Source != Tracks) {
                var map = new Dictionary<Guid, TrackDoc>(Tracks.Length);
                for (int i = 0; i < Tracks.Length; i++) {
                    map[Tracks[i].Id] = Tracks[i];
                }
                cache = new IndexCache<TrackDoc>(Tracks, map);
                tracksIndex = cache;
            }
            return cache.Map.TryGetValue(id, out track);
        }

        public bool TryGetPart(Guid id, [NotNullWhen(true)] out PartDoc? part) {
            var cache = partsIndex;
            if (cache == null || cache.Source != Parts) {
                var map = new Dictionary<Guid, PartDoc>(Parts.Length);
                for (int i = 0; i < Parts.Length; i++) {
                    map[Parts[i].Id] = Parts[i];
                }
                cache = new IndexCache<PartDoc>(Parts, map);
                partsIndex = cache;
            }
            return cache.Map.TryGetValue(id, out part);
        }

        public bool TryGetVoicePart(Guid id, [NotNullWhen(true)] out VoicePartDoc? part) {
            if (TryGetPart(id, out var p) && p is VoicePartDoc vp) {
                part = vp;
                return true;
            }
            part = null;
            return false;
        }

        public TrackDoc? GetTrackByNo(int trackNo) {
            return trackNo >= 0 && trackNo < Tracks.Length ? Tracks[trackNo] : null;
        }
    }

    /// <summary>Normalizes identity, ordering and derived durations for loaded project documents.</summary>
    public static class ProjectDocNormalizer {
        public static ProjectDoc Normalize(ProjectDoc doc, bool regenerateIds = false) {
            ArgumentNullException.ThrowIfNull(doc);
            var projectId = regenerateIds || doc.Id == Guid.Empty ? Guid.NewGuid() : doc.Id;
            var seenTracks = new HashSet<Guid>();
            var seenParts = new HashSet<Guid>();
            var seenNotes = new HashSet<Guid>();
            var tracks = ImmutableArray.CreateBuilder<TrackDoc>(doc.Tracks.Length);
            for (int i = 0; i < doc.Tracks.Length; i++) {
                var track = doc.Tracks[i];
                var id = regenerateIds ? Guid.NewGuid() : NextId(track.Id, seenTracks);
                tracks.Add(track with { Id = id, TrackNo = i });
            }
            var parts = ImmutableArray.CreateBuilder<PartDoc>(doc.Parts.Length);
            for (int i = 0; i < doc.Parts.Length; i++) {
                var part = doc.Parts[i];
                var id = regenerateIds ? Guid.NewGuid() : NextId(part.Id, seenParts);
                if (part is VoicePartDoc vp) {
                    var notes = ImmutableArray.CreateBuilder<NoteDoc>(vp.Notes.Length);
                    for (int n = 0; n < vp.Notes.Length; n++) {
                        var note = NoteDoc.Normalize(vp.Notes[n]);
                        var noteId = regenerateIds ? Guid.NewGuid() : NextId(note.Id, seenNotes);
                        notes.Add(note with { Id = noteId });
                    }
                    vp = vp with { Id = id, Notes = notes.MoveToImmutable() };
                    int minDuration = vp.GetMinDurTick(doc);
                    if (vp.Duration < minDuration) {
                        vp = vp with { Duration = minDuration };
                    }
                    parts.Add(vp);
                } else {
                    parts.Add(part with { Id = id });
                }
            }
            return doc with {
                Id = projectId,
                Tracks = tracks.MoveToImmutable(),
                Parts = parts.MoveToImmutable(),
            };
        }

        public static ProjectDoc RegenerateIds(ProjectDoc doc, string filePath = "", bool saved = false) {
            return Normalize(doc, regenerateIds: true) with { FilePath = filePath, Saved = saved };
        }

        private static Guid NextId(Guid id, HashSet<Guid> seen) {
            if (id == Guid.Empty || !seen.Add(id)) {
                Guid next;
                do {
                    next = Guid.NewGuid();
                } while (!seen.Add(next));
                return next;
            }
            return id;
        }
    }

    // --- TimeAxis ---

    public readonly record struct TempoPoint(int Position, double Bpm);

    public readonly record struct TimeSignaturePoint(int BarPosition, int BeatPerBar, int BeatUnit);

    /// <summary>
    /// Immutable snapshot of a project's tempo map and time signatures, holding a
    /// pre-built read-only <see cref="TimeAxis"/> for lock-free tick/ms conversion.
    /// </summary>
    public sealed class TimeAxisDoc {
        public static TimeAxisDoc Default { get; } = Create(
            480,
            ImmutableArray.Create(new TimeSignaturePoint(0, 4, 4)),
            ImmutableArray.Create(new TempoPoint(0, 120)));

        public int Resolution { get; }
        public ImmutableArray<TimeSignaturePoint> TimeSignatures { get; }
        public ImmutableArray<TempoPoint> Tempos { get; }

        private readonly TimeAxis axis;

        internal TimeAxisDoc(
                int resolution,
                ImmutableArray<TimeSignaturePoint> timeSignatures,
                ImmutableArray<TempoPoint> tempos,
                TimeAxis axis) {
            Resolution = resolution;
            TimeSignatures = timeSignatures;
            Tempos = tempos;
            this.axis = axis;
        }

        public static TimeAxisDoc Create(
                int resolution,
                ImmutableArray<TimeSignaturePoint> timeSignatures,
                ImmutableArray<TempoPoint> tempos) {
            var built = new TimeAxis();
            built.BuildSegments(resolution, timeSignatures, tempos);
            return new TimeAxisDoc(resolution, timeSignatures, tempos, built);
        }

        public double TickPosToMsPos(double tick) => axis.TickPosToMsPos(tick);
        public int MsPosToTickPos(double ms) => axis.MsPosToTickPos(ms);
        public double MsBetweenTickPos(double tickPos, double tickEnd) => axis.MsBetweenTickPos(tickPos, tickEnd);
        public int TicksBetweenMsPos(double msPos, double msEnd) => axis.TicksBetweenMsPos(msPos, msEnd);
        public double GetBpmAtTick(int tick) => axis.GetBpmAtTick(tick);
        public void TickPosToBarBeat(int tick, out int bar, out int beat, out int remainingTicks)
            => axis.TickPosToBarBeat(tick, out bar, out beat, out remainingTicks);
        public int BarBeatToTickPos(int bar, int beat) => axis.BarBeatToTickPos(bar, beat);
        public TimeSignaturePoint TimeSignatureAtBar(int bar) {
            return axis.TimeSignatureAtBar(bar);
        }
        public TimeSignaturePoint TimeSignatureAtTick(int tick) {
            return axis.TimeSignatureAtTick(tick);
        }
        public TimeAxis CloneTimeAxis() => axis.Clone();
    }

    // --- Tracks ---

    public sealed record MixFxDoc(
        bool Enabled,
        bool EqEnabled,
        bool CompEnabled,
        bool ReverbEnabled,
        string EqPreset,
        string CompPreset,
        string ReverbPreset,
        double EqLowDb,
        double EqMidFreq,
        double EqMidDb,
        double EqHighDb,
        double CompThresholdDb,
        double CompRatio,
        double CompMakeupDb,
        double ReverbSize,
        double ReverbDamp,
        double ReverbWet,
        double ReverbPreDelayMs) {
        public static MixFxDoc CreateDefault(bool enabled = false) => new MixFxDoc(
            Enabled: enabled,
            EqEnabled: true,
            CompEnabled: true,
            ReverbEnabled: true,
            EqPreset: "vocal_air",
            CompPreset: "gentle",
            ReverbPreset: "small_room",
            EqLowDb: 0.0,
            EqMidFreq: 3000.0,
            EqMidDb: 1.5,
            EqHighDb: 3.0,
            CompThresholdDb: -18.0,
            CompRatio: 2.0,
            CompMakeupDb: 2.5,
            ReverbSize: 0.30,
            ReverbDamp: 0.7,
            ReverbWet: 1.0,
            ReverbPreDelayMs: 0.0);
    }

    public sealed record TrackDoc(
        Guid Id,
        int TrackNo,
        string TrackName,
        string TrackColor,
        bool Mute,
        bool Solo,
        bool Muted,
        double Volume,
        double Pan,
        MixFxDoc? MixFx,
        string InstrumentId = "",
        string InstrumentFlags = "",
        string InstrumentState = "",
        string InstrumentPreset = "") {
        public static TrackDoc CreateDefault(ProjectDoc doc, int trackNo, string? trackName = null) {
            string name = trackName ?? NextDefaultTrackName(doc, trackNo);
            return new TrackDoc(
                Id: Guid.NewGuid(),
                TrackNo: trackNo,
                TrackName: name,
                TrackColor: "Blue",
                Mute: false,
                Solo: false,
                Muted: false,
                Volume: 0,
                Pan: 0,
                MixFx: null,
                InstrumentId: OpenUtau.Core.Instruments.InstrumentManager.DefaultInstrumentId,
                InstrumentFlags: string.Empty,
                InstrumentState: string.Empty,
                InstrumentPreset: string.Empty);
        }

        private static string NextDefaultTrackName(ProjectDoc doc, int trackNo) {
            int maxNum = 0;
            for (int i = 0; i < doc.Tracks.Length; i++) {
                var n = doc.Tracks[i].TrackName;
                if (n != null && int.TryParse(n.Replace("Track", ""), out int parsed) && parsed > maxNum) {
                    maxNum = parsed;
                }
            }
            if (trackNo > maxNum) {
                maxNum = trackNo;
            }
            return $"Track{maxNum + 1}";
        }

    }

    // --- Parts ---

    public abstract record PartDoc(
            Guid Id,
            string Name,
            string Comment,
            int TrackNo,
            int Position,
            int Duration) {
        public int End => Position + Duration;
        public abstract int GetMinDurTick(ProjectDoc doc);
        public abstract int GetMaxPosiTick(ProjectDoc doc);
    }

    public sealed record VoicePartDoc(
            Guid Id,
            string Name,
            string Comment,
            int TrackNo,
            int Position,
            int Duration,
            ImmutableArray<NoteDoc> Notes)
        : PartDoc(Id, Name, Comment, TrackNo, Position, Duration) {
        public override int GetMinDurTick(ProjectDoc doc) {
            int endTicks = Position + (Notes.Length > 0 ? Notes[^1].End : 1);
            doc.TimeAxis.TickPosToBarBeat(endTicks, out int bar, out int beat, out _);
            return doc.TimeAxis.BarBeatToTickPos(bar, beat + 1) - Position;
        }

        public override int GetMaxPosiTick(ProjectDoc doc) {
            int maxStartTick = Position + (Notes.Length > 0 ? Notes[0].Position : Duration);
            doc.TimeAxis.TickPosToBarBeat(maxStartTick, out int bar, out int beat, out _);
            return doc.TimeAxis.BarBeatToTickPos(bar, beat - 1);
        }

        public NoteDoc? FindNote(Guid noteId) {
            for (int i = 0; i < Notes.Length; i++) {
                if (Notes[i].Id == noteId) {
                    return Notes[i];
                }
            }
            return null;
        }

    }

    public sealed record WavePartDoc(
            Guid Id,
            string Name,
            string Comment,
            int TrackNo,
            int Position,
            int Duration,
            string FilePath,
            string RelativePath,
            double FileDurationMs,
            int Skip,
            int Trim,
            int FadeIn,
            int FadeOut)
        : PartDoc(Id, Name, Comment, TrackNo, Position, Duration) {
        public override int GetMinDurTick(ProjectDoc doc) => doc.Resolution;
        public double GetSkipMs(ProjectDoc doc) => doc.TimeAxis.MsBetweenTickPos(Position - Skip, Position);
        public override int GetMaxPosiTick(ProjectDoc doc) => End - doc.Resolution;
    }

    // --- Notes ---

    public sealed record NoteDoc(
            Guid Id,
            int Position,
            int Duration,
            int Tone,
            int Velocity = 100,
            int Pan = 64,
            double VolumeDb = 0,
            int Tuning = 0) {
        public const int MinVelocity = 1;
        public const int MaxVelocity = 127;
        public const int DefaultVelocity = 100;
        public const int MinPan = 0;
        public const int MaxPan = 127;
        public const int DefaultPan = 64;
        public const double MinVolumeDb = -32;
        public const double MaxVolumeDb = 12;
        public const int MinTuningCents = -100;
        public const int MaxTuningCents = 100;

        public int End => Position + Duration;
        public float AdjustedTone => Tone + Tuning / 100f;
        public bool IsSilent => VolumeDb <= MinVolumeDb;
        public double VolumeGain => IsSilent ? 0 : Math.Pow(10, VolumeDb / 20.0);

        public static int ClampVelocity(int value) => Math.Clamp(value, MinVelocity, MaxVelocity);
        public static int ClampPan(int value) => Math.Clamp(value, MinPan, MaxPan);
        public static double ClampVolumeDb(double value) => Math.Clamp(value, MinVolumeDb, MaxVolumeDb);
        public static int ClampTuning(int value) => Math.Clamp(value, MinTuningCents, MaxTuningCents);

        public static NoteDoc Normalize(NoteDoc note) {
            int velocity = ClampVelocity(note.Velocity);
            int pan = ClampPan(note.Pan);
            double volumeDb = ClampVolumeDb(note.VolumeDb);
            int tuning = ClampTuning(note.Tuning);
            if (velocity == note.Velocity && pan == note.Pan && volumeDb == note.VolumeDb && tuning == note.Tuning) {
                return note;
            }
            return note with { Velocity = velocity, Pan = pan, VolumeDb = volumeDb, Tuning = tuning };
        }

        public static NoteDoc CreateDefault(int tone, int position, int duration) {
            return new NoteDoc(
                Id: Guid.NewGuid(),
                Position: position,
                Duration: duration,
                Tone: tone,
                Velocity: DefaultVelocity,
                Pan: DefaultPan,
                VolumeDb: 0,
                Tuning: 0);
        }
    }
}
