using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Util;
using Serilog;

namespace OpenUtau.Core.Format {
    /// <summary>
    /// DAWNOU's native project format. This is a deliberately distinct schema from
    /// the old project formats: it has its own magic marker and version, only stores
    /// minimal DAW data, and never accepts old project files.
    /// </summary>
    public static class Udx {
        public const string FormatMarker = "dawnou";
        public const int CurrentVersion = 1;

        public static ProjectDoc Create() {
            var defaultTrack = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "Track1");
            return ProjectDoc.Empty with {
                Id = Guid.NewGuid(),
                Saved = false,
                Tracks = ImmutableArray.Create(defaultTrack),
            };
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> savePathLocks =
            new System.Collections.Concurrent.ConcurrentDictionary<string, object>(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        public static void Save(string filePath, ProjectDoc doc) {
            string yaml = Serialize(doc, filePath);
            string normalizedPath = Path.GetFullPath(filePath);
            var pathLock = savePathLocks.GetOrAdd(normalizedPath, static _ => new object());
            lock (pathLock) {
                string tmpPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
                try {
                    File.WriteAllText(tmpPath, yaml, Encoding.UTF8);
                    File.Move(tmpPath, filePath, overwrite: true);
                } catch {
                    try {
                        if (File.Exists(tmpPath)) {
                            File.Delete(tmpPath);
                        }
                    } catch { }
                    throw;
                }
            }
        }

        public static string Serialize(ProjectDoc doc, string filePath) {
            return Yaml.DefaultSerializer.Serialize(ToDto(doc, filePath));
        }

        public sealed class SaveProjectWorkUnit : Execution.IWorkUnit<(string FilePath, ProjectDoc Doc)> {
            public static SaveProjectWorkUnit Shared { get; } = new SaveProjectWorkUnit();
            public Execution.WorkLaneId Lane => Execution.WorkLaneId.Save;

            public ValueTask RunAsync((string FilePath, ProjectDoc Doc) input, CancellationToken ct = default) {
                ct.ThrowIfCancellationRequested();
                Save(input.FilePath, input.Doc);
                return ValueTask.CompletedTask;
            }
        }

        public static ProjectDoc Load(string filePath) {
            string text = File.ReadAllText(filePath, Encoding.UTF8);
            if (!Regex.IsMatch(text, @"(?m)^\s*format:\s*dawnou\s*$")) {
                throw new FileFormatException("Not a DAWNOU project file.");
            }
            var dto = Yaml.DefaultDeserializer.Deserialize<UdxProject>(text)
                ?? throw new FileFormatException("Invalid DAWNOU project file.");
            if (dto.version != CurrentVersion) {
                throw new MessageCustomizableException(
                    $"Unsupported DAWNOU project version: {dto.version}",
                    $"<translate:errors.failed.opennewerproject>:\n{filePath}",
                    new FileFormatException($"Unsupported DAWNOU project version: {dto.version}"));
            }
            var project = ProjectDocNormalizer.Normalize(FromDto(dto, filePath));
            return project with { FilePath = filePath, Saved = true };
        }

        private static UdxProject ToDto(ProjectDoc doc, string filePath) {
            string projectDir = Path.GetDirectoryName(
                string.IsNullOrEmpty(doc.FilePath) ? filePath : doc.FilePath) ?? string.Empty;
            var dto = new UdxProject {
                format = FormatMarker,
                version = CurrentVersion,
                id = doc.Id,
                name = doc.Name,
                comment = doc.Comment,
                key = doc.Key,
            };
            foreach (var ts in doc.TimeAxis.TimeSignatures) {
                dto.time_signatures.Add(new UdxTimeSignature {
                    bar_position = ts.BarPosition,
                    beat_per_bar = ts.BeatPerBar,
                    beat_unit = ts.BeatUnit,
                });
            }
            foreach (var tempo in doc.TimeAxis.Tempos) {
                dto.tempos.Add(new UdxTempo {
                    position = tempo.Position,
                    bpm = tempo.Bpm,
                });
            }
            foreach (var track in doc.Tracks) {
                dto.tracks.Add(new UdxTrack {
                    id = track.Id,
                    track_name = track.TrackName,
                    track_color = track.TrackColor,
                    mute = track.Mute,
                    solo = track.Solo,
                    volume = track.Volume,
                    pan = track.Pan,
                    mix_fx = ToDto(track.MixFx),
                    instrument_id = track.InstrumentId,
                    instrument_flags = track.InstrumentFlags,
                    instrument_state = track.InstrumentState,
                    instrument_preset = track.InstrumentPreset,
                });
            }
            foreach (var part in doc.Parts) {
                if (part is VoicePartDoc voice) {
                    var dtoPart = new UdxPart {
                        type = "voice",
                        id = voice.Id,
                        name = voice.Name,
                        comment = voice.Comment,
                        track_no = voice.TrackNo,
                        position = voice.Position,
                        duration = voice.Duration,
                    };
                    foreach (var note in voice.Notes) {
                        dtoPart.notes.Add(new UdxNote {
                            id = note.Id,
                            position = note.Position,
                            duration = note.Duration,
                            tone = note.Tone,
                            velocity = note.Velocity,
                            pan = note.Pan,
                            volume_db = note.VolumeDb,
                            tuning = note.Tuning,
                        });
                    }
                    dto.parts.Add(dtoPart);
                } else if (part is WavePartDoc wave) {
                    string relativePath = wave.RelativePath;
                    if (!string.IsNullOrEmpty(wave.FilePath) && !string.IsNullOrEmpty(projectDir)) {
                        try {
                            relativePath = Path.GetRelativePath(projectDir, wave.FilePath);
                        } catch {
                            relativePath = wave.RelativePath;
                        }
                    }
                    dto.parts.Add(new UdxPart {
                        type = "wave",
                        id = wave.Id,
                        name = wave.Name,
                        comment = wave.Comment,
                        track_no = wave.TrackNo,
                        position = wave.Position,
                        duration = wave.Duration,
                        relative_path = relativePath,
                        file_duration_ms = wave.FileDurationMs,
                        skip = wave.Skip,
                        trim = wave.Trim,
                        fadein = wave.FadeIn,
                        fadeout = wave.FadeOut,
                    });
                }
            }
            return dto;
        }

        private static UdxMixFx? ToDto(MixFxDoc? fx) {
            if (fx == null) {
                return null;
            }
            return new UdxMixFx {
                enabled = fx.Enabled,
                eq_enabled = fx.EqEnabled,
                comp_enabled = fx.CompEnabled,
                reverb_enabled = fx.ReverbEnabled,
                eq_preset = fx.EqPreset,
                comp_preset = fx.CompPreset,
                reverb_preset = fx.ReverbPreset,
                eq_low_db = fx.EqLowDb,
                eq_mid_freq = fx.EqMidFreq,
                eq_mid_db = fx.EqMidDb,
                eq_high_db = fx.EqHighDb,
                comp_threshold_db = fx.CompThresholdDb,
                comp_ratio = fx.CompRatio,
                comp_makeup_db = fx.CompMakeupDb,
                reverb_size = fx.ReverbSize,
                reverb_damp = fx.ReverbDamp,
                reverb_wet = fx.ReverbWet,
                reverb_pre_delay_ms = fx.ReverbPreDelayMs,
            };
        }

        private static ProjectDoc FromDto(UdxProject dto, string filePath) {
            var timeSigs = (dto.time_signatures ?? new List<UdxTimeSignature>())
                .Select(ts => new TimeSignaturePoint(ts.bar_position, ts.beat_per_bar, ts.beat_unit))
                .OrderBy(ts => ts.BarPosition)
                .ToImmutableArray();
            if (timeSigs.IsDefaultOrEmpty) {
                timeSigs = ImmutableArray.Create(new TimeSignaturePoint(0, 4, 4));
            }
            var tempos = (dto.tempos ?? new List<UdxTempo>())
                .Select(tempo => new TempoPoint(tempo.position, tempo.bpm))
                .OrderBy(tempo => tempo.Position)
                .ToImmutableArray();
            if (tempos.IsDefaultOrEmpty) {
                tempos = ImmutableArray.Create(new TempoPoint(0, 120));
            }
            var timeAxis = TimeAxisDoc.Create(480, timeSigs, tempos);
            var trackDtos = dto.tracks ?? new List<UdxTrack>();
            var tracks = ImmutableArray.CreateBuilder<TrackDoc>(trackDtos.Count);
            foreach (var track in trackDtos) {
                tracks.Add(new TrackDoc(
                    Id: track.id,
                    TrackNo: tracks.Count,
                    TrackName: track.track_name ?? "Track",
                    TrackColor: track.track_color ?? "Blue",
                    Mute: track.mute,
                    Solo: track.solo,
                    Muted: track.mute && !track.solo,
                    Volume: track.volume,
                    Pan: track.pan,
                    MixFx: FromDto(track.mix_fx),
                    InstrumentId: track.instrument_id ?? string.Empty,
                    InstrumentFlags: track.instrument_flags ?? string.Empty,
                    InstrumentState: track.instrument_state ?? string.Empty,
                    InstrumentPreset: track.instrument_preset ?? string.Empty));
            }
            string projectDir = Path.GetDirectoryName(filePath) ?? string.Empty;
            var partDtos = dto.parts ?? new List<UdxPart>();
            var parts = ImmutableArray.CreateBuilder<PartDoc>(partDtos.Count);
            foreach (var part in partDtos) {
                if (string.Equals(part.type, "voice", StringComparison.OrdinalIgnoreCase)) {
                    var notes = (part.notes ?? new List<UdxNote>())
                        .Select(note => NoteDoc.Normalize(new NoteDoc(
                            Id: note.id,
                            Position: note.position,
                            Duration: note.duration,
                            Tone: note.tone,
                            Velocity: note.velocity,
                            Pan: note.pan,
                            VolumeDb: note.volume_db,
                            Tuning: note.tuning)))
                        .OrderBy(note => note.Position)
                        .ThenBy(note => note.Duration)
                        .ThenBy(note => note.Id)
                        .ToImmutableArray();
                    parts.Add(new VoicePartDoc(
                        Id: part.id,
                        Name: part.name ?? "New Part",
                        Comment: part.comment ?? string.Empty,
                        TrackNo: part.track_no,
                        Position: part.position,
                        Duration: part.duration,
                        Notes: notes));
                } else if (string.Equals(part.type, "wave", StringComparison.OrdinalIgnoreCase)) {
                    string relative = part.relative_path ?? string.Empty;
                    string fullPath = relative;
                    if (!string.IsNullOrEmpty(relative) && !Path.IsPathRooted(relative)) {
                        fullPath = Path.GetFullPath(Path.Combine(projectDir, relative));
                    }
                    string name = !string.IsNullOrEmpty(part.name)
                        ? part.name!
                        : Path.GetFileName(fullPath);
                    parts.Add(new WavePartDoc(
                        Id: part.id,
                        Name: name,
                        Comment: part.comment ?? string.Empty,
                        TrackNo: part.track_no,
                        Position: part.position,
                        Duration: part.duration,
                        FilePath: fullPath,
                        RelativePath: relative,
                        FileDurationMs: part.file_duration_ms,
                        Skip: part.skip,
                        Trim: part.trim,
                        FadeIn: part.fadein,
                        FadeOut: part.fadeout));
                }
            }
            return new ProjectDoc(
                Id: dto.id,
                Name: dto.name ?? "New Project",
                Comment: dto.comment ?? string.Empty,
                FilePath: filePath,
                Saved: true,
                Key: dto.key,
                TimeAxis: timeAxis,
                Tracks: tracks.MoveToImmutable(),
                Parts: parts.MoveToImmutable());
        }

        private static MixFxDoc? FromDto(UdxMixFx? fx) {
            if (fx == null) {
                return null;
            }
            return new MixFxDoc(
                Enabled: fx.enabled,
                EqEnabled: fx.eq_enabled,
                CompEnabled: fx.comp_enabled,
                ReverbEnabled: fx.reverb_enabled,
                EqPreset: fx.eq_preset ?? string.Empty,
                CompPreset: fx.comp_preset ?? string.Empty,
                ReverbPreset: fx.reverb_preset ?? string.Empty,
                EqLowDb: fx.eq_low_db,
                EqMidFreq: fx.eq_mid_freq,
                EqMidDb: fx.eq_mid_db,
                EqHighDb: fx.eq_high_db,
                CompThresholdDb: fx.comp_threshold_db,
                CompRatio: fx.comp_ratio,
                CompMakeupDb: fx.comp_makeup_db,
                ReverbSize: fx.reverb_size,
                ReverbDamp: fx.reverb_damp,
                ReverbWet: fx.reverb_wet,
                ReverbPreDelayMs: fx.reverb_pre_delay_ms);
        }
    }

    public sealed class UdxProject {
        public string format = "dawnou";
        public int version = 1;
        public Guid id = Guid.NewGuid();
        public string name = "New Project";
        public string comment = string.Empty;
        public int key;
        public List<UdxTimeSignature> time_signatures = new List<UdxTimeSignature>();
        public List<UdxTempo> tempos = new List<UdxTempo>();
        public List<UdxTrack> tracks = new List<UdxTrack>();
        public List<UdxPart> parts = new List<UdxPart>();
    }

    public sealed class UdxTimeSignature {
        public int bar_position;
        public int beat_per_bar = 4;
        public int beat_unit = 4;
    }

    public sealed class UdxTempo {
        public int position;
        public double bpm = 120;
    }

    public sealed class UdxTrack {
        public Guid id = Guid.NewGuid();
        public string track_name = "Track";
        public string track_color = "Blue";
        public bool mute;
        public bool solo;
        public double volume;
        public double pan;
        public UdxMixFx? mix_fx;
        public string instrument_id = string.Empty;
        public string instrument_flags = string.Empty;
        public string instrument_state = string.Empty;
        public string instrument_preset = string.Empty;
    }

    public sealed class UdxMixFx {
        public bool enabled;
        public bool eq_enabled = true;
        public bool comp_enabled = true;
        public bool reverb_enabled = true;
        public string eq_preset = "vocal_air";
        public string comp_preset = "gentle";
        public string reverb_preset = "small_room";
        public double eq_low_db;
        public double eq_mid_freq = 3000.0;
        public double eq_mid_db = 1.5;
        public double eq_high_db = 3.0;
        public double comp_threshold_db = -18.0;
        public double comp_ratio = 2.0;
        public double comp_makeup_db = 2.5;
        public double reverb_size = 0.30;
        public double reverb_damp = 0.7;
        public double reverb_wet = 1.0;
        public double reverb_pre_delay_ms = 0.0;
    }

    public sealed class UdxPart {
        public string type = "voice";
        public Guid id = Guid.NewGuid();
        public string name = "New Part";
        public string comment = string.Empty;
        public int track_no;
        public int position;
        public int duration;
        public List<UdxNote> notes = new List<UdxNote>();
        public string? relative_path;
        public double file_duration_ms;
        public int skip;
        public int trim;
        public int fadein;
        public int fadeout;
    }

    public sealed class UdxNote {
        public Guid id = Guid.NewGuid();
        public int position;
        public int duration;
        public int tone;
        public int velocity = NoteDoc.DefaultVelocity;
        public int pan = NoteDoc.DefaultPan;
        public double volume_db = 0;
        public int tuning = 0;
    }
}
