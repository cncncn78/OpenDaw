using System;
using System.Collections.Generic;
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
        /// <summary>Native VST3/VST2 parameters of the selected instrument (empty for built-in/SF2).</summary>
        public ObservableCollection<InstrumentParameterViewModel> Parameters { get; } = new ObservableCollection<InstrumentParameterViewModel>();
        public bool HasParameters => Parameters.Count > 0;
        [Reactive] public partial string ParameterStatus { get; set; } = string.Empty;

        /// <summary>VST3/VST2 plug-in state/preset stored in the project (UTrack.InstrumentState).</summary>
        [Reactive] public partial bool IsPresetHost { get; private set; }
        [Reactive] public partial bool HasInstrumentState { get; private set; }
        [Reactive] public partial string InstrumentStateInfo { get; private set; } = string.Empty;
        private string pendingState = string.Empty;

        /// <summary>SoundFont presets (bank:patch) for the selected SF2 instrument.</summary>
        public ObservableCollection<SoundFontPresetInfo> Presets { get; } = new ObservableCollection<SoundFontPresetInfo>();
        public bool IsSoundFont => Instrument?.SourceType == InstrumentSourceType.SoundFont;
        public bool HasPresets => Presets.Count > 0;
        [Reactive] public partial SoundFontPresetInfo? SelectedPreset { get; set; }

        /// <summary>Installed Instrument X expansions. Instrument X keeps its own project
        /// state inside the plug-in and does not play host MIDI; the chosen expansion is
        /// stored in UTrack.InstrumentPreset and applied to the state before rendering.</summary>
        public ObservableCollection<string> InstrumentXExpansions { get; } = new ObservableCollection<string>();
        public bool IsInstrumentX => Instrument != null && OpenUtau.Core.Instruments.InstrumentXSupport.IsInstrumentX(Instrument);
        public bool HasInstrumentXExpansions => InstrumentXExpansions.Count > 0;
        [Reactive] public partial string? SelectedInstrumentXPreset { get; set; }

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
            ? (Instrument.IsSystemDetected
                ? $"Auto-detected on this PC · {Instrument.StatusLabel} · {Instrument.Path}"
                : $"Installed in Instruments · {Instrument.StatusLabel}")
            : Instrument.SourceType switch {
                InstrumentSourceType.VST3 => Instrument.IsSystemDetected
                    ? "VST3 instrument auto-detected on this PC · hosted in-process · uses its original system folder (not copied)"
                    : "VST3 instrument hosted in-process by OpenDaw · installed in Instruments/VST3",
                InstrumentSourceType.VST => Instrument.IsSystemDetected
                    ? "VST2 instrument auto-detected on this PC · hosted in-process · uses its original system folder (not copied)"
                    : "VST2 instrument hosted in-process by OpenDaw · installed in Instruments/VST",
                InstrumentSourceType.SoundFont => Instrument.IsSystemDetected
                    ? "SoundFont bank auto-detected on this PC · synthesized in-process · uses its original system folder (not copied)"
                    : "SoundFont bank synthesized in-process by OpenDaw · installed in Instruments/SoundFonts",
                _ => "Built-in synthesis engine · playable now",
            };
        public bool IsPlayable => Instrument.IsPlayable;
        public string DefaultFlagsHint => string.IsNullOrWhiteSpace(Instrument.DefaultFlags)
            ? "Default flags: none (all neutral)"
            : $"Default flags: {Instrument.DefaultFlags}";
        public string CurvesHint => IsExternal
            ? "For a hosted third-party instrument (VST3 / VST2 / SF2) the piano roll edits notes, VEL (drawable curve), DYN and the source's other lanes; only VEL and the DYN curve are forwarded to the source; initial tuning / SHFT is sent to VST3 only. Instrument tracks have no PITD / anchor-pitch editing; the UTAU flags below shape the Built-in synths only."
            : "Instrument tracks expose DYN and a drawable VEL curve plus VOL, ATK, DEC, GEN/GENC, BRE/BREC, LPF, NORM, MOD, SHFT/SHFC: open the part, keep Expressions visible, pick VEL or DYN in the expression selector and draw the lane. VEL is sampled at each note's onset; DYN shapes the output level. Anchor pitch points / PITD are not available on instrument tracks (vocal tracks keep them).";
        public string CurvesList =>
            "VEL  note velocity curve (sampled at note onset, 0..200)  |  DYN  dynamics / output level  |  VOL  note volume\n"
            + "ATK  attack  |  DEC  decay  |  GEN / GENC  timbre  |  BRE / BREC  breath  |  LPF  low-pass\n"
            + "MOD  extra vibrato  |  SHFT / SHFC  tone shift.  No anchor pitch / PITD on instrument tracks.";
        public string Notice => !IsPlayable
            ? "This entry cannot be played as an instrument track source (it may be an effect, a 32-bit VST2 module, or a file that failed to load). Install a 64-bit VST2/VST3 instrument or an SF2 bank, or choose a Built-in instrument."
            : Instrument.SourceType switch {
                InstrumentSourceType.VST3 =>
                    "Hosted VST3 instrument: notes, velocity (VEL / drawable VEL curve), initial tuning (tuning / SHFT) and the native parameters below are sent to the plug-in; the DYN curve is applied to its stereo output. UTAU flags are interpreted by the Built-in synths only. Anchor pitch / PITD is not available on instrument tracks.",
                InstrumentSourceType.VST =>
                    "Hosted VST2 instrument (PluginUI.Host): notes, velocity (VEL / drawable VEL curve) and the native parameters below are sent as MIDI/parameter changes; the DYN curve is applied to its stereo output. VST2 has no per-note tuning or pitch curve; anchor pitch / PITD is not available on instrument tracks and UTAU flags affect only the Built-in synths.",
                InstrumentSourceType.SoundFont =>
                    "Hosted SoundFont bank (MeltySynth): bank 0 / program 0 is synthesized in-process from the .sf2; notes, velocity (VEL / drawable VEL curve) and the DYN curve are applied. Bank/patch preset selection, notes, VEL/DYN are applied to SF2; anchor pitch / PITD and UTAU flags are not applied and instrument tracks do not expose anchor pitch / PITD.",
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
            originalInstrumentId = track.InstrumentId ?? string.Empty;
            originalPreset = track.InstrumentPreset ?? string.Empty;
            pendingState = track.InstrumentState ?? string.Empty;
            storedInstrumentParams = track.InstrumentParams == null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(track.InstrumentParams);
            Instrument = Instruments.FirstOrDefault(i => i.Id == current.Id) ?? current;
            this.WhenAnyValue(x => x.Instrument).Subscribe(instrument => {
                if (instrument != null) {
                    RaiseInstrumentProperties();
                    if (!initializing) {
                        // A different instrument brings different native parameters,
                        // SoundFont presets and a different VST state/preset.
                        pendingState = string.Empty;
                        LoadInstrumentParameters();
                        LoadPresets();
                        UpdateInstrumentStateInfo();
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
            LoadInstrumentParameters();
            LoadPresets();
            UpdateInstrumentStateInfo();
        }

        private void UpdateInstrumentStateInfo() {
            InstrumentStateInfo = OpenUtau.Core.Instruments.InstrumentPresetService.StateSummary(pendingState);
            IsPresetHost = OpenUtau.Core.Instruments.InstrumentPresetService.SupportsState(Instrument);
            HasInstrumentState = !string.IsNullOrWhiteSpace(pendingState);
        }

        /// <summary>Loads a .vstpreset / .fxp / .fxb into the pending track state (applied on OK).</summary>
        public bool LoadPresetFile(string file, out string error) {
            if (!OpenUtau.Core.Instruments.InstrumentPresetService.TryLoadPreset(Instrument, file, out var state, out error)) {
                return false;
            }
            pendingState = state;
            UpdateInstrumentStateInfo();
            return true;
        }

        public bool SavePresetFile(string file, out string error) {
            return OpenUtau.Core.Instruments.InstrumentPresetService.TrySavePreset(Instrument, pendingState, file, out error);
        }

        public void ClearPresetState() {
            pendingState = string.Empty;
            UpdateInstrumentStateInfo();
        }

        private readonly string originalPreset;

        private void LoadPresets() {
            Presets.Clear();
            SelectedPreset = null;
            InstrumentXExpansions.Clear();
            SelectedInstrumentXPreset = null;
            if (Instrument != null && Instrument.SourceType == InstrumentSourceType.VST3 && OpenUtau.Core.Instruments.InstrumentXSupport.IsInstrumentX(Instrument)) {
                foreach (var expansion in OpenUtau.Core.Instruments.InstrumentXSupport.ListInstalledExpansions()) {
                    InstrumentXExpansions.Add(expansion);
                }
                bool useStored = string.Equals(Instrument.Id, originalInstrumentId, StringComparison.Ordinal);
                if (useStored && !string.IsNullOrEmpty(originalPreset)) {
                    SelectedInstrumentXPreset = InstrumentXExpansions.FirstOrDefault(e => string.Equals(e, originalPreset, StringComparison.OrdinalIgnoreCase));
                }
                SelectedInstrumentXPreset ??= OpenUtau.Core.Instruments.InstrumentXSupport.DefaultExpansion(InstrumentXExpansions)
                    ?? InstrumentXExpansions.FirstOrDefault();
            }
            if (Instrument != null && Instrument.SourceType == InstrumentSourceType.SoundFont) {
                foreach (var preset in SoundFontBundleInspector.ListPresets(Instrument.Path)) {
                    Presets.Add(preset);
                }
                bool useStored = string.Equals(Instrument.Id, originalInstrumentId, StringComparison.Ordinal);
                if (useStored && !string.IsNullOrEmpty(originalPreset)) {
                    SelectedPreset = Presets.FirstOrDefault(p => string.Equals(p.Id, originalPreset, StringComparison.Ordinal));
                }
                SelectedPreset ??= Presets.FirstOrDefault();
            }
            this.RaisePropertyChanged(nameof(IsSoundFont));
            this.RaisePropertyChanged(nameof(HasPresets));
            this.RaisePropertyChanged(nameof(IsInstrumentX));
            this.RaisePropertyChanged(nameof(HasInstrumentXExpansions));
        }

        private readonly string originalInstrumentId;
        private readonly Dictionary<string, double> storedInstrumentParams;
        private bool parametersLoaded;

        /// <summary>
        /// Loads the selected instrument's native parameter list and fills sliders
        /// from the track's stored values (same instrument only) or plug-in defaults.
        /// VST3/VST2 enumeration instantiates the host once (cached per file stamp).
        /// </summary>
        private void LoadInstrumentParameters() {
            Parameters.Clear();
            var instrument = Instrument;
            if (instrument == null) {
                ParameterStatus = "No instrument selected.";
                parametersLoaded = false;
                this.RaisePropertyChanged(nameof(HasParameters));
                return;
            }
            var snapshot = InstrumentParameterService.Describe(instrument);
            ParameterStatus = snapshot.Status;
            bool useStored = string.Equals(instrument.Id, originalInstrumentId, StringComparison.Ordinal);
            foreach (var parameter in snapshot.Parameters) {
                double value = parameter.DefaultValue;
                if (useStored && storedInstrumentParams.TryGetValue(parameter.Id, out var stored)) {
                    value = Math.Clamp(stored, 0.0, 1.0);
                }
                Parameters.Add(new InstrumentParameterViewModel(parameter, value));
            }
            parametersLoaded = snapshot.Parameters.Count > 0;
            this.RaisePropertyChanged(nameof(HasParameters));
        }

        public void ResetParameters() {
            foreach (var parameter in Parameters) {
                parameter.Value = parameter.DefaultValue;
            }
        }

        private static bool SameParams(IReadOnlyDictionary<string, double> a, IReadOnlyDictionary<string, double>? b) {
            int count = 0;
            if (b != null) {
                foreach (var kv in b) {
                    if (!a.TryGetValue(kv.Key, out var v) || Math.Abs(v - kv.Value) > 1e-9) {
                        return false;
                    }
                    count++;
                }
            }
            return count == a.Count;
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
            this.RaisePropertyChanged(nameof(IsSoundFont));
            this.RaisePropertyChanged(nameof(HasPresets));
            this.RaisePropertyChanged(nameof(IsInstrumentX));
            this.RaisePropertyChanged(nameof(HasInstrumentXExpansions));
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

            // Native parameter values: only non-default entries are stored. When the
            // instrument changes, old parameters belong to the old plug-in and are
            // replaced (or cleared for built-in/SF2/no readable parameter list).
            Dictionary<string, double> newParams;
            bool parametersChanged;
            if (parametersLoaded) {
                newParams = new Dictionary<string, double>();
                foreach (var parameter in Parameters) {
                    if (Math.Abs(parameter.Value - parameter.DefaultValue) > 1e-9) {
                        newParams[parameter.Parameter.Id] = Math.Clamp(parameter.Value, 0.0, 1.0);
                    }
                }
                parametersChanged = instrumentChanged || !SameParams(newParams, Track.InstrumentParams);
            } else {
                newParams = instrumentChanged ? new Dictionary<string, double>() : new Dictionary<string, double>(Track.InstrumentParams ?? new Dictionary<string, double>());
                parametersChanged = instrumentChanged;
            }

            bool isInstrumentX = IsInstrumentX;
            string newPreset = IsSoundFont && SelectedPreset != null
                ? SelectedPreset.Id
                : isInstrumentX ? (SelectedInstrumentXPreset ?? string.Empty) : string.Empty;
            string oldPreset = Track.InstrumentPreset ?? string.Empty;
            bool presetChanged = instrumentChanged || ((IsSoundFont || isInstrumentX) && !string.Equals(newPreset, oldPreset, StringComparison.Ordinal));
            string newState = pendingState;
            string oldState = Track.InstrumentState ?? string.Empty;
            bool stateChanged = instrumentChanged || !string.Equals(newState, oldState, StringComparison.Ordinal);

            if (!typeChanged && !flagsChanged && !nameChanged && !colorChanged && !volumeChanged && !panChanged
                && !instrumentChanged && !parametersChanged && !presetChanged && !stateChanged) {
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
                    DocManager.Inst.ExecuteCmd(new TrackChangeInstrumentCommand(project, Track, Instrument!.Id, newParams, null, newPreset, newState));
                } else {
                    if (parametersChanged) {
                        DocManager.Inst.ExecuteCmd(new TrackChangeInstrumentParamsCommand(project, Track, newParams));
                    }
                    if (presetChanged) {
                        DocManager.Inst.ExecuteCmd(new TrackChangeInstrumentPresetCommand(project, Track, newPreset));
                    }
                    if (stateChanged) {
                        DocManager.Inst.ExecuteCmd(new TrackChangeInstrumentStateCommand(project, Track, newState));
                    }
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
            if (typeChanged || instrumentChanged || flagsChanged || parametersChanged || presetChanged || stateChanged || nameChanged || colorChanged) {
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
