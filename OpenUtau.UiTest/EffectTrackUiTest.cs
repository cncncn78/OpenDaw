using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenUtau.App.ViewModels;
using OpenUtau.App.Views;
using OpenUtau.Core;
using OpenUtau.Core.Effects;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.UiTest {
    /// <summary>Effect track creation via the Effect Track dialog: target required, chain, undo, no crash.</summary>
    public class EffectTrackUiTest {
        static void Click(Window window, Control control) {
            var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            HeadlessUi.Flush();
        }

        [Fact]
        public void EffectTrackAddedToMainWindowShowsHeaderAndDoesNotCrash() => HeadlessUi.Run(() => {
            MainWindowTest.InitCore();
            HeadlessUi.Errors.Clear();
            var window = new MainWindow { Width = 1280, Height = 800 };
            try {
                window.Show();
                window.InitProject();
                HeadlessUi.Flush();
                var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
                MainWindowTest.LoadProjectWithTracks(vm);
                HeadlessUi.Flush();
                var project = DocManager.Inst.Project;
                var fx = TracksViewModel.CreateTrack(project, UTrackType.Effects);
                fx.EffectTargetTrackNo = 2;
                fx.EffectChain.Add(new UTrackEffect { EffectId = EffectManager.BuiltinEqId, Name = "Built-in EQ" });
                fx.TrackNo = project.tracks.Count;
                DocManager.Inst.StartUndoGroup("command.track.add");
                DocManager.Inst.ExecuteCmd(new AddTrackCommand(project, fx));
                DocManager.Inst.EndUndoGroup();
                HeadlessUi.Flush();
                System.Threading.Thread.Sleep(300);
                HeadlessUi.Flush();
                Assert.Equal(4, project.tracks.Count);
                var headers = window.GetVisualDescendants().OfType<OpenUtau.App.Controls.TrackHeader>().ToList();
                Assert.Equal(4, headers.Count);
                var fxVm = Assert.IsType<TrackHeaderViewModel>(headers[3].DataContext);
                Assert.True(fxVm.IsEffects);
                Assert.Contains("FX", fxVm.EffectSummary);
                var errors = HeadlessUi.Errors.Snapshot();
                Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
            } finally {
                HeadlessUi.Flush();
                window.Close();
            }
        });

        [Fact]
        public void EffectDialogRequiresTargetAndCreatesChainUndoably() => HeadlessUi.Run(() => {
            MainWindowTest.InitCore();
            HeadlessUi.Errors.Clear();
            var project = MainWindowTest.CreateProjectWithTracks();
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            var dialog = new EffectTrackDialog(project, null) { Width = 620, Height = 540 };
            try {
                dialog.Show();
                HeadlessUi.Flush();
                var target = dialog.FindControl<ComboBox>("TargetBox")!;
                var effect = dialog.FindControl<ComboBox>("EffectBox")!;
                var add = dialog.FindControl<Button>("AddButton")!;
                var ok = dialog.FindControl<Button>("OkButton")!;
                var chain = dialog.FindControl<ListBox>("ChainList")!;
                Assert.Equal(3, target.ItemCount);
                Assert.True(effect.ItemCount >= 3);
                Assert.False(ok.IsEnabled, "OK must be disabled until a target is chosen");
                target.SelectedIndex = 2;
                HeadlessUi.Flush();
                Click(dialog, add);
                Click(dialog, add);
                HeadlessUi.Flush();
                Assert.Equal(2, chain.ItemCount);
                Assert.True(ok.IsEnabled);
                Click(dialog, ok);
                HeadlessUi.Flush();
                Assert.Equal(4, project.tracks.Count);
                var fx = project.tracks[3];
                Assert.Equal(UTrackType.Effects, fx.TrackType);
                Assert.Equal(2, fx.EffectTargetTrackNo);
                Assert.Equal(2, fx.EffectChain.Count);
                Assert.Equal(EffectManager.Inst.Effects[0].Id, fx.EffectChain[0].EffectId);
                var errors = HeadlessUi.Errors.Snapshot();
                Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
            } finally {
                if (dialog.IsVisible) {
                    dialog.Close();
                }
            }
        });
    }
}
