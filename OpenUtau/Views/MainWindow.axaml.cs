using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenUtau.App.Controls;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Format;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using Serilog;
using SharpCompress;
using Path = System.IO.Path;
using Point = Avalonia.Point;

namespace OpenUtau.App.Views {
    public partial class MainWindow : Window, ICmdSubscriber {
        private readonly KeyModifiers cmdKey =
            OS.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        private readonly MainWindowViewModel viewModel;

        private readonly ValueGlide hScroll;
        private readonly ValueGlide vScroll;
        private readonly ZoomGlide xZoom;
        private readonly ValueGlide trackHeight;

        private PianoRollDetachedWindow? pianoRollWindow;
        private PianoRoll? pianoRoll;
        private WindowNotificationManager notificationManager;

        private PartEditState? partEditState;

        // Time range selection state
        private bool isSelectingRange;
        private bool rangeSelectDragged;
        private Point rangeSelectStartPoint = default;
        private const double RangeSelectThreshold = 5; // pixels

        private readonly DispatcherTimer timer;
        private readonly DispatcherTimer autosaveTimer;
        private bool forceClose;

        private bool shouldOpenPartsContextMenu;

        private readonly ReactiveCommand<Core.Doc.PartDoc, RxVoid> PartRenameCommand;
        private readonly ReactiveCommand<Core.Doc.PartDoc, RxVoid> PartGotoFileCommand;
        private readonly ReactiveCommand<Core.Doc.PartDoc, RxVoid> PartReplaceAudioCommand;
        private readonly ReactiveCommand<Core.Doc.PartDoc, RxVoid> PartMergeCommand;
        private readonly ReactiveCommand<Core.Doc.PartDoc, RxVoid> PartSplitCommand;

        public MainWindow() {
            Log.Information("Creating main window.");
            // Set before InitializeComponent, so bindings to the window's view model resolve on first evaluation.
            DataContext = viewModel = new MainWindowViewModel {
                // give the viewmodel a way to prompt/save using the view's existing method
                AskIfSaveAndContinue = AskIfSaveAndContinue
            };
            InitializeComponent();
            Log.Information("Initialized main window component.");

            // Edit commands validate once per frame instead of once per pointer move.
            DocManager.Inst.RequestFrame = action => RequestAnimationFrame(_ => action());


            var smoothViewport = new SmoothViewport(this);
            hScroll = smoothViewport.Scroll(HScrollBar);
            vScroll = smoothViewport.Scroll(VScrollBar);
            xZoom = smoothViewport.Zoom((position, delta) => viewModel.TracksViewModel.OnXZoomed(position, delta));
            // Track height steps by TrackHeightDelta per wheel step and glides between the steps.
            trackHeight = smoothViewport.Value(
                () => viewModel.TracksViewModel.TrackHeight,
                height => viewModel.TracksViewModel.SetTrackHeight(height),
                () => ViewConstants.TrackHeightMin,
                () => ViewConstants.TrackHeightMax);

            viewModel.AddTempoChangeCmd = ReactiveCommand.Create<int>(tick => AddTempoChange(tick));
            viewModel.DelTempoChangeCmd = ReactiveCommand.Create<int>(tick => DelTempoChange(tick));
            viewModel.AddTimeSigChangeCmd = ReactiveCommand.Create<int>(bar => AddTimeSigChange(bar));
            viewModel.DelTimeSigChangeCmd = ReactiveCommand.Create<int>(bar => DelTimeSigChange(bar));

            timer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(15),
                DispatcherPriority.Normal,
                (sender, args) => {
                    PlaybackManager.Inst.UpdatePlayPos();
                    var pvm = viewModel.PlaybackViewModel;
                    pvm.RaisePropertyChanged(nameof(pvm.IsPlaying));
                    pvm.RaisePropertyChanged(nameof(pvm.ShowPlayPosHighlight));
                });
            timer.Start();

            autosaveTimer = new DispatcherTimer(
                TimeSpan.FromSeconds(30),
                DispatcherPriority.Normal,
                (_, _) => {
                    string result = DocManager.Inst.AutoSave();
                    if (!string.IsNullOrEmpty(result)) {
                        DocManager.Inst.ExecuteCmd(new ProgressBarNotification(0, ThemeManager.GetString(result)));
                    }
                });
            autosaveTimer.Start();

            notificationManager = new WindowNotificationManager(this) {
                Position = NotificationPosition.BottomCenter,
                MaxItems = 3
            };

            PartRenameCommand = ReactiveCommand.Create<Core.Doc.PartDoc>(part => RenamePart(part));
            PartGotoFileCommand = ReactiveCommand.Create<Core.Doc.PartDoc>(part => GotoFile(part));
            PartReplaceAudioCommand = ReactiveCommand.Create<Core.Doc.PartDoc>(part => ReplaceAudio(part));
            PartMergeCommand = ReactiveCommand.Create<Core.Doc.PartDoc>(part => MergePart(part));
            PartSplitCommand = ReactiveCommand.Create<Core.Doc.PartDoc>(async part => await SplitPart(part));

            AddHandler(DragDrop.DropEvent, OnDrop);

            if (Preferences.Default.MainWindowSize.TryGetPosition(out int x, out int y)) {
                Position = new PixelPoint(x, y);
            }
            WindowState = (WindowState)Preferences.Default.MainWindowSize.State;

            DocManager.Inst.AddSubscriber(this);
            Closed += (_, _) => DocManager.Inst.RemoveSubscriber(this);

            Log.Information("Created main window.");
            this.Cursor = null;
        }

        public void InitProject() {
            viewModel.InitProject(this);
        }

        void OnEditTimeSignature(object sender, PointerPressedEventArgs args) {
            var timeSig = DocManager.Inst.ProjectDoc.TimeAxis.TimeSignatures[0];
            var dialog = new TimeSignatureDialog(timeSig.BeatPerBar, timeSig.BeatUnit);
            dialog.OnOk = (beatPerBar, beatUnit) => {
                viewModel.PlaybackViewModel.SetTimeSignature(beatPerBar, beatUnit);
            };
            dialog.ShowDialog(this);
            // Workaround for https://github.com/AvaloniaUI/Avalonia/issues/3986
            args.Pointer.Capture(null);
        }

        void OnEditBpm(object sender, PointerPressedEventArgs args) {
            var dialog = new TypeInDialog();
            dialog.Title = "BPM";
            dialog.SetText(DocManager.Inst.ProjectDoc.TimeAxis.Tempos[0].Bpm.ToString());
            dialog.TextBox.AddHandler(PointerWheelChangedEvent, (s, e) => {
                if (double.TryParse(dialog.TextBox.Text, out double bpm)) {
                    dialog.SetText(HandleBpmScroll(bpm, e).ToString());
                }
            });
            dialog.onFinish = s => {
                if (double.TryParse(s, out double bpm)) {
                    viewModel.PlaybackViewModel.SetBpm(bpm);
                }
            };
            dialog.ShowDialog(this);
            // Workaround for https://github.com/AvaloniaUI/Avalonia/issues/3986
            args.Pointer.Capture(null);
        }

        void OnEditBpmScroll(object sender, PointerWheelEventArgs args) {
            if (!viewModel.PlaybackViewModel.IsPlaying) viewModel.PlaybackViewModel.SetBpm(HandleBpmScroll(viewModel.PlaybackViewModel.Bpm, args));
        }

        private double HandleBpmScroll(double bpm, PointerWheelEventArgs args, int decimals = 2) {
            var multiplier = 1f;

            if (args.KeyModifiers != KeyModifiers.None) {
                if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) {
                    multiplier *= 2f;
                }

                if (args.KeyModifiers.HasFlag(KeyModifiers.Control)) {
                    multiplier *= 0.1f;
                } else if (args.KeyModifiers.HasFlag(KeyModifiers.Alt)) {
                    multiplier *= 0.01f;
                }
            } else {
                multiplier = 1f;
            }

            if (args.Delta.Y > 0) {
                bpm += multiplier;
            } else if (args.Delta.Y < 0) {
                bpm -= multiplier;
            }

            if (decimals != -1) {
                bpm = double.Round(bpm, decimals);
            }

            return bpm;
        }
        
        private void AddTempoChange(int tick) {
            var doc = DocManager.Inst.ProjectDoc;
            var dialog = new TypeInDialog {
                Title = "BPM"
            };
            dialog.SetText(doc.TimeAxis.Tempos[0].Bpm.ToString());
            dialog.TextBox.AddHandler(PointerWheelChangedEvent, (s, e) => {
                if (double.TryParse(dialog.TextBox.Text, out double bpm)) {
                    dialog.SetText(HandleBpmScroll(bpm, e).ToString());
                }
            });
            dialog.onFinish = s => {
                if (double.TryParse(s, out double bpm)) {
                    DocManager.Inst.StartUndoGroup("command.project.tempo");
                    DocManager.Inst.ExecuteCmd(new AddTempoChangeCommand(tick, bpm));
                    DocManager.Inst.EndUndoGroup();
                }
            };
            dialog.ShowDialog(this);
        }

        private void DelTempoChange(int tick) {
            DocManager.Inst.StartUndoGroup("command.project.tempo");
            DocManager.Inst.ExecuteCmd(new DelTempoChangeCommand(tick));
            DocManager.Inst.EndUndoGroup();
        }

        void OnMenuRemapTimeaxis(object sender, RoutedEventArgs e) {
            var doc = DocManager.Inst.ProjectDoc;
            var dialog = new TypeInDialog {
                Title = ThemeManager.GetString("menu.project.remaptimeaxis")
            };
            dialog.Height = 200;
            dialog.SetPrompt(ThemeManager.GetString("dialogs.remaptimeaxis.message"));
            dialog.SetText(doc.TimeAxis.Tempos[0].Bpm.ToString());
            dialog.onFinish = s => {
                try {
                    if (double.TryParse(s, out double bpm)) {
                        DocManager.Inst.StartUndoGroup("command.project.tempo");
                        var currentDoc = DocManager.Inst.ProjectDoc;
                        var oldTimeAxis = currentDoc.TimeAxis.CloneTimeAxis();
                        DocManager.Inst.ExecuteCmd(new BpmCommand(bpm));
                        for (int i = 1; i < currentDoc.TimeAxis.Tempos.Length; i++) {
                            DocManager.Inst.ExecuteCmd(new DelTempoChangeCommand(currentDoc.TimeAxis.Tempos[i].Position));
                        }
                        viewModel.RemapTimeAxis(oldTimeAxis, DocManager.Inst.ProjectDoc.TimeAxis.CloneTimeAxis());
                        DocManager.Inst.EndUndoGroup();
                    }
                } catch (Exception e) {
                    Log.Error(e, "Failed to open project location");
                    MessageBox.ShowError(this, new MessageCustomizableException("Failed to open project location", "<translate:errors.failed.openlocation>: project location", e));
                }
            };
            dialog.ShowDialog(this);
        }

        private void AddTimeSigChange(int bar) {
            var timeSig = DocManager.Inst.ProjectDoc.TimeAxis.TimeSignatureAtBar(bar);
            var dialog = new TimeSignatureDialog(timeSig.BeatPerBar, timeSig.BeatUnit);
            dialog.OnOk = (beatPerBar, beatUnit) => {
                DocManager.Inst.StartUndoGroup("command.project.timesignature");
                DocManager.Inst.ExecuteCmd(new AddTimeSigCommand(bar, dialog.BeatPerBar, dialog.BeatUnit));
                DocManager.Inst.EndUndoGroup();
            };
            dialog.ShowDialog(this);
        }

        private void DelTimeSigChange(int bar) {
            DocManager.Inst.StartUndoGroup("command.project.timesignature");
            DocManager.Inst.ExecuteCmd(new DelTimeSigCommand(bar));
            DocManager.Inst.EndUndoGroup();
        }

        void OnMenuNew(object sender, RoutedEventArgs args) => NewProject();
        async void NewProject() {
            if (!DocManager.Inst.ChangesSaved && !await AskIfSaveAndContinue()) {
                return;
            }
            viewModel.NewProject();
            viewModel.Page = 1;
        }

        void OnMenuOpen(object sender, RoutedEventArgs args) => Open();
        async void Open() {
            if (!DocManager.Inst.ChangesSaved && !await AskIfSaveAndContinue()) {
                return;
            }
            var files = await FilePicker.OpenFilesAboutProject(
                this, "menu.file.open",
                FilePicker.ProjectFiles,
                FilePicker.UDX,
                FilePicker.MIDI);
            if (files == null || files.Length == 0) {
                return;
            }
            try {
                viewModel.OpenProject(files);
                viewModel.Page = 1;
            } catch (Exception e) {
                Log.Error(e, $"Failed to open files {string.Join("\n", files)}");
                _ = await MessageBox.ShowError(this, new MessageCustomizableException($"Failed to open files {string.Join("\n", files)}", $"<translate:errors.failed.openfile>:\n{string.Join("\n", files)}", e));
            }
        }

        void OnMainMenuOpened(object sender, RoutedEventArgs args) {
            viewModel.RefreshOpenRecent();
            viewModel.RefreshTemplates();
            viewModel.RefreshCacheSize();
        }

        void OnMainMenuClosed(object sender, RoutedEventArgs args) {
            Focus(); // Force unfocus menu for key down events.
        }

        void OnMainMenuPointerLeave(object sender, PointerEventArgs args) {
            Focus(); // Force unfocus menu for key down events.
        }

        void OnClearWarnings(object sender, RoutedEventArgs args) {
            WarningsButton.Flyout?.Hide();
            viewModel.ClearWarnings();
        }

        void OnDismissWarning(object sender, RoutedEventArgs args) {
            if (sender is Button { DataContext: WarningItem warning }) {
                viewModel.ClearWarnings(warning.Key);
                if (!viewModel.HasWarnings) {
                    WarningsButton.Flyout?.Hide();
                }
            }
        }

        void OnMenuOpenProjectLocation(object sender, RoutedEventArgs args) {
            var doc = DocManager.Inst.ProjectDoc;
            if (string.IsNullOrEmpty(doc.FilePath) || !doc.Saved || !System.IO.File.Exists(doc.FilePath) || !Path.IsPathRooted(doc.FilePath)) {
                MessageBox.Show(
                    this,
                    ThemeManager.GetString("dialogs.export.savefirst"),
                    ThemeManager.GetString("errors.caption"),
                    MessageBox.MessageBoxButtons.Ok);
                return;
            }
            try {
                var fullPath = Path.GetFullPath(doc.FilePath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(dir) && System.IO.Directory.Exists(dir)) {
                    // Cross-platform folder opening
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                            FileName = "explorer.exe",
                            Arguments = $"\"{dir}\"", // Quotes protect spaces and commas
                            UseShellExecute = true
                        });
                    } else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                            FileName = "open",
                            Arguments = $"\"{dir}\"",
                            UseShellExecute = false
                        });
                    } else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                            FileName = "xdg-open",
                            Arguments = $"\"{dir}\"",
                            UseShellExecute = false
                        });
                    }
                } else {
                    Log.Error($"Failed to get project location from {doc.FilePath}.");
                }
            } catch (Exception e) {
                Log.Error(e, "Failed to open project location.");
                MessageBox.ShowError(this, new MessageCustomizableException("Failed to open project location.", "<translate:errors.failed.openlocation>: project location", e));
            }
        }

        async void OnMenuSave(object sender, RoutedEventArgs args) => await Save();
        public async Task<bool> Save() {
            if (!viewModel.ProjectSaved) {
                return await SaveAs();
            } else {
                if (await viewModel.SaveProjectAsync()) {
                    string message = ThemeManager.GetString("progress.saved");
                    message = string.Format(message, DateTime.Now);
                    DocManager.Inst.ExecuteCmd(new ProgressBarNotification(0, message));
                    return true;
                }
                return false;
            }
        }

        async void OnMenuSaveAs(object sender, RoutedEventArgs args) => await SaveAs();
        async Task<bool> SaveAs() {
            var file = await FilePicker.SaveFileAboutProject(
                this, "menu.file.saveas", FilePicker.UDX);
            if (!string.IsNullOrEmpty(file)) {
                return await viewModel.SaveProjectAsync(file);
            }
            return false;
        }

        void OnMenuSaveTemplate(object sender, RoutedEventArgs args) {
            var project = DocManager.Inst.ProjectDoc;
            var dialog = new TypeInDialog();
            dialog.Title = ThemeManager.GetString("menu.file.savetemplate");
            dialog.SetText("default");
            dialog.onFinish = file => {
                if (string.IsNullOrEmpty(file)) {
                    return;
                }
                file = Path.GetFileNameWithoutExtension(file);
                file = $"{file}.dnx";
                file = Path.Combine(PathManager.Inst.TemplatesPath, file);
                try {
                    Udx.Save(file, ProjectDocNormalizer.RegenerateIds(project, saved: true));
                } catch (Exception ex) {
                    var e = new MessageCustomizableException($"Failed to save template: {file}", $"<translate:errors.failed.save>: {file}", ex);
                    DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
                }
            };
            dialog.ShowDialog(this);
        }

        async void OnMenuImportTracks(object sender, RoutedEventArgs args) {
            var files = await FilePicker.OpenFilesAboutProject(
                this, "menu.file.importtracks",
                FilePicker.ProjectFiles,
                FilePicker.UDX,
                FilePicker.MIDI);
            if (files == null || files.Length == 0) {
                return;
            }
            try {
                var loadedProjects = Formats.ReadProjects(files);
                if (loadedProjects == null || loadedProjects.Length == 0) {
                    return;
                }
                // Imports tempo for new projects, otherwise asks only when it differs.
                bool importTempo = await AskImportTempo(loadedProjects[0].TimeAxis.Tempos);
                viewModel.ImportTracks(loadedProjects, importTempo, files);
            } catch (Exception e) {
                Log.Error(e, $"Failed to import files");
                _ = await MessageBox.ShowError(this, new MessageCustomizableException("Failed to import files", "<translate:errors.failed.importfiles>", e));
            }
        }

        async void OnMenuImportMidi(object sender, RoutedEventArgs args) {
            var files = await FilePicker.OpenFilesAboutProject(
                this, "menu.file.importmidi", FilePicker.MIDI);
            if (files == null || files.Length == 0) {
                return;
            }
            foreach (var file in files) {
                try {
                    bool importTempo = await AskImportMidiTempo(file);
                    viewModel.ImportMidi(file, importTempo);
                } catch (Exception e) {
                    Log.Error(e, "Failed to import MIDI");
                    _ = await MessageBox.ShowError(this, new MessageCustomizableException("Failed to import MIDI", "<translate:errors.failed.importmidi>", e));
                }
            }
        }

        /// <summary>
        /// Asks whether to apply an imported tempo map only when it differs from the
        /// current project. Empty project imports the tempo without asking.
        /// </summary>
        async Task<bool> AskImportTempo(System.Collections.Immutable.ImmutableArray<Core.Doc.TempoPoint> importedTempos) {
            var doc = DocManager.Inst.ProjectDoc;
            if (importedTempos.Length == 0) {
                return false;
            }
            if (doc.Parts.Length == 0) {
                return true;
            }
            if (!TempoMapDiffers(doc.TimeAxis.Tempos, importedTempos)) {
                return false;
            }
            var tempoString = string.Join("\n",
                importedTempos.Select(tempo => $"position: {tempo.Position}, tempo: {tempo.Bpm}"));
            var result = await MessageBox.Show(
                this,
                ThemeManager.GetString("dialogs.importtracks.importtempo") + "\n" + tempoString,
                ThemeManager.GetString("dialogs.importtracks.caption"),
                MessageBox.MessageBoxButtons.YesNo);
            return result == MessageBox.MessageBoxResult.Yes;
        }

        async Task<bool> AskImportMidiTempo(string file) =>
            await AskImportTempo(Core.Format.MidiWriter.ReadTempos(file));

        static bool TempoMapDiffers(
                System.Collections.Immutable.ImmutableArray<Core.Doc.TempoPoint> current,
                System.Collections.Immutable.ImmutableArray<Core.Doc.TempoPoint> imported) {
            if (current.Length != imported.Length) {
                return true;
            }
            for (int i = 0; i < current.Length; ++i) {
                if (current[i].Position != imported[i].Position ||
                    Math.Abs(current[i].Bpm - imported[i].Bpm) > 0.001) {
                    return true;
                }
            }
            return false;
        }

        async void OnMenuExportMidi(object sender, RoutedEventArgs args) {
            var file = await FilePicker.SaveFileAboutProject(
                this, "menu.file.exportmidi", FilePicker.MIDI);
            if (!string.IsNullOrWhiteSpace(file)) {
                viewModel.ExportMidi(file);
            }
        }

        async void OnMenuImportAudio(object sender, RoutedEventArgs args) {
            var files = await FilePicker.OpenFilesAboutProject(
                this, "menu.file.importaudio", FilePicker.AudioFiles);
            if (files == null || files.Length == 0) {
                return;
            }
            foreach (var file in files) {
                try {
                    viewModel.ImportAudio(file);
                } catch (Exception e) {
                    Log.Error(e, "Failed to import audio");
                    _ = await MessageBox.ShowError(this, new MessageCustomizableException("Failed to import audio", "<translate:errors.failed.importaudio>", e));
                }
            }
        }

        async void OnMenuExportMixdown(object sender, RoutedEventArgs args) {
            var doc = DocManager.Inst.ProjectDoc;
            var file = await FilePicker.SaveFileAboutProject(
                this, "menu.file.exportmixdown", FilePicker.WAV);
            if (!string.IsNullOrEmpty(file)) {
                await PlaybackManager.Inst.RenderMixdown(doc, file);
            }
        }

        async void OnMenuExportMixdownRange(object sender, RoutedEventArgs args) {
            var doc = DocManager.Inst.ProjectDoc;
            int startTick = DocManager.Inst.rangeStartTick;
            int endTick = DocManager.Inst.rangeEndTick;
            if (endTick <= startTick) {
                return;
            }
            var file = await FilePicker.SaveFileAboutProject(
                this, "menu.file.exportmixdownrange", FilePicker.WAV);
            if (!string.IsNullOrEmpty(file)) {
                await PlaybackManager.Inst.RenderMixdown(doc, file, startTick, endTick);
            }
        }

        async void OnMenuExportWavRangeTo(object sender, RoutedEventArgs args) {
            var doc = DocManager.Inst.ProjectDoc;
            int startTick = DocManager.Inst.rangeStartTick;
            int endTick = DocManager.Inst.rangeEndTick;
            if (endTick <= startTick) {
                return;
            }
            var file = await FilePicker.SaveFileAboutProject(
                this, "menu.file.exportwavrangeto", FilePicker.WAV);
            if (!string.IsNullOrEmpty(file)) {
                await PlaybackManager.Inst.RenderToFiles(doc, file, startTick, endTick);
            }
        }

        async void OnMenuExportWav(object sender, RoutedEventArgs args) {
            var doc = DocManager.Inst.ProjectDoc;
            if (await WarnToSave(doc.FilePath)) {
                var name = Path.GetFileNameWithoutExtension(doc.FilePath);
                var path = Path.GetDirectoryName(doc.FilePath);
                path = Path.Combine(path!, "Export", $"{name}.wav");
                await PlaybackManager.Inst.RenderToFiles(doc, path);
            }
        }

        async void OnMenuExportWavTo(object sender, RoutedEventArgs args) {
            var doc = DocManager.Inst.ProjectDoc;
            var file = await FilePicker.SaveFileAboutProject(
                this, "menu.file.exportwavto", FilePicker.WAV);
            if (!string.IsNullOrEmpty(file)) {
                await PlaybackManager.Inst.RenderToFiles(doc, file);
            }
        }

        private async Task<bool> WarnToSave(string? filePath) {
            if (string.IsNullOrEmpty(filePath)) {
                await MessageBox.Show(
                    this,
                    ThemeManager.GetString("dialogs.export.savefirst"),
                    ThemeManager.GetString("dialogs.export.caption"),
                    MessageBox.MessageBoxButtons.Ok);
                return false;
            }
            return true;
        }

        void OnMenuUndo(object sender, RoutedEventArgs args) => viewModel.Undo();
        void OnMenuRedo(object sender, RoutedEventArgs args) => viewModel.Redo();

        private static void ShowToolWindow(Window window) {
            if (window.WindowState == WindowState.Minimized) {
                window.WindowState = WindowState.Normal;
            }
            window.Show();
            window.Activate();
        }

        void OnMenuPreferences(object sender, RoutedEventArgs args) {
            PreferencesViewModel dataContext;
            try {
                dataContext = new PreferencesViewModel();
            } catch (Exception e) {
                Log.Error(e, "Failed to load prefs. Initialize it.");
                MessageBox.ShowError(this, new MessageCustomizableException("Failed to load prefs. Initialize it.", "<translate:errors.failed.loadprefs>", e));
                Preferences.Reset();
                dataContext = new PreferencesViewModel();
            }
            var dialog = new PreferencesDialog() {
                DataContext = dataContext
            };
            dialog.ShowDialog(this);
            if (dialog.Position.Y < 0) {
                dialog.Position = dialog.Position.WithY(0);
            }
        }

        void OnMenuFullScreen(object sender, RoutedEventArgs args) {
            this.WindowState = this.WindowState == WindowState.FullScreen
                ? WindowState.Normal
                : WindowState.FullScreen;
        }

        void OnMenuClearCache(object sender, RoutedEventArgs args) {
            Task.Run(() => {
                DocManager.Inst.ExecuteCmd(new ProgressBarNotification(0, ThemeManager.GetString("progress.clearingcache")));
                PathManager.Inst.ClearCache();
                DocManager.Inst.ExecuteCmd(new ProgressBarNotification(0, ThemeManager.GetString("progress.cachecleared")));
            });
        }

        void OnMenuDeveloperWindow(object sender, RoutedEventArgs args) {
            var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (desktop == null) {
                return;
            }
            var window = desktop.Windows.FirstOrDefault(w => w is DeveloperWindow);
            if (window == null) {
                window = new DeveloperWindow();
            }
            ShowToolWindow(window);
        }

        void OnMenuLogsLocation(object sender, RoutedEventArgs args) {
            try {
                OS.OpenFolder(PathManager.Inst.LogsPath);
            } catch (Exception e) {
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
            }
        }

        void OnMenuLayoutReset(object sender, RoutedEventArgs args) {
            WindowState = WindowState.Normal;
            Position = new PixelPoint(0, 0);
            Width = 1024;
            Height = 576;
            if (pianoRollWindow != null) {
                pianoRollWindow.WindowState = WindowState.Normal;
                pianoRollWindow.Position = new PixelPoint(100, 100);
                pianoRollWindow.Width = 1024;
                pianoRollWindow.Height = 576;
            }
        }

        void OnMenuLayoutVSplit11(object sender, RoutedEventArgs args) => LayoutSplit(null, 1.0 / 2);
        void OnMenuLayoutVSplit12(object sender, RoutedEventArgs args) => LayoutSplit(null, 1.0 / 3);
        void OnMenuLayoutVSplit13(object sender, RoutedEventArgs args) => LayoutSplit(null, 1.0 / 4);
        void OnMenuLayoutHSplit11(object sender, RoutedEventArgs args) => LayoutSplit(1.0 / 2, null);
        void OnMenuLayoutHSplit12(object sender, RoutedEventArgs args) => LayoutSplit(1.0 / 3, null);
        void OnMenuLayoutHSplit13(object sender, RoutedEventArgs args) => LayoutSplit(1.0 / 4, null);

        private void LayoutSplit(double? x, double? y) {
            var mainScreen = Screens.Primary ?? Screens.All[0];
            if (mainScreen == null) {
                return;
            }
            double screenWidth = mainScreen.WorkingArea.Size.Width / mainScreen.Scaling;
            double screenHeight = mainScreen.WorkingArea.Size.Height / mainScreen.Scaling;
            double borderThickness = 0;
            double titleBarHeight = 20;
            if (FrameSize != null) {
                if (OS.IsWindows()) {
                    borderThickness = (FrameSize.Value.Width - ClientSize.Width) / 2;
                }
                titleBarHeight = FrameSize.Value.Height - ClientSize.Height - borderThickness;
            }
            int startX = mainScreen.WorkingArea.Position.X - (int)(borderThickness * mainScreen.Scaling);
            int startY = mainScreen.WorkingArea.Position.Y;

            WindowState = WindowState.Normal;
            // Position in physical pixels
            Position = new PixelPoint(startX, startY);
            // Size in logical pixels (DIPs)
            Width = x != null ? screenWidth * x.Value : screenWidth;
            Height = (y != null ? screenHeight * y.Value : screenHeight) - titleBarHeight;
            if (pianoRollWindow != null) {
                pianoRollWindow.WindowState = WindowState.Normal;
                double offsetX = x != null ? this.Width : 0;
                double offsetY = y != null ? (this.Height + titleBarHeight) : 0;
                int physX = startX + (int)(offsetX * mainScreen.Scaling);
                int physY = startY + (int)(offsetY * mainScreen.Scaling);
                pianoRollWindow.Position = new PixelPoint(physX, physY);
                pianoRollWindow.Width = x != null ? screenWidth - Width : screenWidth;
                pianoRollWindow.Height = (y != null ? screenHeight - offsetY : screenHeight) - titleBarHeight;
            }
        }

        void OnKeyDown(object sender, KeyEventArgs args) {
            if (PianoRollContainer.IsKeyboardFocusWithin) {
                args.Handled = false;
                return;
            }

            GlobalHotkey(args);
            if (viewModel.Page == 1) {
                EditorHotkey(args);
            }
        }

        private void GlobalHotkey(KeyEventArgs args) {
            if (args.KeyModifiers == KeyModifiers.None) {
                args.Handled = true;
                switch (args.Key) {
                    case Key.F11:
                        OnMenuFullScreen(this, new RoutedEventArgs());
                        break;
                    default:
                        args.Handled = false;
                        break;
                }
            } else if (args.KeyModifiers == KeyModifiers.Alt) {
                args.Handled = true;
                switch (args.Key) {
                    case Key.F4:
                        (Application.Current?.ApplicationLifetime as IControlledApplicationLifetime)?.Shutdown();
                        break;
                    default:
                        args.Handled = false;
                        break;
                }
            } else if (args.KeyModifiers == cmdKey) {
                args.Handled = true;
                switch (args.Key) {
                    case Key.N: NewProject(); break;
                    case Key.O: Open(); break;
                    default:
                        args.Handled = false;
                        break;
                }
            }
        }

        private void EditorHotkey(KeyEventArgs args) {
            if (args.KeyModifiers == KeyModifiers.None) {
                args.Handled = true;
                switch (args.Key) {
                    case Key.Delete: viewModel.TracksViewModel.DeleteSelectedParts(); break;
                    case Key.Space: PlayOrPause(); break;
                    case Key.Home: viewModel.PlaybackViewModel.MovePlayPos(0); break;
                    case Key.End:
                        var docParts = DocManager.Inst.ProjectDoc.Parts;
                        if (docParts.Length > 0) {
                            int endTick = docParts.Max(part => part.End);
                            viewModel.PlaybackViewModel.MovePlayPos(endTick);
                        }
                        break;
                    default:
                        args.Handled = false;
                        break;
                }
            } else if (args.KeyModifiers == cmdKey) {
                args.Handled = true;
                switch (args.Key) {
                    case Key.A: viewModel.TracksViewModel.SelectAllParts(); break;
                    case Key.N: NewProject(); break;
                    case Key.O: Open(); break;
                    case Key.S: _ = Save(); break;
                    case Key.Z: viewModel.Undo(); break;
                    case Key.Y: viewModel.Redo(); break;
                    case Key.C: viewModel.TracksViewModel.CopyParts(); break;
                    case Key.X: viewModel.TracksViewModel.CutParts(); break;
                    case Key.V: viewModel.TracksViewModel.PasteParts(); break;
                    default:
                        args.Handled = false;
                        break;
                }
            } else if (args.KeyModifiers == KeyModifiers.Shift) {
                args.Handled = true;
                switch (args.Key) {
                    // solo
                    case Key.S: {
                        var doc = DocManager.Inst.ProjectDoc;
                        var tracks = doc.Tracks;
                        var trackNos = viewModel.TracksViewModel.SelectedPartIds
                            .Select(id => doc.TryGetPart(id, out var p) ? p.TrackNo : -1)
                            .Where(n => n >= 0 && n < tracks.Length)
                            .Distinct()
                            .ToList();
                        if (trackNos.Count > 0) {
                            if (trackNos.All(n => tracks[n].Solo)) {
                                foreach (int trackNo in trackNos) {
                                    MessageBus.Current.SendMessage(new TracksSoloEvent(trackNo, false, false));
                                }
                            } else {
                                for (int i = 0; i < trackNos.Count; i++) {
                                    MessageBus.Current.SendMessage(new TracksSoloEvent(trackNos[i], true, i > 0));
                                }
                            }
                        }
                        break;
                    }
                    // mute
                    case Key.M: {
                        var doc = DocManager.Inst.ProjectDoc;
                        var tracks = doc.Tracks;
                        var trackNos = viewModel.TracksViewModel.SelectedPartIds
                            .Select(id => doc.TryGetPart(id, out var p) ? p.TrackNo : -1)
                            .Where(n => n >= 0 && n < tracks.Length)
                            .Distinct()
                            .ToList();
                        if (trackNos.Count > 0) {
                            bool allMuted = trackNos.All(n => tracks[n].Mute);
                            DocManager.Inst.StartUndoGroup("command.track.mute");
                            foreach (int trackNo in trackNos) {
                                if (allMuted || !tracks[trackNo].Mute) {
                                    MessageBus.Current.SendMessage(new TracksMuteEvent(trackNo, false));
                                }
                            }
                            DocManager.Inst.EndUndoGroup();
                        }
                        break;
                    }
                    default:
                        args.Handled = false;
                        break;
                }
            } else if (args.KeyModifiers == (cmdKey | KeyModifiers.Shift)) {
                args.Handled = true;
                switch (args.Key) {
                    case Key.Z: viewModel.Redo(); break;
                    case Key.S: _ = SaveAs(); break;
                    default:
                        args.Handled = false;
                        break;
                }
            }
        }

        void OnCarouselPageKeyDown(object? sender, KeyEventArgs e) {
            // Avalonia's Carousel navigates pages on arrow/Home/End keys, and it
            // receives them bubbling up from any descendant (e.g. pressing Alt+Left
            // in a focused control switched the window back to the welcome page).
            // Pages are only switched programmatically via the Page property, so
            // swallow navigation keys the page content did not handle itself.
            switch (e.Key) {
                case Key.Left:
                case Key.Right:
                case Key.Up:
                case Key.Down:
                case Key.Home:
                case Key.End:
                    e.Handled = true;
                    break;
            }
        }

        void OnPointerPressed(object? sender, PointerPressedEventArgs args) {
            if (!PianoRollContainer.IsPointerOver && !args.Handled && args.ClickCount == 1) {
                this.Focus();
            }
        }

        async void OnDrop(object? sender, DragEventArgs args) {
            string[] ProjectExts = { ".dnx", ".mid", ".midi" };
            string[] AudioExts = { ".mp3", ".wav", ".ogg", ".flac", ".m4a" };
            string[] SupportedExts = ProjectExts
                .Concat(AudioExts)
                .ToArray();
            var files = args.DataTransfer.TryGetFiles()?
                .Where(i => i != null)
                .Select(i => i.Path.LocalPath)
                .ToArray() ?? new string[] { };
            
            if (files.Length == 0) {
                return;
            }
            var supportedFiles = files.Where(file => SupportedExts.Contains(Path.GetExtension(file).ToLower())).ToArray();
            if (supportedFiles.Length == 0) {
                _ = await MessageBox.Show(
                    this,
                    ThemeManager.GetString("dialogs.unsupportedfile.message") + Path.GetExtension(files[0]),
                    ThemeManager.GetString("dialogs.unsupportedfile.caption"),
                    MessageBox.MessageBoxButtons.Ok);
                return;
            }
            string FirstExt = Path.GetExtension(supportedFiles[0]).ToLower();
            //If multiple project/audio files are dropped, open/import them all.
            if (ProjectExts.Contains(FirstExt) || AudioExts.Contains(FirstExt)) {
                var projectFiles = supportedFiles.Where(file => ProjectExts.Contains(Path.GetExtension(file).ToLower())).ToArray();
                if (projectFiles.Length > 0) {
                    bool asNewProject = true;

                    if (viewModel.Page == 1) {
                        var openAs = new ImportProjectDialog(projectFiles);
                        var result = await openAs.ShowDialog<ImportProjectDialog.Result>(this);
                        if (result == ImportProjectDialog.Result.Cancelled) {
                            return;
                        }
                        asNewProject = result == ImportProjectDialog.Result.AsNewProject;
                        if (asNewProject && await AskIfSaveAndContinue() == false) {
                            return;
                        }
                    }

                    if (asNewProject) {
                        try {
                            viewModel.OpenProject(projectFiles);
                        } catch (Exception e) {
                            Log.Error(e, $"Failed to open files {string.Join("\n", projectFiles)}");
                            _ = await MessageBox.ShowError(this, 
                                        new MessageCustomizableException($"Failed to open files {string.Join("\n", projectFiles)}",
                                        $"<translate:errors.failed.openfile>:\n{string.Join("\n", projectFiles)}", e));
                        }
                    } else {
                        try {
                            var loadedProjects = Formats.ReadProjects(projectFiles);
                            bool importTempo = await AskImportTempo(loadedProjects[0].TimeAxis.Tempos);
                            viewModel.ImportTracks(loadedProjects, importTempo, projectFiles);
                        } catch (Exception e) {
                            Log.Error(e, "Failed to import project");
                            _ = await MessageBox.ShowError(this, new MessageCustomizableException("Failed to import files", "<translate:errors.failed.importfiles>", e));
                        }
                    }
                }
                var audioFiles = supportedFiles.Where(file => AudioExts.Contains(Path.GetExtension(file).ToLower())).ToArray();
                if (audioFiles.Length > 0 && projectFiles.Length == 0 && viewModel.Page == 0) {
                    viewModel.NewProject();
                }
                foreach (var audioFile in audioFiles) {
                    try {
                        viewModel.ImportAudio(audioFile);
                    } catch (Exception e) {
                        Log.Error(e, "Failed to import audio");
                        _ = await MessageBox.ShowError(this, new MessageCustomizableException("Failed to import audio", "<translate:errors.failed.importaudio>", e));
                    }
                }
                viewModel.Page = 1;
                return;
            }
        }

        void OnPlayOrPause(object sender, RoutedEventArgs args) {
            PlayOrPause();
        }

        void PlayOrPause() {
            viewModel.PlaybackViewModel.PlayOrPause();
        }

        public void HScrollPointerWheelChanged(object sender, PointerWheelEventArgs args) {
            hScroll.By(-HScrollBar.SmallChange * args.Delta.Y, SmoothViewport.IsWheelStep(args.Delta.Y));
        }

        public void VScrollPointerWheelChanged(object sender, PointerWheelEventArgs args) {
            vScroll.By(-VScrollBar.SmallChange * args.Delta.Y, SmoothViewport.IsWheelStep(args.Delta.Y));
        }

        public void TimelinePointerWheelChanged(object sender, PointerWheelEventArgs args) {
            var control = (Control)sender;
            var position = args.GetCurrentPoint((Visual)sender).Position;
            var size = control.Bounds.Size;
            position = position.WithX(position.X / size.Width).WithY(position.Y / size.Height);
            xZoom.By(position, 0.1 * args.Delta.Y, SmoothViewport.IsWheelStep(args.Delta.Y));
        }

        public void ViewScalerPointerWheelChanged(object sender, PointerWheelEventArgs args) {
            trackHeight.By(Math.Sign(args.Delta.Y) * ViewConstants.TrackHeightDelta, SmoothViewport.IsWheelStep(args.Delta.Y));
        }

        public void TimelinePointerPressed(object sender, PointerPressedEventArgs args) {
            var control = (Control)sender;
            var point = args.GetCurrentPoint(control);
            if (point.Properties.IsLeftButtonPressed) {
                args.Pointer.Capture(control);
                viewModel.TracksViewModel.PointToLineTick(point.Position, out int left, out int right);
                viewModel.PlaybackViewModel.MovePlayPos(left);
            } else if (point.Properties.IsRightButtonPressed) {
                isSelectingRange = true;
                rangeSelectDragged = false;
                rangeSelectStartPoint = point.Position;
                viewModel.RefreshTimelineContextMenu(viewModel.TracksViewModel.PointToTick(point.Position));
            }
        }

        public void TimelinePointerMoved(object sender, PointerEventArgs args) {
            var control = (Control)sender;
            var point = args.GetCurrentPoint(control);
            if (point.Properties.IsLeftButtonPressed) {
                viewModel.TracksViewModel.PointToLineTick(point.Position, out int left, out int right);
                viewModel.PlaybackViewModel.MovePlayPos(left);
            } else if (point.Properties.IsRightButtonPressed && isSelectingRange) {
                double dx = Math.Abs(point.Position.X - rangeSelectStartPoint.X);
                if (dx >= RangeSelectThreshold) {
                    rangeSelectDragged = true;
                    UpdateRangeSelection(point.Position);
                }
            }
            Cursor = null;
        }

        public void TimelinePointerReleased(object sender, PointerReleasedEventArgs args) {
            if (isSelectingRange && args.InitialPressMouseButton == MouseButton.Right) {
                isSelectingRange = false;
                var control = (Control)sender;
                var point = args.GetCurrentPoint(control);
                double dx = Math.Abs(point.Position.X - rangeSelectStartPoint.X);
                if (dx >= RangeSelectThreshold) {
                    rangeSelectDragged = true;
                    UpdateRangeSelection(point.Position);
                }
            }
            args.Pointer.Capture(null);
        }

        public void TimelineContextMenuOpening(object sender, CancelEventArgs args) {
            if (rangeSelectDragged) {
                rangeSelectDragged = false;
                args.Cancel = true;
            }
        }

        public void TimelineDoubleTapped(object sender, TappedEventArgs args) {
            DocManager.Inst.ExecuteCmd(new SetRangeSelectionNotification(0, 0));
        }

        private void UpdateRangeSelection(Point currentPoint) {
            var tracksVm = viewModel.TracksViewModel;
            tracksVm.PointToLineTick(rangeSelectStartPoint, out int startLeft, out int startRight);
            tracksVm.PointToLineTick(currentPoint, out int endLeft, out int endRight);
            int left = Math.Min(startLeft, endLeft);
            int right = Math.Max(startRight, endRight);
            DocManager.Inst.ExecuteCmd(new SetRangeSelectionNotification(left, right));
        }

        public void PartsCanvasPointerPressed(object sender, PointerPressedEventArgs args) {
            var control = (Control)sender;
            var point = args.GetCurrentPoint(control);
            var sourceControl = args.Source as Control;
            var hitPartControl = sourceControl?.FindAncestorOfType<PartControl>(includeSelf: true);

            if (partEditState != null) {
                return;
            }
            if (point.Properties.IsLeftButtonPressed) {
                if (args.KeyModifiers == cmdKey) {
                    partEditState = new PartSelectionEditState(control, viewModel, SelectionBox);
                    Cursor = ViewConstants.cursorCross;
                } else if (pianoRoll != null && control is PartsCanvas partsCanvas
                    && partsCanvas.HitPianoRollViewportHandle(point.Position)) {
                    // The piano roll's view can span parts and the space between them.
                    partEditState = new PianoRollViewportDragState(control, viewModel, pianoRoll.ViewModel.NotesViewModel);
                    Cursor = HandCursors.Grabbing;
                } else if (hitPartControl == null) {
                    // Clicked empty canvas — equivalent to old `hitControl == control`
                    viewModel.TracksViewModel.DeselectParts();
                    var partId = viewModel.TracksViewModel.MaybeAddPart(point.Position);
                    if (partId is Guid addedPartId) {
                        partEditState = new PartMoveEditState(control, viewModel, addedPartId);
                        Cursor = ViewConstants.cursorSizeAll;
                    }
                } else {
                    // Clicked on a part
                    bool fadein = false;
                    bool fadeout = false;
                    if (hitPartControl.IsWavePart && point.Position.Y < hitPartControl.Bounds.Top + 6) {
                        var fadePos = hitPartControl.Bounds.Left + hitPartControl.FadeIn;
                        fadein = fadePos < point.Position.X && point.Position.X < fadePos + 6;
                        fadePos = hitPartControl.Bounds.Left + hitPartControl.FadeOut;
                        fadeout = fadePos - 6 < point.Position.X && point.Position.X < fadePos;
                    }
                    bool skip = point.Position.X < hitPartControl.Bounds.Left + ViewConstants.ResizeMargin;
                    bool trim = point.Position.X > hitPartControl.Bounds.Right - ViewConstants.ResizeMargin;
                    if (!DocManager.Inst.ProjectDoc.TryGetPart(hitPartControl.PartId, out var hitPart)) {
                        return;
                    }
                    if (fadein && hitPart is Core.Doc.WavePartDoc) {
                        partEditState = new PartFadeInState(control, viewModel, hitPart.Id);
                        Cursor = ViewConstants.cursorSizeWE;
                    } else if (fadeout && hitPart is Core.Doc.WavePartDoc) {
                        partEditState = new PartFadeOutState(control, viewModel, hitPart.Id);
                        Cursor = ViewConstants.cursorSizeWE;
                    } else if (skip) {
                        partEditState = new PartResizeEditState(control, viewModel, hitPart.Id, true);
                        Cursor = ViewConstants.cursorSizeWE;
                    } else if (trim) {
                        partEditState = new PartResizeEditState(control, viewModel, hitPart.Id);
                        Cursor = ViewConstants.cursorSizeWE;
                    } else {
                        partEditState = new PartMoveEditState(control, viewModel, hitPart.Id);
                        Cursor = ViewConstants.cursorSizeAll;
                    }
                }
            } else if (point.Properties.IsRightButtonPressed) {
                if (hitPartControl != null) {
                    var doc = DocManager.Inst.ProjectDoc;
                    if (!doc.TryGetPart(hitPartControl.PartId, out var hitPart)) {
                        return;
                    }
                    if (!viewModel.TracksViewModel.SelectedPartIds.Contains(hitPart.Id)) {
                        viewModel.TracksViewModel.DeselectParts();
                        viewModel.TracksViewModel.SelectPart(hitPart.Id);
                    }
                    if (PartsContextMenu != null && viewModel.TracksViewModel.SelectedPartIds.Count > 0) {
                        var menuArgs = new PartsContextMenuArgs {
                            Part = hitPart,
                            PartDeleteCommand = viewModel.PartDeleteCommand,
                            PartGotoFileCommand = PartGotoFileCommand,
                            PartReplaceAudioCommand = PartReplaceAudioCommand,
                            PartRenameCommand = PartRenameCommand,
                            PartMergeCommand = PartMergeCommand,
                            PartSplitCommand = PartSplitCommand
                        };

                        PartsContextMenu.DataContext = menuArgs;
                        shouldOpenPartsContextMenu = true;
                    }
                } else {
                    viewModel.TracksViewModel.DeselectParts();
                }
            } else if (point.Properties.IsMiddleButtonPressed) {
                partEditState = new PartPanningState(control, viewModel);
                Cursor = ViewConstants.cursorHand;
            }
            if (partEditState != null) {
                partEditState.Begin(point.Pointer, point.Position);
                partEditState.Update(point.Pointer, point.Position);
            }
        }

        public void PartsCanvasPointerMoved(object sender, PointerEventArgs args) {
            var control = (Control)sender;
            var point = args.GetCurrentPoint(control);
            if (partEditState != null) {
                partEditState.Update(point.Pointer, point.Position);
                return;
            }
            var sourceControl = args.Source as Control;
            var hitPartControl = sourceControl?.FindAncestorOfType<PartControl>(includeSelf: true);
            var partsCanvas = control as PartsCanvas;
            partsCanvas?.HoverPianoRollViewport(point.Position);
            if (pianoRoll != null && partsCanvas != null && partsCanvas.HitPianoRollViewportHandle(point.Position)) {
                Cursor = HandCursors.Grab;
            } else if (hitPartControl != null) {
                bool fadein = false;
                bool fadeout = false;
                if (hitPartControl.IsWavePart && point.Position.Y < hitPartControl.Bounds.Top + 6) {
                    var fadePos = hitPartControl.Bounds.Left + hitPartControl.FadeIn;
                    fadein = fadePos < point.Position.X && point.Position.X < fadePos + 6;
                    fadePos = hitPartControl.Bounds.Left + hitPartControl.FadeOut;
                    fadeout = fadePos - 6 < point.Position.X && point.Position.X < fadePos;
                }
                bool skip = point.Position.X < hitPartControl.Bounds.Left + ViewConstants.ResizeMargin;
                bool trim = point.Position.X > hitPartControl.Bounds.Right - ViewConstants.ResizeMargin;
                if (fadein || fadeout) {
                    Cursor = ViewConstants.cursorHand;
                } else if (skip || trim) {
                    Cursor = ViewConstants.cursorSizeWE;
                } else {
                    Cursor = null;
                }
            } else {
                Cursor = null;
            }
        }

        public void PartsCanvasPointerExited(object sender, PointerEventArgs args) {
            // The hover cursor is set on the window; reset it when leaving the canvas from a part edge,
            // otherwise it stays visible wherever nothing overrides it (e.g. around open popups).
            if (partEditState == null) {
                Cursor = null;
            }
            (sender as PartsCanvas)?.HoverPianoRollViewport(null);
        }

        public void PartsCanvasPointerReleased(object sender, PointerReleasedEventArgs args) {
            if (partEditState?.MouseButton != args.InitialPressMouseButton) {
                return;
            }
            var control = (Control)sender;
            var point = args.GetCurrentPoint(control);
            partEditState.End(point.Pointer, point.Position);
            partEditState = null;
            Cursor = null;
        }

        public async void PartsCanvasDoubleTapped(object sender, TappedEventArgs args) {
            if (sender is not Canvas canvas) {
                return;
            }
            
            var point = args.GetPosition(canvas);
            var visuals = canvas.GetVisualsAt(point);
            var hitPartControl = visuals
                .Select(v => v.FindAncestorOfType<PartControl>(includeSelf: true))
                .FirstOrDefault(pc => pc != null);    
            if (hitPartControl?.IsVoicePart == true) {
                if (!DocManager.Inst.ProjectDoc.TryGetVoicePart(hitPartControl.PartId, out _)) {
                    return;
                }
                if (pianoRoll == null) {
                    LoadingWindow.BeginLoading(this);

                    var model = await Task.Run<PianoRollViewModel>(() => new PianoRollViewModel());

                    // Let's attach when needed to avoid startup slowdowns
                    pianoRoll = new PianoRoll(model) {
                        MainWindow = this
                    };

                    if (Preferences.Default.DetachPianoRoll) {
                        viewModel.ShowPianoRoll = false;
                        pianoRollWindow = new(pianoRoll);
                    } else {
                        PianoRollContainer.Content = pianoRoll;
                    }

                    await Task.Run(() =>
                        pianoRoll.InitializePianoRollWindowAsync()
                    );
                    LoadingWindow.EndLoading();

                    pianoRoll.ViewModel.PlaybackViewModel = viewModel.PlaybackViewModel;
                }
                if (pianoRollWindow != null) {
                    pianoRollWindow.Show();
                    pianoRollWindow.Activate();
                } else {
                    viewModel.ShowPianoRoll = true;
                    pianoRoll.Focus();
                }
                int tick = viewModel.TracksViewModel.PointToTick(args.GetPosition(canvas));
                DocManager.Inst.ExecuteCmd(new LoadPartNotification(hitPartControl.PartId, tick));
            }
        }

        public void SetPianoRollAttachment() {
            if (pianoRoll == null) {
                return;
            }
            if (Preferences.Default.DetachPianoRoll) {
                PianoRollContainer.Content = null;
                viewModel.ShowPianoRoll = false;
                if (pianoRollWindow == null) {
                    pianoRollWindow = new(pianoRoll);
                    pianoRollWindow.Show();
                }
            } else {
                pianoRollWindow?.ForceClose();
                pianoRollWindow = null;
                PianoRollContainer.Content = pianoRoll;
                viewModel.ShowPianoRoll = true;
            }
        }

        public void MainPagePointerWheelChanged(object sender, PointerWheelEventArgs args) {
            var delta = args.Delta;
            if (args.KeyModifiers == KeyModifiers.None || args.KeyModifiers == KeyModifiers.Shift) {
                if (args.KeyModifiers == KeyModifiers.Shift) {
                    delta = new Vector(delta.Y, delta.X);
                }
                if (delta.X != 0) {
                    hScroll.By(-HScrollBar.SmallChange * delta.X, SmoothViewport.IsWheelStep(delta.X));
                }
                if (delta.Y != 0) {
                    vScroll.By(-VScrollBar.SmallChange * delta.Y, SmoothViewport.IsWheelStep(delta.Y));
                }
            } else if (args.KeyModifiers == KeyModifiers.Alt) {
                ViewScalerPointerWheelChanged(VScaler, args);
            } else if (args.KeyModifiers == cmdKey) {
                TimelinePointerWheelChanged(TimelineCanvas, args);
            }
            if (partEditState != null) {
                var point = args.GetCurrentPoint(partEditState.control);
                partEditState.Update(point.Pointer, point.Position);
            }
        }

        public void PartsContextMenuOpening(object sender, CancelEventArgs args) {
            if (shouldOpenPartsContextMenu) {
                shouldOpenPartsContextMenu = false;
            } else {
                args.Cancel = true;
            }
        }

        public void PartsContextMenuClosing(object sender, CancelEventArgs args) {
            if (PartsContextMenu != null) {
                PartsContextMenu.DataContext = null;
            }
        }

        void RenamePart(Core.Doc.PartDoc part) {
            var dialog = new TypeInDialog();
            dialog.Title = ThemeManager.GetString("context.part.rename");
            dialog.SetText(part.Name);
            dialog.onFinish = name => {
                if (!string.IsNullOrWhiteSpace(name) && name != part.Name) {
                    DocManager.Inst.StartUndoGroup("command.part.edit");
                    DocManager.Inst.ExecuteCmd(new RenamePartCommand(part.Id, name));
                    DocManager.Inst.EndUndoGroup();
                }
            };
            dialog.ShowDialog(this);
        }

        void GotoFile(Core.Doc.PartDoc part) {
            //View the location of the audio file in explorer if the part is a wave part
            if (part is Core.Doc.WavePartDoc wavePart && !string.IsNullOrEmpty(wavePart.FilePath)) {
                try {
                    OS.GotoFile(wavePart.FilePath);
                } catch (Exception e) {
                    DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
                }
            }
        }

        async void ReplaceAudio(Core.Doc.PartDoc part) {
            var file = await FilePicker.OpenFileAboutProject(
                this, "context.part.replaceaudio", FilePicker.AudioFiles);
            if (file == null) {
                return;
            }
            var doc = DocManager.Inst.ProjectDoc;
            string name = Path.GetFileName(file);
            var wavePartDoc = Core.Audio.WavePartRuntime.Prepare(new WavePartDoc(
                Id: Guid.NewGuid(),
                Name: name,
                Comment: string.Empty,
                TrackNo: part.TrackNo,
                Position: part.Position,
                Duration: 0,
                FilePath: file,
                RelativePath: string.Empty,
                FileDurationMs: 0,
                Skip: 0,
                Trim: 0,
                FadeIn: 0,
                FadeOut: 0), doc);
            DocManager.Inst.StartUndoGroup("command.import.audio");
            DocManager.Inst.ExecuteCmd(new ReplacePartCommand(part.Id, wavePartDoc));
            DocManager.Inst.EndUndoGroup();
        }

        /// <summary>Runs one transcription pass. Throws on cancellation or a missing GAME/RMVPE package.</summary>
        public void OnWelcomeRecovery(object sender, RoutedEventArgs args) {
            viewModel.OpenProject(new string[] { viewModel.RecoveryPath });
            viewModel.Page = 1;
        }

        void MergePart(Core.Doc.PartDoc part) {
            var doc = DocManager.Inst.ProjectDoc;
            var selectedIds = viewModel.TracksViewModel.SelectedPartIds;
            var selectedParts = doc.Parts.Where(p => selectedIds.Contains(p.Id)).ToList();
            if (!selectedParts.All(p => p.TrackNo == part.TrackNo)) {
                _ = MessageBox.Show(
                    this,
                    ThemeManager.GetString("dialogs.merge.multitracks"),
                    ThemeManager.GetString("dialogs.merge.caption"),
                    MessageBox.MessageBoxButtons.Ok);
                return;
            }
            if (selectedParts.Count <= 1) { return; }
            var voiceParts = new List<Core.Doc.VoicePartDoc>(selectedParts.Count);
            foreach (var p in selectedParts) {
                if (p is Core.Doc.VoicePartDoc vp) {
                    voiceParts.Add(vp);
                } else {
                    return;
                }
            }
            var mergedPart = voiceParts.Aggregate((merging, nextup) => {
                string newComment = merging.Comment + nextup.Comment;
                var (leftPart, rightPart) = (merging.Position < nextup.Position) ? (merging, nextup) : (nextup, merging);
                int newPosition = leftPart.Position;
                int newDuration = Math.Max(leftPart.End, rightPart.End) - newPosition;
                int deltaPos = rightPart.Position - leftPart.Position;
                var mergedNotes = leftPart.Notes
                    .Concat(rightPart.Notes.Select(n => n with { Id = Guid.NewGuid(), Position = n.Position + deltaPos }))
                    .OrderBy(n => n.Position)
                    .ThenBy(n => n.Tone)
                    .ToImmutableArray();
                return new Core.Doc.VoicePartDoc(
                    Id: Guid.NewGuid(),
                    Name: part.Name,
                    Comment: newComment,
                    TrackNo: part.TrackNo,
                    Position: newPosition,
                    Duration: newDuration,
                    Notes: mergedNotes);
            });
            DocManager.Inst.StartUndoGroup("command.part.edit");
            for (int i = selectedParts.Count - 1; i >= 0; i--) {
                DocManager.Inst.ExecuteCmd(new RemovePartCommand(selectedParts[i].Id));
            }
            DocManager.Inst.ExecuteCmd(new AddPartCommand(mergedPart));
            DocManager.Inst.EndUndoGroup();
        }
        async Task SplitPart(Core.Doc.PartDoc part) {
            int tick = DocManager.Inst.playPosTick;
            if (part.Position >= tick || part.End <= tick) return;
            if (part is not Core.Doc.VoicePartDoc vp) return;
            var notesInTheWay = vp.Notes.Where(n => (n.Position < tick - vp.Position) && (n.End > tick - vp.Position)).ToList();
            if (notesInTheWay.Count > 0) {
                var res = await MessageBox.Show(
                    this,
                    ThemeManager.GetString("dialogs.splitpart.intheway"),
                    ThemeManager.GetString("dialogs.splitpart.caption"),
                    MessageBox.MessageBoxButtons.YesNo);
                if (res == MessageBox.MessageBoxResult.No) { return; }
                do {
                    tick = vp.Position + notesInTheWay.Max(n => n.End);
                    notesInTheWay = vp.Notes.Where(n => (n.Position < tick - vp.Position) && (n.End > tick - vp.Position)).ToList();
                } while (notesInTheWay.Count > 0);
            }

            static System.Collections.Immutable.ImmutableArray<Core.Doc.NoteDoc> GetNotes(
                System.Collections.Immutable.ImmutableArray<Core.Doc.NoteDoc> notes, int relTick, bool after) => after
                ? notes.Where(n => n.Position >= relTick).Select(n => n with { Id = Guid.NewGuid(), Position = n.Position - relTick }).ToImmutableArray()
                : notes.Where(n => n.Position < relTick).Select(n => n with { Id = Guid.NewGuid() }).ToImmutableArray();

            int splitRel = tick - vp.Position;
            var firstPart = new Core.Doc.VoicePartDoc(
                Id: Guid.NewGuid(),
                Name: vp.Name + "-1",
                Comment: vp.Comment,
                TrackNo: vp.TrackNo,
                Position: vp.Position,
                Duration: tick - vp.Position,
                Notes: GetNotes(vp.Notes, splitRel, after: false));
            var secondPart = new Core.Doc.VoicePartDoc(
                Id: Guid.NewGuid(),
                Name: vp.Name + "-2",
                Comment: vp.Comment,
                TrackNo: vp.TrackNo,
                Position: tick,
                Duration: vp.End - tick,
                Notes: GetNotes(vp.Notes, splitRel, after: true));

            DocManager.Inst.StartUndoGroup();
            DocManager.Inst.ExecuteCmd(new RemovePartCommand(vp.Id));
            DocManager.Inst.ExecuteCmd(new AddPartCommand(firstPart));
            DocManager.Inst.ExecuteCmd(new AddPartCommand(secondPart));
            DocManager.Inst.EndUndoGroup();
        }
        public async void OnWelcomeRecent(object sender, PointerPressedEventArgs args) {
            if (sender is StackPanel panel &&
                panel.DataContext is RecentFileInfo fileInfo) {
                if (!DocManager.Inst.ChangesSaved && !await AskIfSaveAndContinue()) {
                    return;
                }
                viewModel.OpenRecent(fileInfo.PathName);
            }
        }

        public async void OnWelcomeTemplate(object sender, PointerPressedEventArgs args) {
            if (sender is StackPanel panel &&
                panel.DataContext is RecentFileInfo fileInfo) {
                if (!DocManager.Inst.ChangesSaved && !await AskIfSaveAndContinue()) {
                    return;
                }
                viewModel.OpenTemplate(fileInfo.PathName);
            }
        }

        public void WindowClosing(object? sender, WindowClosingEventArgs e) {
            if (forceClose || DocManager.Inst.ChangesSaved) {
                if (Preferences.Default.ClearCacheOnQuit) {
                    Log.Information("Clearing cache...");
                    PathManager.Inst.ClearCache();
                    Log.Information("Cache cleared.");
                }
                PlaybackManager.Inst.StopPlayback();
                Preferences.Default.MainWindowSize.Set(Width, Height, Position.X, Position.Y, (int)WindowState);
                Preferences.Default.RecoveryPath = string.Empty;
                Preferences.Save();
                return;
            }
            e.Cancel = true;
            AskIfSaveAndContinue().ContinueWith(t => {
                if (!t.Result) {
                    return;
                }
                pianoRollWindow?.Close();
                forceClose = true;
                Close();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private async Task<bool> AskIfSaveAndContinue() {
            var result = await MessageBox.Show(
                this,
                ThemeManager.GetString("dialogs.exitsave.message"),
                ThemeManager.GetString("dialogs.exitsave.caption"),
                MessageBox.MessageBoxButtons.YesNoCancel);
            switch (result) {
                case MessageBox.MessageBoxResult.Yes:
                    return await Save();
                case MessageBox.MessageBoxResult.No:
                    return true; // Continue.
                default:
                    return false; // Cancel.
            }
        }

        public void OnNext(UCommand cmd, bool isUndo) {
            if (cmd is ErrorMessageNotification notif) {
                MessageBox.ShowError(this, notif.e, notif.message, true);
            } else if (cmd is ToastNotification toast) {
                if (toast.windowType == "Pianoroll" && pianoRollWindow != null) {
                    if (pianoRollWindow.Toast(toast)) return;
                }
                notificationManager.Show(ToastControl.GetNotification(toast, this));
            }
        }
    }
}
