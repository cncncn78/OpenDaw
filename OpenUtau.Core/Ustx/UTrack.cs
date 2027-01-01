using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Api;
using OpenUtau.Core.Render;
using OpenUtau.Core.Instruments;
using OpenUtau.Classic;
using Serilog;
using YamlDotNet.Serialization;

namespace OpenUtau.Core.Ustx {
    /// <summary>
    /// The three kinds of track OpenDaw knows. The numeric values are the
    /// "1 / 2 / 3" track kinds in the UI: audio, vocal, instrument.
    /// </summary>
    public enum UTrackType {
        /// <summary>Vocal track: the original OpenUtau singer, phonemizer and resampler workflow. Zero so old projects stay vocal.</summary>
        Vocal = 0,
        /// <summary>Audio track: plays imported mp3 / wav / ogg / flac parts.</summary>
        Audio = 1,
        /// <summary>Instrument track: DAW-style notes played by an OpenDaw instrument.</summary>
        Instrument = 2,
        Effects = 3,
    }

    public class URenderSettings {
        public string renderer;
        public string resampler;
        public string wavtool;

        [YamlIgnore] public IRenderer Renderer { get; set; }
        [YamlIgnore] public IResampler Resampler { get; set; }
        [YamlIgnore] public IWavtool Wavtool { get; set; }

        public void Validate(UTrack track) {
            if (track.Singer == null || !track.Singer.Found) {
                renderer = null;
                Renderer = null;
                resampler = null;
                Resampler = null;
                wavtool = null;
                Wavtool = null;
                return;
            }
            if (string.IsNullOrEmpty(renderer)) {
                renderer = Renderers.GetDefaultRenderer(track.Singer.SingerType);
            }
            if (renderer != Renderer?.ToString()) {
                Renderer = Renderers.GetOrCreate(renderer);
            }
            if (renderer == Renderers.CLASSIC) {
                if (string.IsNullOrEmpty(resampler)) {
                    if (!Util.Preferences.Default.DefaultResamplers.TryGetValue(renderer, out resampler)) {
                        resampler = null;
                    }
                }
                if (string.IsNullOrEmpty(resampler) || resampler != Resampler?.ToString()) {
                    Resampler = ToolsManager.Inst.GetResampler(resampler);
                    resampler = Resampler.ToString();
                }
                if (string.IsNullOrEmpty(wavtool)) {
                    if (!Util.Preferences.Default.DefaultWavtools.TryGetValue(renderer, out wavtool)) {
                        wavtool = null;
                    }
                }
                if (string.IsNullOrEmpty(wavtool) || wavtool != Wavtool?.ToString()) {
                    Wavtool = ToolsManager.Inst.GetWavtool(wavtool);
                    wavtool = Wavtool.ToString();
                }
            } else {
                wavtool = null;
                Wavtool = null;
            }
        }

        public URenderSettings Clone() {
            return new URenderSettings {
                renderer = renderer,
                resampler = resampler,
                wavtool = wavtool,
            };
        }
    }

    public class UTrack {
        public string singer;
        public string phonemizer;
        public URenderSettings RendererSettings { get; set; } = new URenderSettings();

        private USinger singer_;

        [YamlIgnore]
        public USinger Singer {
            get => singer_;
            set {
                if (singer_ != value) {
                    singer_ = value;
                    VoiceColorExp = null;
                    VoiceColor2Exp = null;
                }
            }
        }
        [YamlIgnore] public Phonemizer Phonemizer { get; set; } = PhonemizerFactory.Get(typeof(DefaultPhonemizer)).Create();
        [YamlIgnore] public string PhonemizerTag => Phonemizer.Tag;
        [YamlIgnore] public int TrackNo { set; get; }
        public string TrackName { get; set; } = "New Track";
        public string TrackColor { get; set; } = "Blue";
        /// <summary>Audio, vocal or instrument. Missing in old projects, which default to vocal.</summary>
        public UTrackType TrackType { get; set; } = UTrackType.Vocal;
        /// <summary>The selected instrument id for an instrument track (see InstrumentManager).</summary>
        public string InstrumentId { get; set; } = string.Empty;
        /// <summary>UTAU-style flag string for an instrument track, e.g. "g-20 B35 H40 A120".</summary>
        public string InstrumentFlags { get; set; } = string.Empty;
        /// <summary>Selected SoundFont preset for an SF2 instrument: "bank:patch" (bank 128 = GM drums). Empty = 0:0.</summary>
        public string InstrumentPreset { get; set; } = string.Empty;
        /// <summary>
        /// Base64 plug-in state for VST3/VST2 instruments, saved in the project.
        /// VST3: raw component state (IComponent::getState). VST2: .fxp/.fxb preset
        /// image accepted by VST2 SetState. Empty = plug-in defaults.
        /// </summary>
        public string InstrumentState { get; set; } = string.Empty;
        /// <summary>Target track number of an effect track (-1 = not chosen yet). Only audio/vocal/instrument tracks are valid targets.</summary>
        public int EffectTargetTrackNo { get; set; } = -1;
        /// <summary>Serial effect chain of an effect track (VST3/VST2 effects and built-in effects).</summary>
        public List<UTrackEffect> EffectChain { get; set; } = new List<UTrackEffect>();
        [YamlIgnore] public bool IsEffects => TrackType == UTrackType.Effects;
        /// <summary>
        /// Native instrument parameter values (normalized 0..1) keyed by parameter
        /// id (VST3/VST2 numeric id as text). Only non-default values are stored.
        /// Built-in synths use Flags/curves; SF2 has no continuous parameters yet.
        /// </summary>
        public Dictionary<string, double> InstrumentParams { get; set; } = new Dictionary<string, double>();
        /// <summary>
        /// Native parameter automation envelopes keyed by parameter id (same ids as
        /// InstrumentParams). Positions are absolute project ticks, values normalized
        /// 0..1. An empty lane means the parameter uses its static value/default.
        /// </summary>
        public Dictionary<string, List<UAutomationPoint>> InstrumentAutomation { get; set; } = new Dictionary<string, List<UAutomationPoint>>();
        [YamlIgnore] public bool IsVocal => TrackType == UTrackType.Vocal;
        [YamlIgnore] public bool IsAudio => TrackType == UTrackType.Audio;
        [YamlIgnore] public bool IsInstrument => TrackType == UTrackType.Instrument;
        [YamlIgnore] public bool Muted { set; get; }
        public bool Mute { get; set; }
        public bool Solo { get; set; }
        // Per-track post-processing FX.  null = no FX configured (bypass).
        // Backwards compatible: older ustx files simply load with this null.
        public UMixFx MixFx { get; set; }
        public double Volume { set; get; }
        public double Pan { set; get; }

        public List<UExpressionDescriptor> TrackExpressions { get; set; } = new List<UExpressionDescriptor>();
        /// <summary>The id of an expression graph overriding the project's default for this track's renderer.</summary>
        public string? ExpressionGraph { get; set; }
        [YamlIgnore] public UExpressionDescriptor VoiceColorExp { set; get; }
        [YamlIgnore] public UExpressionDescriptor VoiceColor2Exp { set; get; }
        public string[] VoiceColorNames { get; set; } = new string[] { "" };

        public UTrack() {
        }
        public UTrack(UProject project) {
            int trackCount = 0;
            if (project.tracks != null && project.tracks.Count > 0) {
                trackCount = project.tracks.Max(t => int.TryParse(t.TrackName.Replace("Track", ""), out int result) ? result : 0);
                if (project.tracks.Count > trackCount) {
                    trackCount = project.tracks.Count;
                }
            }
            TrackName = "Track" + (trackCount + 1);
        }
        public UTrack(string trackName) {
            TrackName = trackName;
        }

        /// <summary>
        /// Piano-roll descriptor for an expression on this track. On Instrument tracks
        /// VEL is exposed as a drawable curve lane (0..200, same range as the per-note
        /// velocity expression); the Note Properties per-note VEL keeps using the
        /// untouched Numerical descriptor. All other expressions use the normal
        /// project/track descriptor.
        /// </summary>
        public bool GetPianoRollDescriptor(UProject project, string abbr, out UExpressionDescriptor descriptor) {
            if (!TryGetExpDescriptor(project, abbr, out descriptor)) {
                return false;
            }
            if (TrackType == UTrackType.Instrument && abbr == Format.Ustx.VEL
                && descriptor.type == UExpressionType.Numerical) {
                var curve = descriptor.Clone();
                curve.type = UExpressionType.Curve;
                curve.name = "velocity (curve)";
                descriptor = curve;
            }
            return true;
        }

        public bool TryGetExpDescriptor(UProject project, string abbr, out UExpressionDescriptor descriptor) {
            if (abbr == Format.Ustx.CLR && VoiceColorExp != null) {
                descriptor = VoiceColorExp;
                return true;
            } else if (abbr == Format.Ustx.CLRY && VoiceColor2Exp != null) {
                descriptor = VoiceColor2Exp;
                return true;
            }
            foreach (var trackExp in TrackExpressions) {
                if (trackExp.abbr == abbr) {
                    descriptor = trackExp;
                    return true;
                }
            }
            return project.expressions.TryGetValue(abbr, out descriptor);
        }

        public static readonly string[] InstrumentNoteExpressions = {
            Format.Ustx.VEL, Format.Ustx.VOL, Format.Ustx.ATK, Format.Ustx.DEC,
            Format.Ustx.GEN, Format.Ustx.BRE, Format.Ustx.LPF, Format.Ustx.NORM,
            Format.Ustx.MOD, Format.Ustx.SHFT,
        };

        /// <summary>Note-level parameters (numeric/options) consumed by an instrument source.</summary>
        public static string[] GetInstrumentNoteExpressions(InstrumentSourceType source) => source switch {
            InstrumentSourceType.Builtin => InstrumentNoteExpressions,
            InstrumentSourceType.VST3 => new[] { Format.Ustx.VEL, Format.Ustx.SHFT },
            _ => new[] { Format.Ustx.VEL },
        };

        /// <summary>
        /// Expressions/curves usable in the piano roll for an instrument source:
        /// note-level parameters plus the curves that source renders. Vocal tracks
        /// keep the full project expression list.
        /// </summary>
        public static string[] GetInstrumentPianoRollExpressions(InstrumentSourceType source) => source switch {
            InstrumentSourceType.Builtin => new[] {
                // No PITD / anchor-pitch lane on instrument tracks; DYN + VEL + synth params.
                Format.Ustx.DYN,
                Format.Ustx.VEL, Format.Ustx.VOL, Format.Ustx.ATK, Format.Ustx.DEC,
                Format.Ustx.GEN, Format.Ustx.GENC, Format.Ustx.BRE, Format.Ustx.BREC,
                Format.Ustx.LPF, Format.Ustx.NORM, Format.Ustx.MOD,
                Format.Ustx.SHFT, Format.Ustx.SHFC,
            },
            InstrumentSourceType.VST3 => new[] {
                Format.Ustx.DYN, Format.Ustx.VEL, Format.Ustx.SHFT,
            },
            _ => new[] { Format.Ustx.DYN, Format.Ustx.VEL },
        };

        /// <summary>
        /// The expression selector in the piano roll uses this list. For Instrument
        /// tracks it only exposes expressions the current source actually consumes;
        /// Vocal tracks keep every project expression.
        /// </summary>
        public List<UExpressionDescriptor> GetSupportedPianoRollExps(UProject project) {
            var list = new List<UExpressionDescriptor>();
            if (TrackType == UTrackType.Audio) {
                return list;
            }
            if (TrackType == UTrackType.Instrument) {
                var instrument = InstrumentManager.Inst.GetOrDefault(InstrumentId);
                var abbrs = instrument.IsPlayable
                    ? GetInstrumentPianoRollExpressions(instrument.SourceType)
                    : new[] { Format.Ustx.DYN, Format.Ustx.VEL };
                foreach (var abbr in abbrs) {
                    if (GetPianoRollDescriptor(project, abbr, out var descriptor)) {
                        list.Add(descriptor);
                    }
                }
                return list;
            }
            list.AddRange(project.expressions.Values);
            return list;
        }

        public List<UExpressionDescriptor> GetSupportedExps(UProject project) {
            var list = new List<UExpressionDescriptor>();
            if (TrackType == UTrackType.Audio) {
                return list;
            }
            if (TrackType == UTrackType.Instrument) {
                // Only parameters the selected instrument source actually consumes
                // are offered. Built-in synths read the ten note expressions below;
                // hosted VST3 reads VEL + SHFT (plus the DYN curve), and VST2/SF2
                // read VEL (plus DYN). Unknown/custom instrument expressions are
                // not shown because no instrument can use them.
                var instrument = InstrumentManager.Inst.GetOrDefault(InstrumentId);
                var abbrs = instrument.IsPlayable
                    ? GetInstrumentNoteExpressions(instrument.SourceType)
                    : new[] { Format.Ustx.VEL };
                foreach (var abbr in abbrs) {
                    if (TryGetExpDescriptor(project, abbr, out var instrumentDescriptor)
                        && instrumentDescriptor.type is UExpressionType.Numerical or UExpressionType.Options) {
                        list.Add(instrumentDescriptor);
                    }
                }
                return list;
            }
            if (RendererSettings.Renderer == null) {
                return list;
            }
            var exps = project.expressions.Keys.ToList();
            exps.Union(TrackExpressions.Select(exp => exp.abbr));
            foreach (var abbr in exps) {
                if (TryGetExpDescriptor(project, abbr, out var descriptor) && RendererSettings.Renderer.SupportsExpression(descriptor)) {
                    list.Add(descriptor);
                }
            }
            return list;
        }

        public void OnSingerRefreshed() {
            if (Singer != null && Singer.Loaded && !SingerManager.Inst.Singers.ContainsKey(Singer.Id)) {
                Singer = USinger.CreateMissing(Singer.Name);
            }
            VoiceColorExp = null;
            VoiceColor2Exp = null;
        }

        public void Validate(ValidateOptions options, UProject project) {
            if (Singer != null && Singer.Found) {
                Singer.EnsureLoaded();
            }
            Pipeline.DocumentSnapshotStore.Inst.SetTrack(this);
            if (RendererSettings == null) {
                RendererSettings = new URenderSettings();
            }
            RendererSettings.Validate(this);
            if (project.expressions.TryGetValue(Format.Ustx.CLR, out var descriptor)) {
                if (VoiceColorExp == null && Singer != null && Singer.Found && Singer.Loaded) {
                    var colors = Singer.Subbanks.Select(subbank => subbank.Color).ToHashSet();
                    if (colors.Count > 0) {
                        VoiceColorExp = descriptor.Clone();
                        VoiceColorExp.options = colors.OrderBy(c => c).ToArray();
                        VoiceColorExp.max = VoiceColorExp.options.Length - 1;
                        VoiceColorExp.CustomDefaultValue = Math.Clamp(VoiceColorExp.CustomDefaultValue, VoiceColorExp.min, VoiceColorExp.max);
                    }
                }
            }
            if (project.expressions.TryGetValue(Format.Ustx.CLRY, out var descriptor2)) {
                if (VoiceColor2Exp == null && Singer != null && Singer.Found && Singer.Loaded) {
                    var colors = Singer.Subbanks.Select(subbank => subbank.Color).ToHashSet();
                    if (colors.Count > 0) {
                        VoiceColor2Exp = descriptor2.Clone();
                        VoiceColor2Exp.options = colors.OrderBy(c => c).ToArray();
                        VoiceColor2Exp.max = VoiceColor2Exp.options.Length - 1;
                        VoiceColor2Exp.CustomDefaultValue = Math.Clamp(VoiceColor2Exp.CustomDefaultValue, VoiceColor2Exp.min, VoiceColor2Exp.max);
                    }
                }
            }
        }

        public bool ValidateVoiceColor(out string[] oldColors, out string[] newColors) {
            bool discrepancy = false;
            oldColors = VoiceColorNames.ToArray();
            newColors = new string[0];

            if (Singer != null && Singer.Found && VoiceColorExp != null && VoiceColorExp.options.Length > 0) {
                newColors = VoiceColorExp.options.ToArray();

                if (VoiceColorNames.Length > 1) {
                    if (VoiceColorNames.Length != VoiceColorExp.options.Length) {
                        discrepancy = true;
                    } else {
                        for (int i = 0; i < VoiceColorNames.Length; i++) {
                            if (VoiceColorNames[i] != VoiceColorExp.options[i]) {
                                discrepancy = true;
                                break;
                            }
                        }
                    }
                }
                VoiceColorNames = VoiceColorExp.options.ToArray();
            }
            return discrepancy;
        }

        public void BeforeSave() {
            singer = Singer?.Id;
            phonemizer = Phonemizer.GetType().FullName;
            if (TrackType == UTrackType.Instrument && string.IsNullOrWhiteSpace(InstrumentId)) {
                InstrumentId = InstrumentManager.DefaultInstrumentId;
            }
            InstrumentId ??= string.Empty;
            InstrumentFlags ??= string.Empty;
            InstrumentPreset ??= string.Empty;
            EffectChain ??= new List<UTrackEffect>();
            EffectChain.RemoveAll(e => e == null || string.IsNullOrWhiteSpace(e.EffectId));
            if (TrackType != UTrackType.Effects) {
                EffectChain.Clear();
                EffectTargetTrackNo = -1;
            }
            InstrumentParams ??= new Dictionary<string, double>();
            InstrumentAutomation ??= new Dictionary<string, List<UAutomationPoint>>();
            InstrumentAutomation = InstrumentAutomation
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && kv.Value.Count > 0)
                .ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value
                        .Where(p => p != null)
                        .Select(p => new UAutomationPoint { position = Math.Max(0, p.position), value = Math.Clamp(p.value, 0.0, 1.0) })
                        .OrderBy(p => p.position)
                        .ToList());
            if (Singer != null && Singer.Found && VoiceColorExp != null && VoiceColorExp.options.Length > 0) {
                VoiceColorNames = VoiceColorExp.options.ToArray();
            } else {
                VoiceColorNames = new string[] { "" };
            }
        }

        public void AfterLoad(UProject project) {
            InstrumentAutomation ??= new Dictionary<string, List<UAutomationPoint>>();
            InstrumentParams ??= new Dictionary<string, double>();
            if (Phonemizer == null || !string.IsNullOrEmpty(phonemizer)) {
                try {
                    var factory = PhonemizerFactory.Get(phonemizer);
                    Phonemizer = factory?.Create();
                    phonemizer = null;
                } catch (Exception e) {
                    Log.Error(e, $"Failed to load phonemizer {phonemizer}");
                }
            }
            if (Phonemizer == null) {
                Phonemizer = PhonemizerFactory.Get(typeof(DefaultPhonemizer)).Create();
            }
            if (Singer == null && !string.IsNullOrEmpty(singer)) {
                Singer = SingerManager.Inst.GetSinger(singer);
                if (Singer == null) {
                    Singer = USinger.CreateMissing(singer);
                }
            }
            if (RendererSettings == null) {
                RendererSettings = new URenderSettings();
            }
            if (TrackType == UTrackType.Instrument && string.IsNullOrWhiteSpace(InstrumentId)) {
                InstrumentId = InstrumentManager.DefaultInstrumentId;
                InstrumentFlags ??= string.Empty;
            }
            if (TrackType == UTrackType.Audio) {
                // Audio tracks have no singer, renderer or phonemizer.
                Singer = null;
                RendererSettings = new URenderSettings();
            }
            if (Singer != null && Singer.Found) {
                if (string.IsNullOrEmpty(RendererSettings.renderer)) {
                    RendererSettings.renderer = Renderers.GetDefaultRenderer(Singer.SingerType);
                }
            }
            TrackNo = project.tracks.IndexOf(this);
            if (!Solo && Mute) {
                Muted = true;
            }
        }
    }

    /// <summary>One effect in an effect track's serial chain.</summary>
    public class UTrackEffect {
        public string EffectId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
    }
}
