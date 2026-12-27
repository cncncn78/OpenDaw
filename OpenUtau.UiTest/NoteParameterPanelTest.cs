using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenUtau.App.Controls;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using Xunit;

namespace OpenUtau.UiTest {
    public class NoteParameterPanelTest {
        static void WithPanel(Action<Window, NoteParameterCanvas, NotesViewModel, VoicePartDoc> test,
                [System.Runtime.CompilerServices.CallerMemberName] string name = "") =>
            HeadlessUi.Run(() => {
                MainWindowTest.InitCore();
                var document = DocManager.Inst;
                document.ExecuteCmd(new LoadProjectNotification(Core.Format.Udx.Create()));
                var model = new PianoRollViewModel { PlaybackViewModel = new PlaybackViewModel() };
                var pianoRoll = new PianoRoll(model);
                var window = new Window { Width = 1280, Height = 800, Content = pianoRoll };
                try {
                    window.Show();
                    pianoRoll.InitializePianoRollWindowAsync();
                    var notes = new[] {
                        NoteDoc.CreateDefault(60, 0, 240) with { Velocity = 40, Tuning = 40 },
                        NoteDoc.CreateDefault(64, 0, 480) with { Velocity = 60 },
                        NoteDoc.CreateDefault(67, 480, 240) with { Velocity = 80 },
                    };
                    var part = new VoicePartDoc(
                        Guid.NewGuid(), "Part", string.Empty, 0, 0, 1920, notes.ToImmutableArray());
                    document.StartUndoGroup();
                    document.ExecuteCmd(new AddPartCommand(part));
                    document.EndUndoGroup();
                    document.ExecuteCmd(new LoadPartNotification(part.Id, 0));
                    model.NotesViewModel.TrackOffset = 6;
                    model.NotesViewModel.TickWidth = 0.2;
                    HeadlessUi.Flush();
                    var canvas = pianoRoll.GetVisualDescendants().OfType<NoteParameterCanvas>().Single();
                    HeadlessUi.Errors.Clear();
                    test(window, canvas, model.NotesViewModel, part);
                    var errors = HeadlessUi.Errors.Snapshot();
                    Assert.True(errors.Count == 0, "Errors reported:\n" + string.Join("\n", errors));
                } finally {
                    HeadlessUi.Flush();
                    window.Close();
                    document.ExecuteCmd(new LoadProjectNotification(Core.Format.Udx.Create()));
                }
            });

        static NoteDoc Find(Guid partId, Guid noteId) {
            Assert.True(DocManager.Inst.ProjectDoc.TryGetVoicePart(partId, out var part));
            return part!.FindNote(noteId)!;
        }

        static Point SurfacePoint(Window window, NoteParameterCanvas canvas,
                double tickOffset, double tickWidth, int tick, double normalizedValue) {
            double usable = Math.Max(canvas.Bounds.Height - 24, 1);
            double top = 6;
            double y = (canvas.Bounds.Height - 18) - usable * normalizedValue;
            var local = new Point((tick - tickOffset) * tickWidth, y);
            return canvas.TranslatePoint(local, window)!.Value;
        }

        [Fact]
        public void ThreeFixedSlotsAreVisible() => WithPanel((window, canvas, notesVm, part) => {
            var selectors = window.GetVisualDescendants().OfType<NoteParameterSelector>().ToList();
            Assert.Equal(3, selectors.Count);
            Assert.Equal(new[] { "力度", "声像", "音量" },
                selectors.Select(s => ((NoteParameterSelectorViewModel)s.DataContext!).Header));
            Assert.True(canvas.IsEffectivelyVisible);
            Assert.True(canvas.Bounds.Height > 120);
        });

        [Fact]
        public void RightClickResetsWholeSameStartGroup() => WithPanel((window, canvas, notesVm, part) => {
            var notes = part.Notes.ToArray();
            var onLine = SurfacePoint(window, canvas, notesVm.TickOffset, notesVm.TickWidth,
                0, (40.0 / 127.0));
            Assert.Same(canvas, window.InputHitTest(onLine));
            window.MouseDown(onLine, MouseButton.Right);
            window.MouseUp(onLine, MouseButton.Right);
            HeadlessUi.Flush();
            var updated = DocManager.Inst.ProjectDoc;
            Assert.True(updated.TryGetVoicePart(part.Id, out var vp));
            Assert.Equal(new[] { 100, 100, 80 }, vp!.Notes.Select(n => n.Velocity).ToArray());
        });

        [Fact]
        public void DragPreviewsAndCommitsVelocityToSelectedNoteOnly() => WithPanel((window, canvas, notesVm, part) => {
            var notes = part.Notes.ToArray();
            notesVm.SelectNote(notes[0].Id);
            HeadlessUi.Flush();
            double startNormalized = 40.0 / 127.0;
            double endNormalized = 80.0 / 127.0;
            var from = SurfacePoint(window, canvas, notesVm.TickOffset, notesVm.TickWidth,
                0, startNormalized);
            var to = SurfacePoint(window, canvas, notesVm.TickOffset, notesVm.TickWidth,
                0, endNormalized);
            Assert.Same(canvas, window.InputHitTest(from));
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.Equal(40, Find(part.Id, notes[0].Id).Velocity);
            window.MouseUp(to, MouseButton.Left);
            HeadlessUi.Flush();
            Assert.Equal(80, Find(part.Id, notes[0].Id).Velocity);
            Assert.Equal(60, Find(part.Id, notes[1].Id).Velocity);
            Assert.Equal(80, Find(part.Id, notes[2].Id).Velocity);
            DocManager.Inst.Undo();
            Assert.Equal(40, Find(part.Id, notes[0].Id).Velocity);
        });

        [Fact]
        public void SelectingVolumeSlotShowsAndEditsVolume() => WithPanel((window, canvas, notesVm, part) => {
            var selectors = window.GetVisualDescendants().OfType<NoteParameterSelector>().ToList();
            selectors[2].SelectParameter();
            HeadlessUi.Flush();
            Assert.Equal(2, NoteParameterCanvasSelection.ActiveIndex);
            var latest = DocManager.Inst.ProjectDoc;
            Assert.True(latest.TryGetVoicePart(part.Id, out var vp));
            Assert.All(vp!.Notes, n => Assert.Equal(0, n.VolumeDb));
            var note = vp.Notes[0];
            // The note's volume line is at 0 dB (32/44 up the value range).
            var from = SurfacePoint(window, canvas, notesVm.TickOffset, notesVm.TickWidth,
                note.Position, 32.0 / 44.0);
            var to = SurfacePoint(window, canvas, notesVm.TickOffset, notesVm.TickWidth,
                note.Position, 0.0);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
            HeadlessUi.Flush();
            Assert.Equal(NoteDoc.MinVolumeDb, Find(part.Id, note.Id).VolumeDb);
            Assert.True(Find(part.Id, note.Id).IsSilent);
            Assert.Equal(0, Find(part.Id, note.Id).VolumeGain);
        });

        [Fact]
        public void TuningPanelEditsSelectedNoteAndUndoRestoresIt() => WithPanel((window, canvas, notesVm, part) => {
            var panel = window.GetVisualDescendants().OfType<NotePropertiesControl>().Single();
            var vm = (NotePropertiesViewModel)panel.DataContext!;
            notesVm.SelectNote(part.Notes[0].Id);
            HeadlessUi.Flush();
            Assert.Equal(40, vm.Tuning);
            // Option value for this note is 40 cents.
            var box = panel.GetVisualDescendants().OfType<TextBox>().Single(t => t.Tag as string == "Tuning");
            box.Focus();
            box.Text = "50";
            box.Focus();
            var other = window.GetVisualDescendants().OfType<Button>().First();
            box.Focus();
            // Commit via view-model path with the same undo-group contract used by the control.
            DocManager.Inst.StartUndoGroup("command.property.edit");
            NotePropertiesViewModel.PanelControlPressed = true;
            vm.SetNoteParams("Tuning", "55");
            NotePropertiesViewModel.PanelControlPressed = false;
            DocManager.Inst.EndUndoGroup();
            HeadlessUi.Flush();
            Assert.Equal(55, Find(part.Id, part.Notes[0].Id).Tuning);
            Assert.Equal(55, vm.Tuning);
            DocManager.Inst.Undo();
            HeadlessUi.Flush();
            Assert.Equal(40, Find(part.Id, part.Notes[0].Id).Tuning);
            Assert.Equal(40, vm.Tuning);
        });
    }
}
