using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using OpenUtau.App.Views;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;
using Serilog;

namespace OpenUtau.App.ViewModels {
    public partial class TrackHeaderViewModel : ViewModelBase, IActivatableViewModel {
        private TrackDoc? CurrentTrack =>
            trackId != Guid.Empty && DocManager.Inst.ProjectDoc.TryGetTrack(trackId, out var td) ? td : null;
        public int TrackNo => (CurrentTrack?.TrackNo ?? 0) + 1;
        [Reactive] public partial string TrackName { get; set; } = string.Empty;
        [Reactive] public partial SolidColorBrush TrackAccentColor { get; set; } = ThemeManager.GetTrackColor("Blue").AccentColor;
        [Reactive] public partial TrackColor TrackColor { get; set; } = ThemeManager.GetTrackColor("Blue");
        [Reactive] public partial double Volume { get; set; }
        [Reactive] public partial double Pan { get; set; }
        [Reactive] public partial bool Mute { get; set; }
        [Reactive] public partial bool Muted { get; set; }
        [Reactive] public partial bool Solo { get; set; }
        [Reactive] public partial bool IsSelected { get; set; }
        [Reactive] public partial bool MixFxEnabled { get; set; }
        [Reactive] public partial IBrush HeaderBorderBrush { get; set; } = ThemeManager.NeutralAccentBrushSemi;
        public UInstrument? Instrument => CurrentTrack != null && !string.IsNullOrWhiteSpace(CurrentTrack.InstrumentId)
            ? InstrumentManager.Inst.Get(CurrentTrack.InstrumentId)
            : null;
        public bool HasInstrument => Instrument != null;
        public string InstrumentName => Instrument?.Name ?? string.Empty;
        public string InstrumentSourceLabel => Instrument?.HeaderSourceLabel ?? string.Empty;
        public string InstrumentFlagsSummary => string.IsNullOrWhiteSpace(CurrentTrack?.InstrumentFlags)
            ? "Flags: default"
            : "Flags: " + CurrentTrack!.InstrumentFlags;
        public string InstrumentDisplay {
            get {
                var inst = Instrument;
                if (inst == null) {
                    return "Select instrument...";
                }
                if (inst.SourceType == InstrumentSourceType.SoundFont && !string.IsNullOrWhiteSpace(CurrentTrack?.InstrumentPreset)) {
                    var (bank, patch) = SoundFontBundleInspector.ParsePreset(CurrentTrack!.InstrumentPreset);
                    var presets = SoundFontBundleInspector.ListPresets(inst.Path);
                    var match = presets.FirstOrDefault(p => p.Bank == bank && p.Patch == patch);
                    return $"{inst.Name} · {match?.Name ?? $"{bank}:{patch}"}";
                }
                return $"{inst.Name} · {inst.SourceTypeLabel}";
            }
        }
        public bool IsSoundFont => Instrument?.SourceType == InstrumentSourceType.SoundFont;
        public ReactiveCommand<UInstrument, RxVoid> SelectInstrumentCommand { get; }

        public ViewModelActivator Activator { get; }

        private readonly Guid trackId;

        // Parameterless constructor for Avalonia preview only.
        public TrackHeaderViewModel() {
            SelectInstrumentCommand = ReactiveCommand.Create<UInstrument>(_ => { });
            Activator = new ViewModelActivator();
            trackId = Guid.Empty;
            this.WhenAnyValue(x => x.IsSelected)
                .Subscribe(_ => RefreshSelectionStyle());
            RefreshSelectionStyle();
        }

        public TrackHeaderViewModel(Guid trackId) {
            this.trackId = trackId;
            SelectInstrumentCommand = ReactiveCommand.Create<UInstrument>(instrument => {
                if (instrument == null || !instrument.IsPlayable) {
                    return;
                }
                var td = CurrentTrack;
                if (td == null || td.InstrumentId == instrument.Id) {
                    return;
                }
                RunMixCommand(new SetTrackInstrumentCommand(trackId, instrument.Id), "command.track.instrument");
                this.RaisePropertyChanged(nameof(Instrument));
                this.RaisePropertyChanged(nameof(HasInstrument));
                this.RaisePropertyChanged(nameof(InstrumentName));
                this.RaisePropertyChanged(nameof(InstrumentSourceLabel));
                this.RaisePropertyChanged(nameof(InstrumentFlagsSummary));
                this.RaisePropertyChanged(nameof(InstrumentDisplay));
                this.RaisePropertyChanged(nameof(IsSoundFont));
            });
            Activator = new ViewModelActivator();

            var initial = CurrentTrack;
            if (initial != null) {
                TrackName = initial.TrackName;
                TrackAccentColor = ThemeManager.GetTrackColor(initial.TrackColor).AccentColor;
                TrackColor = Preferences.Default.UseTrackColor
                    ? ThemeManager.GetTrackColor(initial.TrackColor)
                    : ThemeManager.GetTrackColor("Blue");
                Volume = initial.Volume;
                Pan = initial.Pan;
                Mute = initial.Mute;
                Muted = initial.Muted;
                Solo = initial.Solo;
                MixFxEnabled = initial.MixFx?.Enabled ?? false;
            }
            // Volume and pan are bound to the faders: a change made there is an edit, and a change
            // that only follows the document (after undo, for example) finds nothing to record.
            // Mute, Solo and Muted only follow the document; the methods below edit it.
            this.WhenAnyValue(x => x.Volume)
                .Subscribe(volume => {
                    var td = CurrentTrack;
                    if (td == null) {
                        return;
                    }
                    RunMixCommand(new SetTrackVolumeCommand(trackId, volume), "command.track.volume");
                    DocManager.Inst.ExecuteCmd(new VolumeChangeNotification(td.TrackNo, Muted ? -24 : volume));
                });
            this.WhenAnyValue(x => x.Pan)
                .Subscribe(pan => {
                    var td = CurrentTrack;
                    if (td == null) {
                        return;
                    }
                    RunMixCommand(new SetTrackPanCommand(trackId, pan), "command.track.pan");
                    DocManager.Inst.ExecuteCmd(new PanChangeNotification(td.TrackNo, pan));
                });
            this.WhenAnyValue(x => x.Muted)
                .Subscribe(muted => {
                    var td = CurrentTrack;
                    if (td == null) {
                        return;
                    }
                    DocManager.Inst.ExecuteCmd(new VolumeChangeNotification(td.TrackNo, muted ? -24 : Volume));
                });
            this.WhenAnyValue(x => x.MixFxEnabled)
                .Skip(1)
                .Subscribe(enabled => {
                    var mixFx = CurrentTrack?.MixFx;
                    var next = mixFx != null
                        ? (mixFx.Enabled == enabled ? mixFx : mixFx with { Enabled = enabled })
                        : (enabled ? MixFxDoc.CreateDefault(enabled: true) : null);
                    RunMixCommand(new SetTrackMixFxCommand(trackId, next), "command.track.mixfx");
                });
            this.WhenAnyValue(x => x.IsSelected)
                .Subscribe(_ => RefreshSelectionStyle());

            RefreshSelectionStyle();
        }

        public void RefreshSelectionStyle() {
            HeaderBorderBrush = IsSelected
                ? TrackAccentColor
                : ThemeManager.NeutralAccentBrushSemi;
        }

        public void ToggleSolo() {
            var td = CurrentTrack;
            if (td != null) {
                MessageBus.Current.SendMessage(new TracksSoloEvent(td.TrackNo, !td.Solo, false));
            }
        }

        public void SoloAdditionally() {
            var td = CurrentTrack;
            if (td != null) {
                MessageBus.Current.SendMessage(new TracksSoloEvent(td.TrackNo, !td.Solo, true));
            }
        }

        public void UnsoloAll() {
            MessageBus.Current.SendMessage(new TracksSoloEvent(-1, false, false));
        }

        public void ToggleMute() {
            var td = CurrentTrack;
            if (td != null) {
                SetMutes(_ => null, !td.Mute);
            }
        }

        public void MuteOnly() {
            SetMutes(_ => false, true);
        }

        public void MuteAllOthers() {
            SetMutes(_ => true, false);
        }

        public void UnmuteAll() {
            SetMutes(_ => false, null);
        }

        /// <summary>One undo step: <paramref name="others"/> for the other tracks (null keeps theirs), <paramref name="self"/> for this one.</summary>
        private void SetMutes(Func<TrackDoc, bool?> others, bool? self) {
            var mutes = new Dictionary<Guid, bool>();
            foreach (var t in DocManager.Inst.ProjectDoc.Tracks) {
                if ((t.Id == trackId ? self : others(t)) is bool mute) {
                    mutes[t.Id] = mute;
                }
            }
            RunMixCommand(new SetTracksMuteSoloCommand(mutes, null), "command.track.mute");
        }

        /// <summary>
        /// Runs a mixer command as one undo step, or as part of the step of an open gesture such as a
        /// fader drag. Does nothing when the document already holds what it sets, so following the
        /// document never records a step.
        /// </summary>
        public static void RunMixCommand(TrackMixCommand command, string nameKey) {
            var doc = DocManager.Inst.ProjectDoc;
            if (ReferenceEquals(command.Reduce(doc), doc)) {
                return;
            }
            if (DocManager.Inst.HasOpenUndoGroup) {
                DocManager.Inst.ExecuteCmd(command);
                return;
            }
            DocManager.Inst.StartUndoGroup(nameKey);
            DocManager.Inst.ExecuteCmd(command);
            DocManager.Inst.EndUndoGroup();
        }

        private bool faderGestureOpen;

        /// <summary>A fader drag starts: every value it sets until <see cref="EndFaderGesture"/> is one undo step.</summary>
        public void BeginFaderGesture(string nameKey) {
            if (faderGestureOpen || DocManager.Inst.HasOpenUndoGroup) {
                return;
            }
            DocManager.Inst.StartUndoGroup(nameKey);
            faderGestureOpen = true;
        }

        public void EndFaderGesture() {
            if (!faderGestureOpen) {
                return;
            }
            faderGestureOpen = false;
            DocManager.Inst.EndUndoGroup();
        }

        /// <summary>Follows the document's mute state, which is derived from every track's Mute and Solo.</summary>
        public void JudgeMuted() {
            var td = CurrentTrack;
            if (td != null) {
                Mute = td.Mute;
                Solo = td.Solo;
                Muted = td.Muted;
            }
        }

        public void ManuallyRaise() {
            var td = CurrentTrack;
            if (td == null) {
                return;
            }
            TrackName = td.TrackName;
            TrackAccentColor = ThemeManager.GetTrackColor(td.TrackColor).AccentColor;
            TrackColor = Preferences.Default.UseTrackColor
                ? ThemeManager.GetTrackColor(td.TrackColor)
                : ThemeManager.GetTrackColor("Blue");
            RefreshSelectionStyle();
            this.RaisePropertyChanged(nameof(TrackNo));
            this.RaisePropertyChanged(nameof(TrackName));
            this.RaisePropertyChanged(nameof(TrackAccentColor));
            this.RaisePropertyChanged(nameof(TrackColor));
            Mute = td.Mute;
            Solo = td.Solo;
            Muted = td.Muted;
            MixFxEnabled = td.MixFx?.Enabled ?? false;
            this.RaisePropertyChanged(nameof(Instrument));
            this.RaisePropertyChanged(nameof(HasInstrument));
            this.RaisePropertyChanged(nameof(InstrumentName));
            this.RaisePropertyChanged(nameof(InstrumentSourceLabel));
            this.RaisePropertyChanged(nameof(InstrumentFlagsSummary));
            this.RaisePropertyChanged(nameof(InstrumentDisplay));
            this.RaisePropertyChanged(nameof(IsSoundFont));
            if (!faderGestureOpen) {
                Volume = td.Volume;
                Pan = td.Pan;
            }
        }

        public void Remove() {
            if (CurrentTrack == null) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.track.delete");
            DocManager.Inst.ExecuteCmd(new RemoveTrackCommand(trackId));
            DocManager.Inst.EndUndoGroup();
        }

        public void MoveUp() {
            var td = CurrentTrack;
            var tracks = DocManager.Inst.ProjectDoc.Tracks;
            if (td == null || tracks.Length == 0 || td.Id == tracks[0].Id) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.track.order");
            DocManager.Inst.ExecuteCmd(new MoveTrackCommand(trackId, td.TrackNo, true));
            DocManager.Inst.EndUndoGroup();
        }

        public void MoveDown() {
            var td = CurrentTrack;
            var tracks = DocManager.Inst.ProjectDoc.Tracks;
            if (td == null || tracks.Length == 0 || td.Id == tracks[^1].Id) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.track.order");
            DocManager.Inst.ExecuteCmd(new MoveTrackCommand(trackId, td.TrackNo, false));
            DocManager.Inst.EndUndoGroup();
        }

        public void Rename() {
            var td = CurrentTrack;
            if (td == null) {
                return;
            }
            var dialog = new TypeInDialog();
            dialog.Title = ThemeManager.GetString("tracks.rename");
            dialog.SetText(td.TrackName);
            dialog.onFinish = name => {
                var current = CurrentTrack;
                if (current != null && !string.IsNullOrWhiteSpace(name) && name != current.TrackName) {
                    DocManager.Inst.StartUndoGroup("command.track.setting");
                    this.TrackName = name;
                    DocManager.Inst.ExecuteCmd(new RenameTrackCommand(trackId, name));
                    DocManager.Inst.EndUndoGroup();
                }
            };
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow != null) {
                dialog.ShowDialog(desktop.MainWindow);
            }
        }

        public async void SelectTrackColor() {
            if (CurrentTrack == null) {
                return;
            }
            var dialog = new TrackColorDialog();
            dialog.DataContext = new TrackColorViewModel(trackId);

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow != null) {
                await dialog.ShowDialog(desktop.MainWindow);
                var td = CurrentTrack;
                if (td != null) {
                    TrackAccentColor = ThemeManager.GetTrackColor(td.TrackColor).AccentColor;
                    TrackColor = Preferences.Default.UseTrackColor
                        ? ThemeManager.GetTrackColor(td.TrackColor)
                        : ThemeManager.GetTrackColor("Blue");
                    RefreshSelectionStyle();
                }
            }
        }

        public void Duplicate() {
            var doc = DocManager.Inst.ProjectDoc;
            var td = CurrentTrack;
            if (td == null) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.track.duplicate");
            int targetTrackNo = td.TrackNo + 1;
            var newTrack = CloneTrackDocForDuplicate(td, targetTrackNo);
            DocManager.Inst.ExecuteCmd(new AddTrackCommand(newTrack, targetTrackNo));
            foreach (var part in doc.Parts) {
                if (part.TrackNo != td.TrackNo) {
                    continue;
                }
                if (part is Core.Doc.VoicePartDoc vp) {
                    var clonedNotes = System.Collections.Immutable.ImmutableArray.CreateBuilder<Core.Doc.NoteDoc>(vp.Notes.Length);
                    for (int i = 0; i < vp.Notes.Length; i++) {
                        clonedNotes.Add(vp.Notes[i] with { Id = Guid.NewGuid() });
                    }
                    var clonedPart = vp with {
                        Id = Guid.NewGuid(),
                        TrackNo = targetTrackNo,
                        Notes = clonedNotes.MoveToImmutable(),
                    };
                    DocManager.Inst.ExecuteCmd(new AddPartCommand(clonedPart));
                } else if (part is Core.Doc.WavePartDoc wp) {
                    var clonedPart = wp with {
                        Id = Guid.NewGuid(),
                        TrackNo = targetTrackNo,
                    };
                    DocManager.Inst.ExecuteCmd(new AddPartCommand(clonedPart));
                    // Reuse or trigger wave data loading for the cloned wave part.
                    if (Core.Execution.AppSession.Current.WaveParts.TryGet(wp.Id, out var existingWave) && existingWave != null) {
                        Core.Execution.AppSession.Current.WaveParts.Publish(new Core.Audio.WavePartData(
                            clonedPart.Id, existingWave.Key, existingWave.SampleRate, existingWave.Channels,
                            existingWave.Samples, existingWave.Peaks, existingWave.Missing));
                    }
                }
            }
            DocManager.Inst.EndUndoGroup();
        }

        public void DuplicateSettings() {
            var td = CurrentTrack;
            if (td == null) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.track.duplicate");
            int targetTrackNo = td.TrackNo + 1;
            DocManager.Inst.ExecuteCmd(new AddTrackCommand(CloneTrackDocForDuplicate(td, targetTrackNo), targetTrackNo));
            DocManager.Inst.EndUndoGroup();
        }

        private static Core.Doc.TrackDoc CloneTrackDocForDuplicate(Core.Doc.TrackDoc source, int targetTrackNo) {
            return source with {
                Id = Guid.NewGuid(),
                TrackNo = targetTrackNo,
                TrackName = source.TrackName + "_copy",
                Solo = false,
            };
        }

        public void OpenInstrumentFlagsDialog() {
            if (CurrentTrack == null) {
                return;
            }
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow != null) {
                var dialog = new TypeInDialog();
                dialog.Title = "Instrument flags";
                dialog.SetPrompt("UTAU-style flags, e.g. g-20 B35 A120");
                dialog.SetText(CurrentTrack.InstrumentFlags ?? string.Empty);
                dialog.onFinish = flags => {
                    var td = CurrentTrack;
                    if (td != null && (td.InstrumentFlags ?? string.Empty) != flags) {
                        RunMixCommand(new SetTrackInstrumentFlagsCommand(trackId, flags), "command.track.instrument");
                        this.RaisePropertyChanged(nameof(InstrumentFlagsSummary));
                    }
                };
                dialog.ShowDialog(desktop.MainWindow);
            }
        }

        public void OpenInstrumentPresetDialog() {
            var track = CurrentTrack;
            var instrument = Instrument;
            if (track == null || instrument == null || instrument.SourceType != InstrumentSourceType.SoundFont) {
                return;
            }
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow != null) {
                var presets = SoundFontBundleInspector.ListPresets(instrument.Path);
                if (presets.Count == 0) {
                    DocManager.Inst.ExecuteCmd(new ToastNotification("MainWindow", "No presets in this SoundFont", "errors.failed.openfile"));
                    return;
                }
                var dialog = new InstrumentPresetDialog(instrument.Name, presets, track.InstrumentPreset);
                dialog.onFinish = preset => {
                    var td = CurrentTrack;
                    if (td != null && (td.InstrumentPreset ?? string.Empty) != preset) {
                        RunMixCommand(new SetTrackInstrumentPresetCommand(trackId, preset), "command.track.instrument");
                        this.RaisePropertyChanged(nameof(InstrumentDisplay));
                    }
                };
                dialog.ShowDialog(desktop.MainWindow);
            }
        }

        public void OpenMixFxDialog() {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow != null) {
                if (DocManager.Inst.ProjectDoc.TryGetTrack(trackId, out _)) {
                    MixFxDialog.Open(desktop.MainWindow, trackId);
                }
            }
        }
    }
}
