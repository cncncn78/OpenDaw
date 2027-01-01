using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenUtau.App.Controls;
using OpenUtau.App.ViewModels;
using OpenUtau.App.Views;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.UiTest {
    /// <summary>
    /// Headless checks for OpenDaw's three track kinds and the instrument
    /// workflow: add/select an instrument, source-type labels, flags dialog and
    /// the note-expression list exposed to instrument notes.
    /// </summary>
    public class InstrumentTrackUiTest {
        static void WithMainWindow(string name, Action<MainWindow> test) {
            HeadlessUi.Run(() => {
                MainWindowTest.InitCore();
                HeadlessUi.Errors.Clear();
                var window = new MainWindow { Width = 1280, Height = 800 };
                try {
                    window.Show();
                    window.InitProject();
                    HeadlessUi.Flush();
                    test(window);
                    HeadlessUi.Flush();
                    // The piano roll's first visual tree build produces transient
                    // binding warnings while its PlaybackViewModel / search VM are
                    // being attached (the real app logs them as console warnings,
                    // not errors). They are unrelated to instrument tracks and are
                    // already present in the upstream piano roll; filter them so the
                    // test still fails on any other binding error.
                    static bool KnownPianoRollBootstrapBinding(string error) =>
                        error.Contains("PlaybackViewModel.Resolution")
                        || error.Contains("PlaybackViewModel.ShowPlayPosHighlight")
                        || error.Contains("PlaybackViewModel.IsPlaying")
                        || error.Contains("SearchNoteViewModel");
                    var errors = HeadlessUi.Errors.Snapshot()
                        .Where(error => !KnownPianoRollBootstrapBinding(error))
                        .ToList();
                    Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
                } finally {
                    HeadlessUi.Flush();
                    HeadlessUi.SaveScreenshot(window, name);
                    window.Close();
                }
            });
        }

        static MainWindowViewModel ViewModelOf(Window window) => Assert.IsType<MainWindowViewModel>(window.DataContext);

        static void Click(Window window, Control target) {
            var center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window);
            Assert.NotNull(center);
            window.MouseDown(center.Value, MouseButton.Left);
            window.MouseUp(center.Value, MouseButton.Left);
            HeadlessUi.Flush();
        }

        static void AssertHasSize(Control? control) {
            Assert.NotNull(control);
            Assert.True(control.IsEffectivelyVisible, $"{control} is not visible");
            Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0, $"{control} has no size");
        }

        [Fact]
        public void WelcomeShowsOpenDawBranding() {
            WithMainWindow("opendaw-welcome", window => {
                var viewModel = ViewModelOf(window);
                Assert.Equal(0, viewModel.Page);
                var texts = window.GetVisualDescendants().OfType<TextBlock>()
                    .Select(block => block.Text ?? string.Empty).ToList();
                Assert.Contains("OpenDaw", texts);
                Assert.Contains(texts, text => text.Contains("DAW × OpenUtau"));
            });
        }

        [Fact]
        public void NewProjectHasThreeTrackKinds() {
            WithMainWindow("opendaw-three-track-kinds", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();

                var project = DocManager.Inst.Project;
                Assert.Equal(3, project.tracks.Count);
                Assert.Equal(UTrackType.Audio, project.tracks[0].TrackType);
                Assert.Equal(UTrackType.Vocal, project.tracks[1].TrackType);
                Assert.Equal(UTrackType.Instrument, project.tracks[2].TrackType);
                Assert.Equal("Audio 1", project.tracks[0].TrackName);
                Assert.Equal("Vocal 1", project.tracks[1].TrackName);
                Assert.Equal("Instrument 1", project.tracks[2].TrackName);
                Assert.Equal(InstrumentManager.DefaultInstrumentId, project.tracks[2].InstrumentId);

                var headers = window.GetVisualDescendants().OfType<TrackHeader>().ToList();
                Assert.Equal(3, headers.Count);
                Assert.All(headers, header => AssertHasSize(header));
                var audioVm = Assert.IsType<TrackHeaderViewModel>(headers[0].DataContext);
                var vocalVm = Assert.IsType<TrackHeaderViewModel>(headers[1].DataContext);
                var instrumentVm = Assert.IsType<TrackHeaderViewModel>(headers[2].DataContext);
                Assert.True(audioVm.IsAudio);
                Assert.False(audioVm.IsVocal);
                Assert.True(vocalVm.IsVocal);
                Assert.True(instrumentVm.IsInstrument);
                Assert.Equal("AUDIO", audioVm.TrackTypeShort);
                Assert.Equal("VOX", vocalVm.TrackTypeShort);
                Assert.Equal("INST", instrumentVm.TrackTypeShort);

                // Instrument rows occupy the same slots a vocal track uses for
                // singer / phonemizer / renderer.
                Assert.True(instrumentVm.IsInstrumentVisible);
                Assert.True(instrumentVm.IsSourceVisible);
                Assert.True(instrumentVm.IsFlagsVisible);
                Assert.False(instrumentVm.IsSingerVisible);
                Assert.False(instrumentVm.IsPhonemizerVisible);
                Assert.Contains("BUILT-IN", instrumentVm.InstrumentSourceLabel);
                Assert.Equal(InstrumentManager.Inst.Default.Name, instrumentVm.InstrumentName);
                Assert.Equal("Flags: default", instrumentVm.InstrumentFlagsSummary);
                // Audio tracks show their type badge and no singer rows.
                Assert.False(audioVm.IsSingerVisible);
                Assert.True(audioVm.IsAudioInfoVisible);

                // Four add-track buttons exist (audio, vocal, instrument, effects).
                var adder = window.GetVisualDescendants().OfType<TrackAdder>().SingleOrDefault();
                Assert.NotNull(adder);
                var addButtons = adder!.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Classes.Contains("trackAdd")).ToList();
                Assert.Equal(4, addButtons.Count);
            });
        }

        [Fact]
        public void InstrumentFlyoutListsSourceTypesAndSelects() {
            WithMainWindow("opendaw-instrument-flyout-main", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var track = DocManager.Inst.Project.tracks[2];
                var headers = window.GetVisualDescendants().OfType<TrackHeader>().ToList();
                var instrumentHeader = headers[2];
                var instrumentButton = instrumentHeader.FindControl<Button>("InstrumentButton");
                Assert.NotNull(instrumentButton);
                Click(window, instrumentButton!);

                var flyout = window.GetVisualDescendants().OfType<InstrumentFlyout>().SingleOrDefault();
                Assert.NotNull(flyout);
                var flyoutVm = Assert.IsType<InstrumentFlyoutViewModel>(flyout!.DataContext);
                Assert.Contains(flyoutVm.Tiles, tile => tile.Name == "Velvet EP" && tile.IsPlayable && tile.SourceLabel == "BUILT-IN");
                Assert.Contains(flyoutVm.Tiles, tile => tile.Name == "Nova Saw" && tile.Instrument.SourceType == InstrumentSourceType.Builtin);
                // The filters expose the sound source type, including VST3.
                Assert.Contains(flyoutVm.Filters, filter => filter.Label.StartsWith("Built-in"));
                Assert.Contains(flyoutVm.Filters, filter => filter.Label.StartsWith("VST3"));

                // A VST3 entry is either a hosted instrument (installed in the
                // Instruments folder) or an unplayable effect/unsupported entry; it
                // must carry its source type either way and never lie about playability.
                var pluginTile = flyoutVm.Tiles.FirstOrDefault(tile => tile.Instrument.SourceType == InstrumentSourceType.VST3);
                if (pluginTile != null) {
                    Assert.Equal("VST3", pluginTile.SourceLabel);
                    if (pluginTile.IsPlayable) {
                        Assert.Contains("hosted", pluginTile.Instrument.StatusLabel);
                    } else {
                        Assert.False(pluginTile.IsPlayable);
                    }
                }

                // Search narrows the list just like the singer flyout.
                flyoutVm.SearchText = "nova";
                HeadlessUi.Flush();
                Assert.Contains(flyoutVm.Tiles, tile => tile.Name == "Nova Saw");
                Assert.DoesNotContain(flyoutVm.Tiles, tile => tile.Name == "Velvet EP");
                flyoutVm.SearchText = string.Empty;
                HeadlessUi.Flush();
                // The flyout lives in its own popup top level, so capture that
                // top level rather than the main window behind it.
                var flyoutRoot = TopLevel.GetTopLevel(flyout);
                if (flyoutRoot != null) {
                    HeadlessUi.SaveScreenshot(flyoutRoot, "opendaw-instrument-flyout");
                }

                // Selecting a playable built-in changes the track and closes the flyout.
                var novaTile = flyoutVm.Tiles.First(tile => tile.Name == "Nova Saw");
                flyoutVm.Select(novaTile);
                HeadlessUi.Flush();
                Assert.Equal("builtin.nova-saw", track.InstrumentId);
                var updatedVm = Assert.IsType<TrackHeaderViewModel>(instrumentHeader.DataContext);
                Assert.Equal("Nova Saw", updatedVm.InstrumentName);
                Assert.Contains("BUILT-IN", updatedVm.InstrumentSourceLabel);
                Assert.Contains("Lead", updatedVm.InstrumentSourceLabel);
            });
        }

        [Fact]
        public void InstrumentSettingsDialogEditsFlagsAndSyncsSliders() {
            WithMainWindow("opendaw-instrument-settings-main", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var track = DocManager.Inst.Project.tracks[2];

                var dialog = new InstrumentSettingsDialog(track);
                dialog.Show();
                HeadlessUi.Flush();
                try {
                    var dialogVm = Assert.IsType<InstrumentSettingsViewModel>(dialog.DataContext);
                    Assert.Equal("Velvet EP", dialogVm.InstrumentName);
                    Assert.Contains("BUILT-IN", dialogVm.InstrumentBadge);
                    HeadlessUi.SaveScreenshot(dialog, "opendaw-instrument-settings");

                    // Typing the original flag syntax updates the sliders.
                    dialogVm.FlagsText = "g-20 B35 H40 A120 D30 V25";
                    HeadlessUi.Flush();
                    Assert.Equal(-20, dialogVm.G, 3);
                    Assert.Equal(35, dialogVm.B, 3);
                    Assert.Equal(40, dialogVm.H, 3);
                    Assert.Equal(120, dialogVm.A, 3);
                    Assert.Equal(30, dialogVm.D, 3);
                    Assert.Equal(25, dialogVm.V, 3);

                    // Moving a slider updates the flag string back.
                    dialogVm.G = 10;
                    HeadlessUi.Flush();
                    Assert.Contains("g10", dialogVm.FlagsText);

                    dialogVm.FlagsText = "g-20 B35 H40 A120 D30 V25";
                    HeadlessUi.Flush();
                    dialogVm.Apply();
                    HeadlessUi.Flush();
                    Assert.Equal("g-20 B35 H40 A120 D30 V25", track.InstrumentFlags);
                    var headerVm = Assert.IsType<TrackHeaderViewModel>(window.GetVisualDescendants().OfType<TrackHeader>().ElementAt(2).DataContext);
                    Assert.Contains("g-20", headerVm.InstrumentFlagsSummary);
                } finally {
                    dialog.Close();
                    HeadlessUi.Flush();
                }
            });
        }

        static string? FindDemoProject() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null) {
                var candidate = System.IO.Path.Combine(dir.FullName, "demo", "OpenDaw-Demo.ustx");
                if (System.IO.File.Exists(candidate)) {
                    return candidate;
                }
                dir = dir.Parent;
            }
            return null;
        }

        [Fact]
        public void DemoPartOpensInPianoRollWithCurves() {
            WithMainWindow("opendaw-demo-pianoroll-main", window => {
                var demo = FindDemoProject();
                Assert.False(string.IsNullOrEmpty(demo));
                var viewModel = ViewModelOf(window);
                Core.Util.Preferences.Default.DetachPianoRoll = false;
                viewModel.OpenProject(new[] { demo! });
                viewModel.Page = 1;
                HeadlessUi.Flush();
                HeadlessUi.SaveScreenshot(window, "opendaw-demo-timeline");

                // Find the EP part on the first Instrument track (trackNo 2).
                Control? epPart = null;
                foreach (var visual in window.GetVisualDescendants()) {
                    if (visual.GetType().Name != "PartControl") {
                        continue;
                    }
                    var part = visual.GetType().GetField("part")?.GetValue(visual) as UPart;
                    if (part is UVoicePart && part.trackNo == 2) {
                        epPart = visual as Control;
                        break;
                    }
                }
                Assert.NotNull(epPart);
                var center = epPart!.TranslatePoint(new Point(epPart.Bounds.Width / 2, epPart.Bounds.Height / 2), window);
                Assert.NotNull(center);
                window.MouseDown(center.Value, MouseButton.Left);
                window.MouseUp(center.Value, MouseButton.Left);
                System.Threading.Thread.Sleep(60);
                window.MouseDown(center.Value, MouseButton.Left);
                window.MouseUp(center.Value, MouseButton.Left);
                HeadlessUi.Flush();

                PianoRoll? pianoRoll = null;
                for (int i = 0; i < 80 && pianoRoll?.ViewModel.NotesViewModel.Part == null; ++i) {
                    HeadlessUi.Flush();
                    System.Threading.Thread.Sleep(50);
                    pianoRoll = window.GetVisualDescendants().OfType<PianoRoll>().FirstOrDefault();
                }
                HeadlessUi.Flush();
                Assert.NotNull(pianoRoll);
                var partVm = pianoRoll!.ViewModel.NotesViewModel;
                Assert.NotNull(partVm.Part);
                Assert.Equal(2, partVm.Part!.trackNo);
                // The demo part has both drawn pitch deviation and dynamics curves.
                Assert.Contains(partVm.Part.curves, curve => curve.abbr == OpenUtau.Core.Format.Ustx.PITD);
                Assert.Contains(partVm.Part.curves, curve => curve.abbr == OpenUtau.Core.Format.Ustx.DYN);
                // Chord tones share a start position on the EP track. They are
                // polyphonic overlaps, not errors: the notes canvas must paint them
                // with the normal note brush instead of the grey error colour.
                Assert.Contains(partVm.Part.notes.GroupBy(n => n.position), group => group.Count() > 1);
                Assert.All(partVm.Part.notes, note => {
                    Assert.False(note.Error, $"overlapping instrument note {note.tone} at {note.position} must not be an error");
                    Assert.False(note.OverlapError, $"overlapping instrument note {note.tone} at {note.position} must not set OverlapError");
                });
                HeadlessUi.SaveScreenshot(window, "opendaw-demo-pianoroll");
            });
        }

        [Fact]
        public void InstrumentNotesExposeTuningExpressionsAndHideVocalFields() {
            HeadlessUi.Run(() => {
                MainWindowTest.InitCore();
                HeadlessUi.Errors.Clear();
                var project = MainWindowTest.CreateProjectWithTracks();
                var track = project.tracks[2];
                track.InstrumentId = "builtin.nova-saw";
                track.InstrumentFlags = "g0";
                var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Lead" };
                var note = project.CreateNote(69, 0, 480);
                part.notes.Add(note);
                project.parts.Add(part);
                project.ValidateFull();
                DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
                HeadlessUi.Flush();

                // The same note-level expressions the vocal editor uses are exposed.
                var supported = track.GetSupportedExps(project).Select(d => d.abbr).ToList();
                Assert.Contains("vel", supported);
                Assert.Contains("vol", supported);
                Assert.Contains("atk", supported);
                Assert.Contains("dec", supported);
                Assert.Contains("gen", supported);
                Assert.Contains("bre", supported);
                Assert.Contains("lpf", supported);
                Assert.Contains("mod", supported);
                Assert.Contains("shft", supported);
                Assert.DoesNotContain("clr", supported);
                Assert.DoesNotContain("eng", supported);

                // Note-level expression storage works for instrument notes, which
                // have no phonemizer indexes.
                note.SetExpression(project, track, "vel", new float?[] { 130 });
                Assert.Equal(130f, note.GetExpressionNoteHas(project, track, "vel").Single() ?? -1f);
                note.SetExpression(project, track, "atk", new float?[] { 140 });
                Assert.Equal(140f, note.GetExpressionNoteHas(project, track, "atk").Single() ?? -1f);
                note.SetExpression(project, track, "vel", new float?[] { null });
                Assert.Null(note.GetExpressionNoteHas(project, track, "vel").Single());

                // Legacy pitch-point/PITD data can still exist in a project; instrument tracks no longer expose or render anchor pitch (see NoteBatchEditPolicy / InstrumentRenderer).
                note.pitch.snapFirst = false;
                note.pitch.data.Clear();
                note.pitch.AddPoint(new PitchPoint(0, 0, PitchPointShape.io));
                note.pitch.AddPoint(new PitchPoint(100, 10, PitchPointShape.io));
                part.curves.Add(new UCurve(project.expressions[OpenUtau.Core.Format.Ustx.PITD]) {
                    xs = new System.Collections.Generic.List<int> { 0, 240, 480 },
                    ys = new System.Collections.Generic.List<int> { 0, 60, 0 },
                });
                project.ValidateFull();
                Assert.Equal(2, note.pitch.data.Count);
                Assert.Single(part.curves, c => c.abbr == OpenUtau.Core.Format.Ustx.PITD);

                // Instrument notes are not marked as singer/phoneme errors.
                Assert.False(note.Error);
                var errors = HeadlessUi.Errors.Snapshot();
                Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
            });
        }

        static string? FindRepoRoot() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null) {
                if (Directory.Exists(Path.Combine(dir.FullName, "tools", "vsttest", "dexed", "Dexed.vst3"))) {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        [Fact]
        public void InstalledVst3InstrumentAppearsHostedAndCanBeSelected() {
            string? root = FindRepoRoot();
            if (root == null) {
                // Optional local test fixture (tools/vsttest/dexed); never shipped in dist.
                return;
            }
            WithMainWindow("opendaw-vst3-flyout-main", window => {
                var manager = InstrumentManager.Inst;
                manager.InstallVst3(Path.Combine(root, "tools", "vsttest", "dexed"));
                var installed = manager.Instruments.FirstOrDefault(i =>
                    i.SourceType == InstrumentSourceType.VST3 && i.Name == "Dexed");
                Assert.NotNull(installed);
                Assert.True(installed!.IsPlayable, "installed Dexed should be listed as a playable VST3 instrument");
                Assert.Contains("hosted", installed.StatusLabel);

                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var track = DocManager.Inst.Project.tracks[2];
                var header = window.GetVisualDescendants().OfType<TrackHeader>().ToList()[2];
                var instrumentButton = header.FindControl<Button>("InstrumentButton");
                Assert.NotNull(instrumentButton);
                Click(window, instrumentButton!);

                var flyout = window.GetVisualDescendants().OfType<InstrumentFlyout>().SingleOrDefault();
                Assert.NotNull(flyout);
                var flyoutVm = Assert.IsType<InstrumentFlyoutViewModel>(flyout!.DataContext);
                var tile = flyoutVm.Tiles.FirstOrDefault(t =>
                    t.Instrument.SourceType == InstrumentSourceType.VST3 && t.Name == "Dexed");
                Assert.NotNull(tile);
                Assert.True(tile!.IsPlayable, "hosted VST3 tile should be playable");
                Assert.Equal("VST3", tile.SourceLabel);
                Assert.Contains(flyoutVm.Filters, f => f.Label.StartsWith("VST3 (") && !f.Label.StartsWith("VST3 (0)"));
                var flyoutRoot = TopLevel.GetTopLevel(flyout);
                if (flyoutRoot != null) {
                    HeadlessUi.SaveScreenshot(flyoutRoot, "opendaw-vst3-flyout");
                }

                flyoutVm.Select(tile);
                HeadlessUi.Flush();
                Assert.Equal(installed.Id, track.InstrumentId);
                var updated = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                Assert.Equal("Dexed", updated.InstrumentName);
                Assert.Contains("VST3", updated.InstrumentSourceLabel);
                Assert.Contains("hosted", updated.InstrumentSourceLabel);

                // The selected plugin is wired into the same per-track synth path:
                // rendering the part yields stereo PCM from the hosted VST3.
                var project = DocManager.Inst.Project;
                var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Dexed" };
                part.notes.Add(project.CreateNote(60, 0, 960));
                part.notes.Add(project.CreateNote(64, 0, 960));
                project.parts.Add(part);
                project.ValidateFull();
                Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var audio),
                    "hosted VST3 instrument selected on the track did not render");
                Assert.Equal(2, audio.Channels);
                Assert.True(audio.Pcm.Any(v => Math.Abs(v) > 0.001f), "hosted VST3 render is silent");
            });
        }

        [Fact]
        public void InstalledVst2AndSoundFontInstrumentsAreHostedAndSelectable() {
            string? root = FindRepoRoot();
            if (root == null
                || !File.Exists(Path.Combine(root, "tools", "vsttest", "dexed-vst2", "Dexed.dll"))
                || !File.Exists(Path.Combine(root, "tools", "vsttest", "sf2", "TimGM6mb.sf2"))) {
                return; // optional local test fixtures; never shipped in dist
            }
            WithMainWindow("opendaw-vst2-sf2-flyout-main", window => {
                var manager = InstrumentManager.Inst;
                var vst2Install = manager.InstallInstruments(Path.Combine(root, "tools", "vsttest", "dexed-vst2"));
                var sf2Install = manager.InstallInstruments(Path.Combine(root, "tools", "vsttest", "sf2"));
                Assert.Contains(vst2Install.Vst2, n => n.Contains("Dexed", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(sf2Install.SoundFonts, n => n == "TimGM6mb.sf2");
                var vst2 = manager.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.VST && i.Name == "Dexed");
                var sf2 = manager.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.Name == "TimGM6mb");
                Assert.NotNull(vst2);
                Assert.NotNull(sf2);
                Assert.True(vst2!.IsPlayable && sf2!.IsPlayable, "VST2 and SF2 instruments should both be playable");
                Assert.Contains("hosted", vst2.StatusLabel);
                Assert.Contains("hosted", sf2.StatusLabel);

                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var track = DocManager.Inst.Project.tracks[2];
                var header = window.GetVisualDescendants().OfType<TrackHeader>().ToList()[2];
                var instrumentButton = header.FindControl<Button>("InstrumentButton");
                Assert.NotNull(instrumentButton);
                Click(window, instrumentButton!);

                var flyout = window.GetVisualDescendants().OfType<InstrumentFlyout>().SingleOrDefault();
                Assert.NotNull(flyout);
                var flyoutVm = Assert.IsType<InstrumentFlyoutViewModel>(flyout!.DataContext);
                var vst2Tile = flyoutVm.Tiles.FirstOrDefault(t => t.Instrument.SourceType == InstrumentSourceType.VST && t.Name == "Dexed");
                var sf2Tile = flyoutVm.Tiles.FirstOrDefault(t => t.Instrument.SourceType == InstrumentSourceType.SoundFont && t.Name == "TimGM6mb");
                Assert.NotNull(vst2Tile);
                Assert.NotNull(sf2Tile);
                Assert.True(vst2Tile!.IsPlayable, "hosted VST2 tile should be playable");
                Assert.True(sf2Tile!.IsPlayable, "hosted SF2 tile should be playable");
                Assert.Equal("VST", vst2Tile.SourceLabel);
                Assert.Equal("SF2", sf2Tile.SourceLabel);
                var flyoutRoot = TopLevel.GetTopLevel(flyout);
                if (flyoutRoot != null) {
                    HeadlessUi.SaveScreenshot(flyoutRoot, "opendaw-vst2-sf2-flyout");
                }

                // Select the VST2 instrument: header shows VST · hosted and the
                // track renders stereo PCM from the hosted module.
                flyoutVm.Select(vst2Tile);
                HeadlessUi.Flush();
                Assert.Equal(vst2.Id, track.InstrumentId);
                var updated = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                Assert.Contains("VST", updated.InstrumentSourceLabel);
                Assert.Contains("hosted", updated.InstrumentSourceLabel);

                var project = DocManager.Inst.Project;
                var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Hosted" };
                part.notes.Add(project.CreateNote(60, 0, 960));
                part.notes.Add(project.CreateNote(64, 0, 960));
                project.parts.Add(part);
                project.ValidateFull();
                Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var vst2Audio),
                    "hosted VST2 instrument did not render");
                Assert.Equal(2, vst2Audio.Channels);
                Assert.True(vst2Audio.Pcm.Any(v => Math.Abs(v) > 0.001f), "hosted VST2 render is silent");

                // Switch the same track to the SF2 bank: the SF2 preset renders
                // through the exact same InstrumentRenderer path.
                track.InstrumentId = sf2.Id;
                project.ValidateFull();
                Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var sf2Audio),
                    "hosted SF2 bank did not render");
                Assert.Equal(2, sf2Audio.Channels);
                Assert.True(sf2Audio.Pcm.Any(v => Math.Abs(v) > 0.001f), "hosted SF2 render is silent");
            });
        }

        [Fact]
        public void InstrumentPropertiesDialogEditsTrackAttributesAndInstrument() {
            WithMainWindow("opendaw-instrument-properties-main", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var track = DocManager.Inst.Project.tracks[2];
                var dialog = new InstrumentSettingsDialog(track);
                dialog.Show();
                HeadlessUi.Flush();
                try {
                    var dvm = Assert.IsType<InstrumentSettingsViewModel>(dialog.DataContext);
                    Assert.Contains(dvm.Instruments, i => i.Name == "Sub Bass");
                    Assert.Equal("Velvet EP", dvm.InstrumentName);

                    dvm.TrackName = "Lead Synth";
                    dvm.SelectedColor = dvm.Colors.First(c => c.Name == "Green");
                    dvm.Volume = -6.5;
                    dvm.Pan = 30;
                    dvm.Instrument = dvm.Instruments.First(i => i.Id == "builtin.sub-bass");
                    HeadlessUi.Flush();
                    Assert.Equal("Sub Bass", dvm.InstrumentName);
                    Assert.Contains("BUILT-IN", dvm.InstrumentBadge);
                    dvm.FlagsText = "g-12 H20";
                    HeadlessUi.Flush();
                    HeadlessUi.SaveScreenshot(dialog, "opendaw-instrument-properties");
                    dvm.Apply();
                    HeadlessUi.Flush();

                    Assert.Equal("Lead Synth", track.TrackName);
                    Assert.Equal("Green", track.TrackColor);
                    Assert.Equal(-6.5, track.Volume, 3);
                    Assert.Equal(30, track.Pan, 3);
                    Assert.Equal("builtin.sub-bass", track.InstrumentId);
                    Assert.Equal("g-12 H20", track.InstrumentFlags);
                    var header = window.GetVisualDescendants().OfType<TrackHeader>().ElementAt(2);
                    var headerVm = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                    Assert.Equal("Lead Synth", headerVm.TrackName);
                    Assert.Equal("Sub Bass", headerVm.InstrumentName);
                } finally {
                    dialog.Close();
                    HeadlessUi.Flush();
                }
            });
        }

        [Fact]
        public void VocalPropertiesDialogEditsTrackSingerPhonemizerAndRenderer() {
            WithMainWindow("opendaw-vocal-properties-main", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var track = DocManager.Inst.Project.tracks[1];
                Assert.Equal(UTrackType.Vocal, track.TrackType);
                var dialog = new TrackSettingsDialog(track);
                dialog.Show();
                HeadlessUi.Flush();
                try {
                    var dvm = Assert.IsType<TrackSettingsViewModel>(dialog.DataContext);
                    Assert.Equal("Vocal 1", dvm.TrackName);
                    var singerChoice = dvm.Singers.FirstOrDefault(s => s.Singer != null && s.Singer.Name == "UiTestSinger");
                    Assert.NotNull(singerChoice);

                    dvm.TrackName = "Lead Vocal";
                    dvm.SelectedColor = dvm.Colors.First(c => c.Name == "Pink");
                    dvm.Volume = -4.5;
                    dvm.Pan = -20;
                    dvm.SelectedSinger = singerChoice;
                    HeadlessUi.Flush();
                    Assert.NotNull(dvm.SelectedRenderer);
                    Assert.Contains(dvm.SelectedRenderer!.Name,
                        OpenUtau.Core.Render.Renderers.GetSupportedRenderers(USingerType.Classic));
                    var phonemizer = dvm.Phonemizers.FirstOrDefault(p =>
                        p.Factory.type.FullName == "OpenUtau.Plugin.Builtin.JapaneseCVVCPhonemizer");
                    Assert.NotNull(phonemizer);
                    dvm.SelectedPhonemizer = phonemizer;
                    HeadlessUi.Flush();
                    HeadlessUi.SaveScreenshot(dialog, "opendaw-vocal-properties");
                    dvm.Finish();
                    HeadlessUi.Flush();

                    Assert.Equal("Lead Vocal", track.TrackName);
                    Assert.Equal("Pink", track.TrackColor);
                    Assert.Equal(-4.5, track.Volume, 3);
                    Assert.Equal(-20, track.Pan, 3);
                    Assert.NotNull(track.Singer);
                    Assert.True(track.Singer.Found);
                    Assert.Equal("UiTestSinger", track.Singer.Name);
                    Assert.Equal("OpenUtau.Plugin.Builtin.JapaneseCVVCPhonemizer", track.Phonemizer.GetType().FullName);
                    Assert.Equal(OpenUtau.Core.Render.Renderers.WORLDLINE_R, track.RendererSettings.renderer);
                    var header = window.GetVisualDescendants().OfType<TrackHeader>().ElementAt(1);
                    var headerVm = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                    Assert.Equal("Lead Vocal", headerVm.TrackName);
                    Assert.Equal("UiTestSinger", headerVm.Singer?.Name);

                    DocManager.Inst.Undo();
                    HeadlessUi.Flush();
                    Assert.Equal("Vocal 1", track.TrackName);
                    Assert.Null(track.Singer);
                } finally {
                    dialog.Close();
                    HeadlessUi.Flush();
                }
            });
        }

        [Fact]
        public void VocalPropertiesSwapToInstrumentKeepsNotesAndIsUndoable() {
            WithMainWindow("opendaw-vocal-to-instrument-main", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var project = DocManager.Inst.Project;
                var track = project.tracks[1];
                Assert.Equal(UTrackType.Vocal, track.TrackType);
                // Vocal-side settings must survive a swap to Instrument and back.
                track.Singer = SingerManager.Inst.GetSinger("UiTestSinger");
                track.RendererSettings.renderer = OpenUtau.Core.Render.Renderers.WORLDLINE_R;
                var part = new UVoicePart { trackNo = 1, position = 0, Duration = 1920, name = "Vocal Line" };
                var first = project.CreateNote(60, 0, 480);
                first.lyric = "a";
                var second = project.CreateNote(64, 480, 480);
                second.lyric = "i";
                part.notes.Add(first);
                part.notes.Add(second);
                project.parts.Add(part);
                project.ValidateFull();
                HeadlessUi.Flush();

                var dialog = new TrackSettingsDialog(track);
                dialog.Show();
                HeadlessUi.Flush();
                try {
                    var dvm = Assert.IsType<TrackSettingsViewModel>(dialog.DataContext);
                    Assert.NotNull(dvm.SelectedType);
                    Assert.Equal(UTrackType.Vocal, dvm.SelectedType!.Type);
                    dvm.SelectedType = dvm.TypeChoices.First(c => c.Type == UTrackType.Instrument);
                    dvm.Finish();
                    HeadlessUi.Flush();

                    Assert.Equal(UTrackType.Instrument, track.TrackType);
                    Assert.Equal(InstrumentManager.DefaultInstrumentId, track.InstrumentId);
                    Assert.NotNull(track.Singer);
                    Assert.Equal("UiTestSinger", track.Singer.Name);
                    Assert.Equal(OpenUtau.Core.Render.Renderers.WORLDLINE_R, track.RendererSettings.renderer);
                    Assert.Single(project.parts.OfType<UVoicePart>().Where(p => p.trackNo == 1));
                    Assert.Equal(new[] { "a", "i" }, part.notes.Select(n => n.lyric).ToArray());
                    var header = window.GetVisualDescendants().OfType<TrackHeader>().ElementAt(1);
                    var headerVm = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                    Assert.True(headerVm.IsInstrument);
                    Assert.Equal("INST", headerVm.TrackTypeShort);
                    Assert.False(headerVm.IsSingerVisible);
                    Assert.True(headerVm.IsInstrumentVisible);
                    Assert.Equal("Velvet EP", headerVm.InstrumentName);
                    // The same notes now render through the instrument synth.
                    Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var audio),
                        "converted track did not render as an instrument");
                    Assert.True(audio.Pcm.Any(v => Math.Abs(v) > 0.001f), "converted instrument render is silent");
                    HeadlessUi.SaveScreenshot(window, "opendaw-vocal-to-instrument");

                    DocManager.Inst.Undo();
                    HeadlessUi.Flush();
                    Assert.Equal(UTrackType.Vocal, track.TrackType);
                    Assert.Equal(string.Empty, track.InstrumentId);
                    Assert.NotNull(track.Singer);
                    Assert.Equal("UiTestSinger", track.Singer.Name);
                    Assert.Equal(OpenUtau.Core.Render.Renderers.WORLDLINE_R, track.RendererSettings.renderer);
                    var restoredVm = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                    Assert.True(restoredVm.IsVocal);
                    Assert.True(restoredVm.IsSingerVisible);
                    Assert.False(restoredVm.IsInstrumentVisible);
                    Assert.Equal(2, part.notes.Count);
                } finally {
                    dialog.Close();
                    HeadlessUi.Flush();
                }
            });
        }

        [Fact]
        public void InstrumentPropertiesSwapToVocalKeepsInstrumentSettingsAndIsUndoable() {
            WithMainWindow("opendaw-instrument-to-vocal-main", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var project = DocManager.Inst.Project;
                var track = project.tracks[2];
                track.InstrumentId = "builtin.sub-bass";
                track.InstrumentFlags = "g-10";
                var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Bass Line" };
                var first = project.CreateNote(36, 0, 480);
                first.lyric = "a";
                var second = project.CreateNote(36, 480, 480);
                second.lyric = "a";
                part.notes.Add(first);
                part.notes.Add(second);
                project.parts.Add(part);
                project.ValidateFull();
                HeadlessUi.Flush();

                var dialog = new InstrumentSettingsDialog(track);
                dialog.Show();
                HeadlessUi.Flush();
                try {
                    var dvm = Assert.IsType<InstrumentSettingsViewModel>(dialog.DataContext);
                    Assert.NotNull(dvm.SelectedType);
                    Assert.Equal(UTrackType.Instrument, dvm.SelectedType!.Type);
                    dvm.SelectedType = dvm.TypeChoices.First(c => c.Type == UTrackType.Vocal);
                    dvm.Apply();
                    HeadlessUi.Flush();

                    Assert.Equal(UTrackType.Vocal, track.TrackType);
                    // Instrument settings are preserved, so converting back restores them.
                    Assert.Equal("builtin.sub-bass", track.InstrumentId);
                    Assert.Equal("g-10", track.InstrumentFlags);
                    Assert.Equal(new[] { "a", "a" }, part.notes.Select(n => n.lyric).ToArray());
                    var header = window.GetVisualDescendants().OfType<TrackHeader>().ElementAt(2);
                    var headerVm = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                    Assert.True(headerVm.IsVocal);
                    Assert.Equal("VOX", headerVm.TrackTypeShort);
                    Assert.True(headerVm.IsSingerVisible);
                    Assert.False(headerVm.IsInstrumentVisible);
                    HeadlessUi.SaveScreenshot(window, "opendaw-instrument-to-vocal");

                    DocManager.Inst.Undo();
                    HeadlessUi.Flush();
                    Assert.Equal(UTrackType.Instrument, track.TrackType);
                    Assert.Equal("builtin.sub-bass", track.InstrumentId);
                    Assert.Equal("g-10", track.InstrumentFlags);
                    var restoredVm = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                    Assert.True(restoredVm.IsInstrument);
                    Assert.True(restoredVm.IsInstrumentVisible);
                    Assert.False(restoredVm.IsSingerVisible);
                    Assert.Equal("Sub Bass", restoredVm.InstrumentName);
                } finally {
                    dialog.Close();
                    HeadlessUi.Flush();
                }
            });
        }

        [Fact]
        public void HeaderConversionSwapsVocalAndInstrumentDirectly() {
            WithMainWindow("opendaw-header-conversion-main", window => {
                var viewModel = ViewModelOf(window);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var project = DocManager.Inst.Project;
                var track = project.tracks[1];
                var header = window.GetVisualDescendants().OfType<TrackHeader>().ElementAt(1);
                var headerVm = Assert.IsType<TrackHeaderViewModel>(header.DataContext);
                Assert.True(headerVm.IsVocal);

                headerVm.ConvertToInstrument();
                HeadlessUi.Flush();
                Assert.Equal(UTrackType.Instrument, track.TrackType);
                Assert.Equal(InstrumentManager.DefaultInstrumentId, track.InstrumentId);
                Assert.True(headerVm.IsInstrument);
                Assert.True(headerVm.IsInstrumentVisible);
                Assert.False(headerVm.IsSingerVisible);

                headerVm.ConvertToVocal();
                HeadlessUi.Flush();
                Assert.Equal(UTrackType.Vocal, track.TrackType);
                Assert.True(headerVm.IsVocal);
                Assert.True(headerVm.IsSingerVisible);
                Assert.False(headerVm.IsInstrumentVisible);

                // Audio tracks are never converted by this action.
                var audioTrack = project.tracks[0];
                var audioHeader = window.GetVisualDescendants().OfType<TrackHeader>().ElementAt(0);
                var audioVm = Assert.IsType<TrackHeaderViewModel>(audioHeader.DataContext);
                audioVm.ConvertToInstrument();
                HeadlessUi.Flush();
                Assert.Equal(UTrackType.Audio, audioTrack.TrackType);
            });
        }
    }
}
