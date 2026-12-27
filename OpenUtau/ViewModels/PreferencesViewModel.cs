using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;
using OpenUtau.Audio;
using OpenUtau.Core;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Concurrency;
using ReactiveUI.SourceGenerators;
using Serilog;

namespace OpenUtau.App.ViewModels {
    public partial class PreferencesViewModel : ViewModelBase {
        // General
        private CultureInfo? language;

        public List<CultureInfo>? Languages { get; }
        public CultureInfo? Language {
            get => language;
            set => this.RaiseAndSetIfChanged(ref language, value);
        }

        // Playback
        private List<AudioOutputDevice>? audioOutputDevices;
        private AudioOutputDevice? audioOutputDevice;

        public List<AudioOutputDevice>? AudioOutputDevices {
            get => audioOutputDevices;
            set => this.RaiseAndSetIfChanged(ref audioOutputDevices, value);
        }
        public AudioOutputDevice? AudioOutputDevice {
            get => audioOutputDevice;
            set => this.RaiseAndSetIfChanged(ref audioOutputDevice, value);
        }
        [Reactive] public partial bool UseSystemDefaultDevice { get; set; }
        [Reactive] public partial int LockStartTime { get; set; }
        [Reactive] public partial int PlaybackAutoScroll { get; set; }
        [Reactive] public partial double PlayPosMarkerMargin { get; set; }
        [Reactive] public partial int MetronomeVolume { get; set; }
        [Reactive] public partial int MetronomeHighFrequency { get; set; }
        [Reactive] public partial int MetronomeLowFrequency { get; set; }

        [Reactive] public partial bool ClearCacheOnQuit { get; set; }

        // Appearance
        [Reactive] public partial string ThemeName { get; set; }

        [Reactive] public partial double UiScale { get; set; }
        [Reactive] public partial string UiFontPath { get; set; }
        [Reactive] public partial string UiFontFamily { get; set; }
        [Reactive] public partial bool UseUiFontForNotes { get; set; }
        public List<string>  UiFontFamilies { get; private set; } = new();
        [Reactive] public partial int DegreeStyle { get; set; }
        [Reactive] public partial bool UseTrackColor { get; set; }
        [Reactive] public partial bool ShowGhostNotes { get; set; }
        [Reactive] public partial bool NoteHoverGlow { get; set; }
        [Reactive] public partial bool ReduceAnimations { get; set; }
        [Reactive] public partial bool ShowPlaybackNoteHighlight { get; set; }
        [Reactive] public partial bool ShowPlaybackNoteBounce { get; set; }
        [Reactive] public partial bool DetachPianoRoll { get; set; }
        public bool ThemeEditable => themeEditable.Value;
        public List<string> ThemeItems => ThemeManager.GetAvailableThemes();
        public bool IsThemeEditorOpen => Views.ThemeEditorWindow.IsOpen;

        // Advanced
        [Reactive] public partial bool RememberMid { get; set; }
        [Reactive] public partial bool Wayland { get; set; }
        public bool CanWayland { get; set; }

        private readonly ObservableAsPropertyHelper<bool> themeEditable;

        // WhenAnyValue emits the current value immediately on subscribe, not just on
        // change. For preferences that just need to persist changes to disk, that
        // means every subscription below would call Preferences.Save() once during
        // construction with the value that was just loaded from disk - Skip(1) drops
        // that redundant initial emission and keeps only real changes.
        void PersistOn<T>(IObservable<T> source, Action<T> assign) where T : notnull {
            source.Skip(1).Subscribe(v => {
                assign(v);
                Preferences.Save();
            });
        }

        public PreferencesViewModel() {
            var audioOutput = PlaybackManager.Inst.AudioOutput;
            if (audioOutput != null) {
                AudioOutputDevices = audioOutput.GetOutputDevices();
                int deviceNumber = audioOutput.DeviceNumber;
                var device = AudioOutputDevices.FirstOrDefault(d => d.deviceNumber == deviceNumber);
                if (device != null) {
                    AudioOutputDevice = device;
                }
            }
            UseSystemDefaultDevice = Preferences.Default.UseSystemDefaultAudioDevice;
            PlaybackAutoScroll = Preferences.Default.PlaybackAutoScroll;
            PlayPosMarkerMargin = Preferences.Default.PlayPosMarkerMargin;
            MetronomeVolume = Preferences.Default.MetronomeVolume;
            MetronomeHighFrequency = Preferences.Default.MetronomeHighFrequency;
            MetronomeLowFrequency = Preferences.Default.MetronomeLowFrequency;
            LockStartTime = Preferences.Default.LockStartTime;
            Languages = App.GetLanguages().Keys
                .Select(lang => CultureInfo.GetCultureInfo(lang))
                .ToList();
            Language = string.IsNullOrEmpty(Preferences.Default.Language)
                ? null
                : CultureInfo.GetCultureInfo(Preferences.Default.Language);
            ThemeName = Preferences.Default.ThemeName;
            UiScale = Preferences.Default.UiScale;
            UiFontPath = Preferences.Default.UiFontPath;
            UiFontFamily = Preferences.Default.UiFontFamily;
            UseUiFontForNotes = Preferences.Default.UseUiFontForNotes;
            RefreshUiFontFamilies();
            DegreeStyle = Preferences.Default.DegreeStyle;
            UseTrackColor = Preferences.Default.UseTrackColor;
            ShowGhostNotes = Preferences.Default.ShowGhostNotes;
            NoteHoverGlow = Preferences.Default.NoteHoverGlow;
            ReduceAnimations = Preferences.Default.ReduceAnimations;
            ShowPlaybackNoteHighlight = Preferences.Default.ShowPlaybackNoteHighlight;
            ShowPlaybackNoteBounce = Preferences.Default.ShowPlaybackNoteBounce;
            DetachPianoRoll = Preferences.Default.DetachPianoRoll;
            RememberMid = Preferences.Default.RememberMid;
            ClearCacheOnQuit = Preferences.Default.ClearCacheOnQuit;
            Wayland = Preferences.Default.UseWayland;
            CanWayland = Preferences.CheckForWayland();

            MessageBus.Current.Listen<ThemeEditorStateChangedEvent>()
                .Subscribe(_ => this.RaisePropertyChanged(nameof(IsThemeEditorOpen)));

            // Derived UI-only state: these should reflect the loaded value right
            // away, so unlike the persistence subscriptions below they are not
            // Skip(1)'d, and ToProperty raises change notifications for us instead
            // of relying on a manual RaisePropertyChanged call in an unrelated
            // subscription.
            this.WhenAnyValue(vm => vm.ThemeName)
                .Select(themeName => themeName != "Light" && themeName != "Dark" && !Colors.CustomTheme.IsPackageTheme(themeName))
                .ToProperty(this, vm => vm.ThemeEditable, out themeEditable);

            PersistOn(this.WhenAnyValue(vm => vm.UseSystemDefaultDevice),
                useDefault => Preferences.Default.UseSystemDefaultAudioDevice = useDefault);
            this.WhenAnyValue(vm => vm.AudioOutputDevice)
                .Skip(1)
                .OfType<AudioOutputDevice>()
                .SubscribeOn(AvaloniaScheduler.Instance)
                .Subscribe(device => {
                    if (UseSystemDefaultDevice) {
                        return;
                    }
                    if (PlaybackManager.Inst.AudioOutput != null) {
                        try {
                            PlaybackManager.Inst.AudioOutput.SelectDevice(device.guid, device.deviceNumber);
                        } catch (Exception e) {
                            DocManager.Inst.ExecuteCmd(new ErrorMessageNotification($"Failed to select device {device.name}", e));
                        }
                    }
                });
            PersistOn(this.WhenAnyValue(vm => vm.ReduceAnimations),
                reduceAnimations => Preferences.Default.ReduceAnimations = reduceAnimations);
            PersistOn(this.WhenAnyValue(vm => vm.PlaybackAutoScroll),
                autoScroll => Preferences.Default.PlaybackAutoScroll = autoScroll);
            PersistOn(this.WhenAnyValue(vm => vm.PlayPosMarkerMargin),
                playPosMarkerMargin => Preferences.Default.PlayPosMarkerMargin = playPosMarkerMargin);
            PersistOn(this.WhenAnyValue(vm => vm.MetronomeVolume),
                metronomeVolume => Preferences.Default.MetronomeVolume = metronomeVolume);
            PersistOn(this.WhenAnyValue(vm => vm.MetronomeHighFrequency),
                metronomeHighFrequency => Preferences.Default.MetronomeHighFrequency = metronomeHighFrequency);
            PersistOn(this.WhenAnyValue(vm => vm.MetronomeLowFrequency),
                metronomeLowFrequency => Preferences.Default.MetronomeLowFrequency = metronomeLowFrequency);
            PersistOn(this.WhenAnyValue(vm => vm.LockStartTime),
                lockStartTime => Preferences.Default.LockStartTime = lockStartTime);
            PersistOn(this.WhenAnyValue(vm => vm.Wayland),
                wayland => Preferences.Default.UseWayland = wayland);
            this.WhenAnyValue(vm => vm.Language)
                .Skip(1)
                .OfType<CultureInfo>()
                .Subscribe(lang => {
                    Preferences.Default.Language = lang?.Name ?? string.Empty;
                    Preferences.Save();
                    App.SetLanguage(Preferences.Default.Language);
                });
            this.WhenAnyValue(vm => vm.ThemeName)
                .Skip(1)
                .Subscribe(themeName => {
                    if (!IsThemeEditorOpen) {
                        Preferences.Default.ThemeName = themeName;
                        Preferences.Save();
                        App.SetTheme();
                    }
                });
            this.WhenAnyValue(vm => vm.UiScale)
                .Subscribe(scale => {
                    scale = Math.Round(scale, 2);
                    Preferences.Default.UiScale = scale;
                    Preferences.Save();
                    App.SetUiScale(scale);
                });
            this.WhenAnyValue(vm => vm.UiFontPath)
                .Skip(1)
                .Subscribe(path => {
                    Preferences.Default.UiFontPath = UiFontManager.IsSupportedFontPath(path) ? path : string.Empty;
                    Preferences.Save();
                    UiFontManager.Apply();
                    RefreshUiFontFamilies();
                });
            this.WhenAnyValue(vm => vm.UiFontFamily)
                .Skip(1)
                .Subscribe(family => {
                    Preferences.Default.UiFontFamily = family?.Trim() ?? string.Empty;
                    Preferences.Save();
                    UiFontManager.Apply();
                });
            this.WhenAnyValue(vm => vm.UseUiFontForNotes)
                .Skip(1)
                .Subscribe(useUiFont => {
                    Preferences.Default.UseUiFontForNotes = useUiFont;
                    Preferences.Save();
                    OpenUtau.App.Controls.TextLayoutCache.Clear();
                    MessageBus.Current.SendMessage(new NotesRefreshEvent());
                });
            this.WhenAnyValue(vm => vm.DegreeStyle)
                .Skip(1)
                .Subscribe(degreeStyle => {
                    Preferences.Default.DegreeStyle = degreeStyle;
                    Preferences.Save();
                    MessageBus.Current.SendMessage(new PianorollRefreshEvent("Part"));
                });
            this.WhenAnyValue(vm => vm.UseTrackColor)
                .Skip(1)
                .Subscribe(trackColor => {
                    Preferences.Default.UseTrackColor = trackColor;
                    Preferences.Save();
                    MessageBus.Current.SendMessage(new PianorollRefreshEvent("TrackColor"));
                });
            this.WhenAnyValue(vm => vm.ShowGhostNotes)
                .Skip(1)
                .Subscribe(showGhostNotes => {
                    Preferences.Default.ShowGhostNotes = showGhostNotes;
                    Preferences.Save();
                    MessageBus.Current.SendMessage(new PianorollRefreshEvent("Part"));
                });
            this.WhenAnyValue(vm => vm.NoteHoverGlow)
                .Skip(1)
                .Subscribe(noteHoverGlow => {
                    Preferences.Default.NoteHoverGlow = noteHoverGlow;
                    Preferences.Save();
                    MessageBus.Current.SendMessage(new NotesRefreshEvent());
                });
            this.WhenAnyValue(vm => vm.ShowPlaybackNoteHighlight)
                .Skip(1)
                .Subscribe(showPlaybackNoteHighlight => {
                    Preferences.Default.ShowPlaybackNoteHighlight = showPlaybackNoteHighlight;
                    Preferences.Save();
                    MessageBus.Current.SendMessage(new PianorollRefreshEvent("PlaybackNoteHighlight"));
                });
            this.WhenAnyValue(vm => vm.ShowPlaybackNoteBounce)
                .Skip(1)
                .Subscribe(showPlaybackNoteBounce => {
                    Preferences.Default.ShowPlaybackNoteBounce = showPlaybackNoteBounce;
                    Preferences.Save();
                    MessageBus.Current.SendMessage(new PianorollRefreshEvent("PlaybackNoteBounce"));
                });
            this.WhenAnyValue(vm => vm.DetachPianoRoll)
                .Skip(1)
                .Subscribe(detachPianoRoll => {
                    Preferences.Default.DetachPianoRoll = detachPianoRoll;
                    Preferences.Save();
                    MessageBus.Current.SendMessage(new PianorollRefreshEvent("Attachment"));
                });
            PersistOn(this.WhenAnyValue(vm => vm.RememberMid),
                value => Preferences.Default.RememberMid = value);
            PersistOn(this.WhenAnyValue(vm => vm.ClearCacheOnQuit),
                value => Preferences.Default.ClearCacheOnQuit = value);
        }

        public void TestAudioOutputDevice() {
            try {
                PlaybackManager.Inst.PlayTestSound();
            } catch (Exception e) {
                Log.Error(e, "Failed to play test sound.");
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification("Failed to play test sound.", e));
            }
        }
        public void TestMetronome() {
            try {
                PlaybackManager.Inst.PlayMetronomeClick();
            } catch (Exception e) {
                Log.Error(e, "Failed to play metronome preview.");
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification("Failed to play metronome preview.", e));
            }
        }

        public void ResetMetronomeVolume() {
            MetronomeVolume = new Preferences.SerializablePreferences().MetronomeVolume;
        }

        public void ResetMetronomeHighFrequency() {
            MetronomeHighFrequency = new Preferences.SerializablePreferences().MetronomeHighFrequency;
        }

        public void ResetMetronomeLowFrequency() {
            MetronomeLowFrequency = new Preferences.SerializablePreferences().MetronomeLowFrequency;
        }

        public void DecreaseUiScale() {
            UiScale = Math.Max(0.75, Math.Round(UiScale - 0.05, 2));
        }

        public void IncreaseUiScale() {
            UiScale = Math.Min(2.0, Math.Round(UiScale + 0.05, 2));
        }

        public void ResetUiScale() {
            UiScale = 1.0;
        }

        public void SetUiFontPath(string path) {
            UiFontPath = path;
            UiFontFamily = UiFontManager.GetSuggestedFamilyName(path);
        }

        public void ResetUiFont() {
            UiFontPath = string.Empty;
            UiFontFamily = string.Empty;
        }

        private void RefreshUiFontFamilies() {
            UiFontFamilies = UiFontManager.GetAvailableFontFamilies();
            if (!string.IsNullOrWhiteSpace(UiFontFamily)
                && !UiFontFamilies.Contains(UiFontFamily, StringComparer.OrdinalIgnoreCase)) {
                UiFontFamilies.Insert(0, UiFontFamily);
            }
            this.RaisePropertyChanged(nameof(UiFontFamilies));
        }

        public void RefreshThemes() {
            Colors.CustomTheme.ListThemes();
            _ = OudepLoaderRegistry.LoadAllAsync();
            this.RaisePropertyChanged(nameof(ThemeItems));
        }
    }
}
