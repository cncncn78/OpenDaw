using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenUtau.App.ViewModels;
using OpenUtau.App.Views;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.UiTest {
    /// <summary>
    /// Right-click a part: the "Copy notes to part..." submenu lists the other
    /// parts; picking one copies every note into it, keeps the source part and its
    /// notes, keeps the target's existing notes, and undo removes only the copies.
    /// </summary>
    public class PartCopyNotesUiTest {
        static void Click(Window window, Point point, MouseButton button) {
            window.MouseDown(point, button);
            if (button == MouseButton.Right) {
                window.MouseUp(point, button);
            } else {
                window.MouseUp(point, button);
            }
            HeadlessUi.Flush();
        }

        [Fact]
        public void RightClickCopiesNotesToChosenPartAndUndoes() => HeadlessUi.Run(() => {
            MainWindowTest.InitCore();
            HeadlessUi.Errors.Clear();
            var window = new MainWindow { Width = 1280, Height = 800 };
            try {
                window.Show();
                window.InitProject();
                HeadlessUi.Flush();
                var viewModel = Assert.IsType<MainWindowViewModel>(window.DataContext);
                MainWindowTest.NewProjectWithTracks(viewModel);
                viewModel.Page = 1;
                HeadlessUi.Flush();
                var project = DocManager.Inst.Project;

                var source = new UVoicePart { trackNo = 0, position = 0, Duration = 1920, name = "CopySource" };
                source.notes.Add(project.CreateNote(60, 0, 480));
                source.notes.Add(project.CreateNote(64, 480, 480));
                var target = new UVoicePart { trackNo = 1, position = 1920, Duration = 960, name = "CopyTarget" };
                target.notes.Add(project.CreateNote(72, 0, 240));
                DocManager.Inst.StartUndoGroup();
                DocManager.Inst.ExecuteCmd(new AddPartCommand(project, source));
                DocManager.Inst.ExecuteCmd(new AddPartCommand(project, target));
                DocManager.Inst.EndUndoGroup();
                HeadlessUi.Flush();

                // Find the PartControl of the source part and right-click it.
                Control? sourceControl = null;
                foreach (var visual in window.GetVisualDescendants()) {
                    if (visual.GetType().Name != "PartControl") {
                        continue;
                    }
                    var part = visual.GetType().GetField("part")?.GetValue(visual) as UPart;
                    if (ReferenceEquals(part, source)) {
                        sourceControl = visual as Control;
                        break;
                    }
                }
                Assert.NotNull(sourceControl);
                var center = sourceControl!.TranslatePoint(new Point(sourceControl.Bounds.Width / 2, sourceControl.Bounds.Height / 2), window);
                Assert.NotNull(center);
                Click(window, center.Value, MouseButton.Right);
                HeadlessUi.SaveScreenshot(window, "opendaw-part-copy-menu");

                var copyHeader = window.FindResource("context.part.copynotes")?.ToString();
                Assert.False(string.IsNullOrEmpty(copyHeader));
                var copyMenu = window.GetVisualDescendants().OfType<MenuItem>()
                    .FirstOrDefault(item => Equals(item.Header?.ToString(), copyHeader));
                Assert.NotNull(copyMenu);
                var targets = (copyMenu!.ItemsSource as IEnumerable)?.OfType<MenuItemViewModel>().ToList() ?? new List<MenuItemViewModel>();
                Assert.Single(targets);
                Assert.Contains("CopyTarget", targets[0].Header);
                Assert.False(string.IsNullOrEmpty(targets[0].Header));
                Assert.NotNull(targets[0].Command);

                // Invoke the chosen target item (equivalent to clicking the submenu entry).
                targets[0].Command!.Execute(null);
                HeadlessUi.Flush();
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                HeadlessUi.Flush();

                Assert.Equal(2, source.notes.Count);
                Assert.Equal(3, target.notes.Count);
                Assert.Contains(source.notes, n => n.tone == 60);
                Assert.Contains(source.notes, n => n.tone == 64);
                Assert.Contains(target.notes, n => n.tone == 60);
                Assert.Contains(target.notes, n => n.tone == 64);
                Assert.Contains(target.notes, n => n.tone == 72);
                Assert.Equal("CopySource", source.name);
                Assert.True(target.Duration > 960);
                Assert.Single(viewModel.TracksViewModel.SelectedParts);
                Assert.Same(target, viewModel.TracksViewModel.SelectedParts[0]);

                // One undo removes the copied notes and restores the target duration.
                DocManager.Inst.Undo();
                HeadlessUi.Flush();
                Assert.Equal(2, source.notes.Count);
                Assert.Single(target.notes);
                Assert.Equal(72, target.notes.Single().tone);
                Assert.Equal(960, target.Duration);

                var errors = HeadlessUi.Errors.Snapshot()
                    .Where(e => !e.Contains("PlaybackViewModel.Resolution") && !e.Contains("PlaybackViewModel.ShowPlayPosHighlight")
                        && !e.Contains("PlaybackViewModel.IsPlaying") && !e.Contains("SearchNoteViewModel"))
                    .ToList();
                Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
            } finally {
                HeadlessUi.Flush();
                window.Close();
            }
        });
    }
}
