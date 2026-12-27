using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenUtau.App.Controls;
using OpenUtau.App.ViewModels;
using OpenUtau.App.Views;
using OpenUtau.Classic;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using Xunit;

namespace OpenUtau.UiTest {
    /// <summary>
    /// Smoke tests that launch the real main window on the headless platform.
    /// Checks are meant to survive UI redesigns: no errors, the right app state (from view models),
    /// key parts present with real size (by type or x:Name, not text or position), and a non-blank frame.
    /// </summary>
    public class MainWindowTest {
        static bool coreInitialized;

        // What SplashWindow.Start does before showing the main window, minus audio. The splash itself
        // can't run headless: it waits for screens, which the headless platform doesn't report.
        /// <summary>Test helper: project with the legacy three default tracks.</summary>
        public static UProject CreateProjectWithTracks() {
            var project = OpenUtau.Core.Format.Ustx.Create();
            project.tracks.Add(new UTrack("Audio 1") { TrackNo = 0, TrackType = UTrackType.Audio, TrackColor = "Green" });
            project.tracks.Add(new UTrack("Vocal 1") { TrackNo = 1, TrackType = UTrackType.Vocal, TrackColor = "Blue" });
            project.tracks.Add(new UTrack("Instrument 1") {
                TrackNo = 2, TrackType = UTrackType.Instrument, TrackColor = "Orange",
                InstrumentId = OpenUtau.Core.Instruments.InstrumentManager.DefaultInstrumentId, InstrumentFlags = string.Empty,
            });
            return project;
        }

        /// <summary>Test helper: load a project with the legacy three tracks (stable headers like the old New Project default).</summary>
        public static void NewProjectWithTracks(MainWindowViewModel viewModel) {
            LoadProjectWithTracks(viewModel);
        }

        public static void LoadProjectWithTracks(MainWindowViewModel viewModel) {
            var project = CreateProjectWithTracks();
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            viewModel.Page = 1;
            OpenUtau.UiTest.HeadlessUi.Flush();
        }

        internal static void InitCore() {
            if (coreInitialized) {
                return;
            }
            coreInitialized = true;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            UpdaterDialog.CheckForUpdateEnabled = false;
            ToolsManager.Inst.Initialize();
            EnsureTestSinger();
            SingerManager.Inst.Initialize();
            DocManager.Inst.Initialize(Thread.CurrentThread, TaskScheduler.FromCurrentSynchronizationContext());
            DocManager.Inst.PostOnUIThread = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);
            DocManager.Inst.AddSubscriber(HeadlessUi.Errors);
        }

        /// <summary>
        /// A tiny synthetic Classic voicebank so the properties dialog can be tested
        /// with a real installed singer without depending on the local machine's
        /// voicebanks. It is written into the test data folder, never into dist.
        /// </summary>
        static void EnsureTestSinger() {
            try {
                var root = Path.Combine(PathManager.Inst.SingersPath, "UiTestSinger");
                Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root, "character.txt"), "name=UiTestSinger\nimage=avatar.png\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(root, "oto.ini"), "a.wav=a,0,200,0,100,0\n", Encoding.ASCII);
                // A valid 1x1 PNG so loading the singer does not log "Avatar can't be found".
                File.WriteAllBytes(Path.Combine(root, "avatar.png"), Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGNsaPjPwMDAxAAGABefAgM45HnVAAAAAElFTkSuQmCC"));
                var wav = Path.Combine(root, "a.wav");
                if (!File.Exists(wav)) {
                    const int sr = 44100;
                    const int samples = sr / 5;
                    using var fs = File.Create(wav);
                    using var w = new BinaryWriter(fs);
                    int dataBytes = samples * 2;
                    w.Write(Encoding.ASCII.GetBytes("RIFF"));
                    w.Write(36 + dataBytes);
                    w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                    w.Write(16);
                    w.Write((short)1);
                    w.Write((short)1);
                    w.Write(sr);
                    w.Write(sr * 2);
                    w.Write((short)2);
                    w.Write((short)16);
                    w.Write(Encoding.ASCII.GetBytes("data"));
                    w.Write(dataBytes);
                    for (int i = 0; i < samples; ++i) {
                        w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / sr) * 2000));
                    }
                }
            } catch {
                // The tests that need the singer skip when it is absent.
            }
        }

        // Opens the main window as the splash window would, runs the test, then saves a screenshot
        // of the final state (also when the test fails) and closes the window.
        static void WithMainWindow(string name, Action<MainWindow> test) {
            HeadlessUi.Run(() => {
                InitCore();
                HeadlessUi.Errors.Clear();
                var window = new MainWindow { Width = 1280, Height = 800 };
                try {
                    window.Show();
                    window.InitProject();
                    HeadlessUi.Flush();
                    test(window);
                    HeadlessUi.Flush();
                    var errors = HeadlessUi.Errors.Snapshot();
                    Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
                } finally {
                    HeadlessUi.Flush();
                    HeadlessUi.SaveScreenshot(window, name);
                    window.Close();
                }
            });
        }

        static void AssertHasSize(Control? control) {
            Assert.NotNull(control);
            Assert.True(control.IsEffectivelyVisible, $"{control} is not visible");
            Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0, $"{control} has no size");
        }

        static void AssertRendered(Window window) {
            // A blank window has one or two colors; the smallest drawn page has dozens.
            Assert.True(HeadlessUi.CountRenderedColors(window) > 10, "The window looks blank");
        }

        static void Click(Window window, Control target) {
            var center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window);
            Assert.NotNull(center);
            window.MouseDown(center.Value, MouseButton.Left);
            window.MouseUp(center.Value, MouseButton.Left);
            HeadlessUi.Flush();
        }

        // Finds a button by its localized label's resource key, so it survives text and layout changes.
        static Button FindButtonWithText(Window window, string resourceKey) {
            var text = window.FindResource(resourceKey) as string;
            Assert.False(string.IsNullOrEmpty(text));
            var button = window.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.IsEffectivelyVisible &&
                    b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text));
            Assert.NotNull(button);
            return button;
        }

        static MainWindowViewModel ViewModelOf(Window window) => Assert.IsType<MainWindowViewModel>(window.DataContext);

        [Fact]
        public void LaunchShowsStartPage() {
            WithMainWindow(nameof(LaunchShowsStartPage), window => {
                Assert.Equal(0, ViewModelOf(window).Page);
                AssertHasSize(window.GetVisualDescendants().OfType<Menu>().FirstOrDefault());
                AssertHasSize(FindButtonWithText(window, "welcome.new"));
                AssertRendered(window);
            });
        }

        [Fact]
        public void NewProjectOpensEditor() {
            WithMainWindow(nameof(NewProjectOpensEditor), window => {
                // Open the editor through New Project (the welcome button is covered by
                // LaunchShowsStartPage; calling it directly keeps this test independent
                // of which window/project the previous test left behind).
                ViewModelOf(window).NewProject();
                ViewModelOf(window).Page = 1;
                HeadlessUi.Flush();

                Assert.Equal(1, ViewModelOf(window).Page);
                // New projects start with no tracks; every kind is added manually.
                Assert.Equal(0, DocManager.Inst.Project.tracks.Count);
                Assert.Empty(window.GetVisualDescendants().OfType<TrackHeader>());
                AssertHasSize(window.FindControl<Control>("partsCanvas"));
                AssertRendered(window);
                Click(window, FindButtonWithText(window, "tracks.type.audio"));
                Click(window, FindButtonWithText(window, "tracks.type.vocal"));
                Click(window, FindButtonWithText(window, "tracks.type.instrument"));
                Assert.Equal(3, DocManager.Inst.Project.tracks.Count);
                var headers = window.GetVisualDescendants().OfType<TrackHeader>().ToList();
                Assert.Equal(3, headers.Count);
                Assert.All(headers, header => AssertHasSize(header));
            });
        }

        class FakeSinger : USinger {
            readonly string name;
            public FakeSinger(string name) {
                this.name = name;
                found = true;
            }
            public override string Id => name;
            public override string Name => name;
            public override USingerType SingerType => USingerType.Classic;
            public override IList<string> SearchTerms { get; } = new List<string>();
        }

        // Adds singers that aren't loadable, so the test must not select them.
        static void WithFakeSingers(int count, IEnumerable<int> favorites, IEnumerable<int> recents, Action<List<FakeSinger>> test) {
            var singers = Enumerable.Range(0, count).Select(i => new FakeSinger($"Fake Singer {i:00}")).ToList();
            var manager = SingerManager.Inst;
            var prefs = Preferences.Default;
            var (oldFavorites, oldRecents) = (prefs.FavoriteSingers, prefs.RecentSingers);
            manager.SingerGroups.TryGetValue(USingerType.Classic, out var oldGroup);
            try {
                singers.ForEach(singer => manager.Singers[singer.Id] = singer);
                manager.SingerGroups[USingerType.Classic] = (oldGroup ?? new List<USinger>()).Concat(singers).ToList();
                prefs.FavoriteSingers = favorites.Select(i => singers[i].Id).ToList();
                prefs.RecentSingers = recents.Select(i => singers[i].Id).ToList();
                test(singers);
            } finally {
                singers.ForEach(singer => manager.Singers.Remove(singer.Id));
                if (oldGroup == null) {
                    manager.SingerGroups.Remove(USingerType.Classic);
                } else {
                    manager.SingerGroups[USingerType.Classic] = oldGroup;
                }
                (prefs.FavoriteSingers, prefs.RecentSingers) = (oldFavorites, oldRecents);
            }
        }

        [Fact]
        public void SingerFlyoutSearches() {
            WithMainWindow(nameof(SingerFlyoutSearches), window => WithFakeSingers(11, new[] { 0, 1, 2 }, new[] { 5, 6, 7 }, singers => {
                singers[4].SearchTerms.Add("kasane teto");
                // New projects are empty; load a project with the legacy default tracks to test the singer flyout.
                MainWindowTest.LoadProjectWithTracks(ViewModelOf(window));
                // Pick the vocal track header (audio/instrument headers expose no singer button).
                var header = window.GetVisualDescendants().OfType<TrackHeader>()
                    .First(h => h.DataContext is TrackHeaderViewModel vm && vm.IsVocal);
                Click(window, header.FindControl<Button>("SingerButton")!);

                var flyout = window.GetVisualDescendants().OfType<SingerFlyout>().SingleOrDefault();
                AssertHasSize(flyout);
                var viewModel = Assert.IsType<SingerFlyoutViewModel>(flyout.DataContext);
                var searchBox = flyout.FindControl<TextBox>("SearchBox");
                var grid = flyout.FindControl<ScrollViewer>("TileScroller");
                Assert.NotNull(searchBox);
                AssertHasSize(grid);
                // Favorites, recents, then the rest (with any real singers after the fake ones).
                Assert.Equal(new[] { 3, 6 }, viewModel.SectionStarts);
                // Typing searches right away.
                Assert.Same(searchBox, window.FocusManager?.GetFocusedElement());
                var gridSize = grid.Bounds.Size;

                window.KeyTextInput("fake singer 1");
                HeadlessUi.Flush();
                Assert.Equal(new[] { singers[10] }, viewModel.Tiles.Select(tile => tile.Singer));
                Assert.Empty(viewModel.SectionStarts);
                // Sections without matches get no divider.
                viewModel.SearchText = "FAKE SINGER 0";
                HeadlessUi.Flush();
                Assert.Equal(new[] { 0, 1, 2, 5, 6, 7, 3, 4, 8, 9 }.Select(i => singers[i]), viewModel.Tiles.Select(tile => tile.Singer));
                Assert.Equal(new[] { 3, 6 }, viewModel.SectionStarts);
                viewModel.SearchText = "fake singer 01";
                HeadlessUi.Flush();
                Assert.Equal(new[] { singers[1] }, viewModel.Tiles.Select(tile => tile.Singer));
                Assert.Empty(viewModel.SectionStarts);
                // The flyout keeps its size while searching.
                Assert.Equal(gridSize, grid.Bounds.Size);

                // Search terms from the voicebank config find the singer and show in its tip.
                viewModel.SearchText = "kasane";
                HeadlessUi.Flush();
                var tile = Assert.Single(viewModel.Tiles);
                Assert.Same(singers[4], tile.Singer);
                Assert.Contains("kasane teto", tile.ToolTipText);

                viewModel.SearchText = "no such singer";
                HeadlessUi.Flush();
                Assert.Empty(viewModel.Tiles);
                Assert.True(viewModel.NoMatch);

                // Escape clears the search before closing the flyout.
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                HeadlessUi.Flush();
                Assert.Equal(string.Empty, viewModel.SearchText);
                Assert.Equal(viewModel.AllTileCount, viewModel.Tiles.Count);
                Assert.True(flyout.IsEffectivelyVisible);
                AssertRendered(window);

                // Right-clicking a tile offers to open its location and edit its search terms,
                // and to remove it from recent singers only when it is one.
                List<object?> MenuHeaders(FakeSinger singer) {
                    var tileControl = flyout.GetVisualDescendants().OfType<Border>()
                        .First(b => b.Classes.Contains("singerTile") && (b.DataContext as SingerTileViewModel)?.Singer == singer);
                    var point = tileControl.TranslatePoint(new Point(10, 10), window)!.Value;
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    HeadlessUi.Flush();
                    var headers = window.GetVisualDescendants().OfType<MenuItem>().Select(item => item.Header).ToList();
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    HeadlessUi.Flush();
                    return headers;
                }
                var headers = MenuHeaders(singers[0]);
                Assert.Contains(window.FindResource("tracks.openlocation"), headers);
                Assert.Contains(window.FindResource("tracks.searchterms.edit"), headers);
                Assert.DoesNotContain(window.FindResource("tracks.removefromrecent"), headers);
                Assert.Contains(window.FindResource("tracks.removefromrecent"), MenuHeaders(singers[5]));
            }));
        }
    }
}
