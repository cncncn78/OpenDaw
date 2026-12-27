using System;
using System.Collections.ObjectModel;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;

namespace OpenUtau.App.ViewModels {
    /// <summary>
    /// Backs the instrument properties dialog. The track's name, color, volume
    /// and pan are edited together with the instrument source and flags. Flags
    /// are edited in the same UTAU-style string the rest of OpenUtau uses for
    /// resampler flags, with a slider for each supported letter so both editing
    /// styles stay in sync.
    /// </summary>
    public partial class InstrumentSettingsViewModel : ViewModelBase {
        public UTrack Track { get; }
        public string TrackTypeLabel => ThemeManager.GetString("dialogs.trackproperties.typeInstrument");
        public ObservableCollection<TrackTypeChoice> TypeChoices { get; } = new ObservableCollection<TrackTypeChoice>();
        [Reactive] public partial TrackTypeChoice? SelectedType { get; set; }
        public ObservableCollection<ColorChoice> Colors { get; } = new ObservableCollection<ColorChoice>();
        [Reactive] public partial ColorChoice? SelectedColor { get; set; }
        [Reactive] public partial string TrackName { get; set; } = string.Empty;
        [Reactive] public partial double Volume { get; set; }
        [Reactive] public partial double Pan { get; set; }
        public ObservableCollection<UInstrument> Instruments { get; } = new ObservableCollection<UInstrument>();
        [Reactive] public partial UInstrument Instrument { get; set; }

        public string InstrumentName => Instrument.Name;
        public string InstrumentBadge => Instrument.SourceTypeLabel;
        public string InstrumentSource => Instrument.SourceTypeDisplay;
        public string InstrumentCategory => Instrument.Category;
        public string InstrumentAuthor => Instrument.Author;
        public string InstrumentMeta => $"{Instrument.SourceTypeDisplay} · {Instrument.Category} · {Instrument.Author}";
        public string InstrumentDescription => Instrument.Description;
        public bool IsVst3 => Instrument.SourceType == InstrumentSourceType.VST3;
        public bool IsExternal => Instrument.SourceType != InstrumentSourceType.Builtin;
        public string InstrumentStatus => !Instrument.IsPlayable
            ? $"Installed in Instruments · {Instrument.StatusLabel}"
            : Instrument.SourceType switch {
                InstrumentSourceType.VST3 => "VST3 instrument hosted in-process by OpenDaw · installed in Instruments/VST3",
                InstrumentSourceType.VST => "VST2 instrument hosted in-process by OpenDaw · installed in Instruments/VST",
                InstrumentSourceType.SoundFont => "SoundFont bank synthesized in-process by OpenDaw · installed in Instruments/SoundFonts",
                _ => "Built-in synthesis engine · playable now",
            };
        public bool IsPlayable => Instrument.IsPlayable;
        public string DefaultFlagsHint => string.IsNullOrWhiteSpace(Instrument.DefaultFlags)
            ? "Default flags: none (all neutral)"
            : $"Default flags: {Instrument.DefaultFlags}";
        public string CurvesHint => IsExternal
            ? "For a hosted third-party instrument (VST3 / VST2 / SF2) the piano roll still edits notes and all curve lanes, but only VEL (velocity) and the DYN curve are forwarded to the source; initial tuning is sent to VST3 only. PITD, pitch points and the UTAU flags below shape the Built-in synths only."
            : "Pitch and expression curves are edited in the piano roll exactly like a vocal track: "
                + "open the part, keep Expressions visible, use the Pitch Point tool (5) or Draw Pitch tool (Shift+1) on PITD, "
                + "and draw DYN, VOL, ATK, DEC, GEN/GENC, BRE/BREC, LPF, MOD, SHFT or VEL in the expression lanes.";
        public string CurvesList =>
            "PITD  pitch deviation (draw pitch)   ·   DYN  dynamics / volume shape   ·   VEL / VOL  note velocity and volume\n"
            + "ATK  attack   ·   DEC  decay   ·   GEN / GENC  timbre   ·   BRE / BREC  breath   ·   LPF  low-pass\n"
            + "MOD  extra vibrato   ·   SHFT / SHFC  tone shift.  Direct note pitch points work on the note block itself.";
        public string Notice => !IsPlayable
            ? "This entry cannot be played as an instrument track source (it may be an effect, a 32-bit VST2 module, or a file that failed to load). Install a 64-bit VST2/VST3 instrument or an SF2 bank, or choose a Built-in instrument."
            : Instrument.SourceType switch {
                InstrumentSourceType.VST3 =>
                    "Hosted VST3 instrument: notes, velocity (VEL) and initial tuning (tuning / SHFT) are sent to the plug-in; the DYN curve is applied to its stereo output. UTAU flags and per-note pitch curves (PITD / pitch points) are interpreted by the Built-in synths, not by third-party plug-ins.",
                InstrumentSourceType.VST =>
                    "Hosted VST2 instrument (PluginUI.Host): notes and velocity (VEL) are sent as MIDI; the DYN curve is applied to its stereo output. VST2 has no per-note tuning or pitch curve, so PITD, pitch points and UTAU flags affect only the Built-in synths.",
                InstrumentSourceType.SoundFont =>
                    "Hosted SoundFont bank (MeltySynth): bank 0 / program 0 is synthesized in-process from the .sf2; notes, velocity (VEL) and the DYN curve are applied. Preset selection, PITD, pitch points and UTAU flags are not applied to SF2 in this version.",
                _ => string.Empty,
            };

        [Reactive] public partial string FlagsText { get; set; } = string.Empty;
        [Reactive] public partial float G { get; set; }
        [Reactive] public partial float B { get; set; }
        [Reactive] public partial float H { get; set; }
        [Reactive] public partial float A { get; set; } = 100f;
        [Reactive] public partial float D { get; set; }
        [Reactive] public partial float S { get; set; } = 100f;
        [Reactive] public partial float R { get; set; } = 100f;
        [Reactive] public partial float V { get; set; }
        [Reactive] public partial float P { get; set; } = 86f;

        private InstrumentFlagValues values;
        private bool syncing;
        private bool initializing = true;

        public InstrumentSettingsViewModel(UTrack track) {
            Track = track;
            TrackName = track.TrackName;
            Volume = track.Volume;
            Pan = track.Pan;
            // Vocal and Instrument can be swapped in place; notes and both sides'
            // settings stay on the track so switching back restores the other setup.
            TypeChoices.Add(new TrackTypeChoice(UTrackType.Vocal, ThemeManager.GetString("dialogs.trackproperties.typeVocal")));
            TypeChoices.Add(new TrackTypeChoice(UTrackType.Instrument, ThemeManager.GetString("dialogs.trackproperties.typeInstrument")));
            SelectedType = TypeChoices.FirstOrDefault(c => c.Type == track.TrackType);
            foreach (var color in ThemeManager.TrackColors) {
                Colors.Add(new ColorChoice(color));
            }
            SelectedColor = Colors.FirstOrDefault(c => c.Name == track.TrackColor)
                ?? Colors.FirstOrDefault(c => c.Name == "Blue")
                ?? Colors.FirstOrDefault();

            var current = InstrumentManager.Inst.GetOrDefault(track.InstrumentId);
            foreach (var instrument in InstrumentManager.Inst.Instruments) {
                if (instrument.IsPlayable || instrument.Id == current.Id) {
                    Instruments.Add(instrument);
                }
            }
            if (!Instruments.Any(i => i.Id == current.Id)) {
                Instruments.Insert(0, current);
            }
            Instrument = Instruments.FirstOrDefault(i => i.Id == current.Id) ?? current;
            this.WhenAnyValue(x => x.Instrument).Subscribe(instrument => {
                if (instrument != null) {
                    RaiseInstrumentProperties();
                    if (!initializing && instrument.IsPlayable != current.IsPlayable) {
                        // nothing else to refresh; flags stay as typed
                    }
                }
            });

            values = InstrumentFlags.Parse(track.InstrumentFlags);
            G = values.Gender;
            B = values.Breath;
            H = values.Lowpass;
            A = values.Attack;
            D = values.Decay;
            S = values.Sustain;
            R = values.Release;
            V = values.Vibrato;
            P = values.Normalize;
            FlagsText = track.InstrumentFlags ?? string.Empty;

            this.WhenAnyValue(x => x.FlagsText).Subscribe(_ => OnFlagsTextChanged());
            this.WhenAnyValue(x => x.G).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.B).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.H).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.A).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.D).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.S).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.R).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.V).Subscribe(_ => OnSliderChanged());
            this.WhenAnyValue(x => x.P).Subscribe(_ => OnSliderChanged());
            initializing = false;
        }

        void RaiseInstrumentProperties() {
            this.RaisePropertyChanged(nameof(InstrumentName));
            this.RaisePropertyChanged(nameof(InstrumentBadge));
            this.RaisePropertyChanged(nameof(InstrumentSource));
            this.RaisePropertyChanged(nameof(InstrumentCategory));
            this.RaisePropertyChanged(nameof(InstrumentAuthor));
            this.RaisePropertyChanged(nameof(InstrumentMeta));
            this.RaisePropertyChanged(nameof(InstrumentDescription));
            this.RaisePropertyChanged(nameof(IsVst3));
            this.RaisePropertyChanged(nameof(IsExternal));
            this.RaisePropertyChanged(nameof(InstrumentStatus));
            this.RaisePropertyChanged(nameof(IsPlayable));
            this.RaisePropertyChanged(nameof(DefaultFlagsHint));
            this.RaisePropertyChanged(nameof(CurvesHint));
            this.RaisePropertyChanged(nameof(CurvesList));
            this.RaisePropertyChanged(nameof(Notice));
        }

        private void OnFlagsTextChanged() {
            if (syncing || initializing) {
                return;
            }
            syncing = true;
            values = InstrumentFlags.Parse(FlagsText);
            G = values.Gender;
            B = values.Breath;
            H = values.Lowpass;
            A = values.Attack;
            D = values.Decay;
            S = values.Sustain;
            R = values.Release;
            V = values.Vibrato;
            P = values.Normalize;
            syncing = false;
        }

        private void OnSliderChanged() {
            if (syncing || initializing) {
                return;
            }
            values.Gender = G;
            values.Breath = B;
            values.Lowpass = H;
            values.Attack = A;
            values.Decay = D;
            values.Sustain = S;
            values.Release = R;
            values.Vibrato = V;
            values.Normalize = P;
            syncing = true;
            FlagsText = InstrumentFlags.Format(values);
            syncing = false;
        }

        public void ResetFlags() {
            syncing = true;
            values = new InstrumentFlagValues();
            G = values.Gender;
            B = values.Breath;
            H = values.Lowpass;
            A = values.Attack;
            D = values.Decay;
            S = values.Sustain;
            R = values.Release;
            V = values.Vibrato;
            P = values.Normalize;
            FlagsText = string.Empty;
            syncing = false;
        }

        /// <summary>
        /// Commits track properties, the instrument source and the flag string
        /// to the track with one undo group.
        /// </summary>
        public void Apply() {
            var project = DocManager.Inst.Project;
            var flags = (FlagsText ?? string.Empty).Trim();
            bool flagsChanged = flags != (Track.InstrumentFlags ?? string.Empty);
            string newName = (TrackName ?? string.Empty).Trim();
            bool nameChanged = newName.Length > 0 && newName != Track.TrackName;
            bool colorChanged = SelectedColor != null && SelectedColor.Name != Track.TrackColor;
            bool volumeChanged = Math.Abs(Volume - Track.Volume) > 1e-6;
            bool panChanged = Math.Abs(Pan - Track.Pan) > 1e-6;
            bool instrumentChanged = Instrument != null && Instrument.IsPlayable &&
                Instrument.Id != Track.InstrumentId;
            UTrackType targetType = SelectedType?.Type ?? Track.TrackType;
            bool typeChanged = targetType != Track.TrackType
                && (targetType == UTrackType.Vocal || targetType == UTrackType.Instrument)
                && Track.TrackType != UTrackType.Audio;

            if (!typeChanged && !flagsChanged && !nameChanged && !colorChanged && !volumeChanged && !panChanged && !instrumentChanged) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.track.setting");
            try {
                if (typeChanged) {
                    DocManager.Inst.ExecuteCmd(new TrackChangeTypeCommand(project, Track, targetType));
                }
                if (nameChanged) {
                    DocManager.Inst.ExecuteCmd(new RenameTrackCommand(project, Track, newName));
                }
                if (colorChanged) {
                    DocManager.Inst.ExecuteCmd(new ChangeTrackColorCommand(project, Track, SelectedColor!.Name));
                }
                if (instrumentChanged) {
                    DocManager.Inst.ExecuteCmd(new TrackChangeInstrumentCommand(project, Track, Instrument!.Id));
                }
                if (flagsChanged) {
                    DocManager.Inst.ExecuteCmd(new TrackChangeInstrumentFlagsCommand(project, Track, flags));
                }
                if (volumeChanged) {
                    Track.Volume = Volume;
                    DocManager.Inst.ExecuteCmd(new VolumeChangeNotification(Track.TrackNo, Track.Muted ? -24 : Volume));
                }
                if (panChanged) {
                    Track.Pan = Pan;
                    DocManager.Inst.ExecuteCmd(new PanChangeNotification(Track.TrackNo, Pan));
                }
            } finally {
                DocManager.Inst.EndUndoGroup();
            }
            MessageBus.Current.SendMessage(new TracksRefreshEvent());
            if (typeChanged) {
                MessageBus.Current.SendMessage(new PianorollRefreshEvent("Part"));
            }
            if (typeChanged || instrumentChanged || flagsChanged || nameChanged || colorChanged) {
                DocManager.Inst.ExecuteCmd(new PreRenderNotification());
            }
        }

        public void OpenInstrumentsFolder() {
            var folder = PathManager.Inst.InstrumentsPath;
            System.IO.Directory.CreateDirectory(folder);
            OS.OpenFolder(folder);
        }
    }
}
