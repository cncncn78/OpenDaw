using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using OpenUtau.App.Controls;
using OpenUtau.App.Views;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.UiTest {
    /// <summary>
    /// Headless check for the parameter automation dialog: opens on an installed
    /// VST3 instrument (Dexed fixture), adds envelope points with the pointer, and
    /// OK commits an undoable automation lane to the track.
    /// </summary>
    public class InstrumentAutomationUiTest {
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

        static void Click(Window window, Control target) {
            var center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window);
            Assert.NotNull(center);
            window.MouseDown(center.Value, MouseButton.Left);
            window.MouseUp(center.Value, MouseButton.Left);
            HeadlessUi.Flush();
        }

        [Fact]
        public void AutomationDialogAddsPointsAndAppliesUndoably() => HeadlessUi.Run(() => {
            string? root = FindRepoRoot();
            if (root == null) {
                return; // optional local fixture; never shipped
            }
            MainWindowTest.InitCore();
            HeadlessUi.Errors.Clear();
            var project = MainWindowTest.CreateProjectWithTracks();
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            var manager = InstrumentManager.Inst;
            manager.InstallVst3(Path.Combine(root, "tools", "vsttest", "dexed"));
            var dexed = manager.Instruments.FirstOrDefault(i =>
                i.SourceType == InstrumentSourceType.VST3 && i.Name == "Dexed" && i.IsPlayable);
            if (dexed == null) {
                return;
            }
            var track = project.tracks[2];
            track.InstrumentId = dexed.Id;
            var dialog = new InstrumentAutomationDialog(track) { Width = 860, Height = 540 };
            try {
                dialog.Show();
                HeadlessUi.Flush();
                var canvas = dialog.FindControl<AutomationCanvas>("EnvelopeCanvas")!;
                var combo = dialog.FindControl<ComboBox>("ParamCombo")!;
                Assert.True(combo.ItemCount > 0, "Dexed should expose automatable parameters");
                HeadlessUi.SaveScreenshot(dialog, "opendaw-automation-dialog");
                Assert.Empty(track.InstrumentAutomation);

                // Add two points: left/upper and right/lower.
                var p1 = canvas.TranslatePoint(new Point(canvas.Bounds.Width * 0.35, canvas.Bounds.Height * 0.30), dialog)!.Value;
                dialog.MouseDown(p1, MouseButton.Left);
                dialog.MouseUp(p1, MouseButton.Left);
                HeadlessUi.Flush();
                var p2 = canvas.TranslatePoint(new Point(canvas.Bounds.Width * 0.70, canvas.Bounds.Height * 0.68), dialog)!.Value;
                dialog.MouseDown(p2, MouseButton.Left);
                dialog.MouseUp(p2, MouseButton.Left);
                HeadlessUi.Flush();
                var points = canvas.Snapshot();
                Assert.Equal(2, points.Count);
                Assert.True(points[0].position < points[1].position);
                Assert.True(points[0].value > points[1].value);

                Click(dialog, dialog.FindControl<Button>("OkButton")!);
                Assert.Single(track.InstrumentAutomation);
                var lane = track.InstrumentAutomation.Values.Single();
                Assert.Equal(2, lane.Count);
                // Undo restores the state before OK (the dialog edits a copy).
                DocManager.Inst.Undo();
                Assert.Empty(track.InstrumentAutomation);
                var errors = HeadlessUi.Errors.Snapshot().ToList();
                Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
            } finally {
                if (dialog.IsVisible) {
                    dialog.Close();
                }
                HeadlessUi.Flush();
            }
        });
    }
}
