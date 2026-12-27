using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using ReactiveUI;
using ReactiveUI.Primitives;
using Serilog;

namespace OpenUtau.App.Controls {
    public partial class NotePropertiesControl : UserControl, ICmdSubscriber {
        private readonly NotePropertiesViewModel ViewModel;

        public NotePropertiesControl() {
            InitializeComponent();
            DataContext = ViewModel = new NotePropertiesViewModel();
            foreach (var box in this.GetLogicalDescendants().OfType<TextBox>()) {
                box.AddHandler(GotFocusEvent, OnTextBoxGotFocus);
                box.AddHandler(LostFocusEvent, OnTextBoxLostFocus);
            }
            foreach (var slider in this.GetLogicalDescendants().OfType<Slider>()) {
                slider.AddHandler(PointerPressedEvent, SliderPointerPressed, RoutingStrategies.Tunnel);
                slider.AddHandler(PointerReleasedEvent, SliderPointerReleased, RoutingStrategies.Tunnel);
                slider.AddHandler(PointerMovedEvent, SliderPointerMoved, RoutingStrategies.Tunnel);
            }
            MessageBus.Current.Listen<PianorollRefreshEvent>()
                .Subscribe(e => {
                    if (e.refreshItem == "Part") {
                        LoadPart(ViewModel.PartId);
                    }
                });
            DocManager.Inst.AddSubscriber(this);
        }

        private void LoadPart(Guid? partId) {
            if (NotePropertiesViewModel.PanelControlPressed) {
                NotePropertiesViewModel.PanelControlPressed = false;
                DocManager.Inst.EndUndoGroup();
            }
            NotePropertiesViewModel.NoteLoading = true;
            ViewModel.LoadPart(partId);
            NotePropertiesViewModel.NoteLoading = false;
        }

        private string textBoxValue = string.Empty;
        void OnTextBoxGotFocus(object? sender, FocusChangedEventArgs args) {
            if (sender is TextBox text) {
                textBoxValue = text.Text ?? string.Empty;
            }
        }
        void OnTextBoxLostFocus(object? sender, FocusChangedEventArgs args) {
            if (sender is TextBox textBox && textBoxValue != textBox.Text && textBox.Tag is string tag && !string.IsNullOrEmpty(tag)) {
                DocManager.Inst.StartUndoGroup("command.property.edit");
                NotePropertiesViewModel.PanelControlPressed = true;
                ViewModel.SetNoteParams(tag, textBox.Text);
                NotePropertiesViewModel.PanelControlPressed = false;
                DocManager.Inst.EndUndoGroup();
            }
        }

        void SliderPointerPressed(object? sender, PointerPressedEventArgs args) {
            if (sender is not Control control) {
                return;
            }
            var point = args.GetCurrentPoint(control);
            if (point.Properties.IsLeftButtonPressed) {
                DocManager.Inst.StartUndoGroup("command.property.edit");
                NotePropertiesViewModel.PanelControlPressed = true;
            } else if (point.Properties.IsRightButtonPressed) {
                if (control.Tag is string tag && !string.IsNullOrEmpty(tag)) {
                    DocManager.Inst.StartUndoGroup("command.property.reset");
                    NotePropertiesViewModel.PanelControlPressed = true;
                    ViewModel.SetNoteParams(tag, null);
                    NotePropertiesViewModel.PanelControlPressed = false;
                    DocManager.Inst.EndUndoGroup();
                }
            }
        }

        void SliderPointerReleased(object? sender, PointerReleasedEventArgs args) {
            if (NotePropertiesViewModel.PanelControlPressed) {
                if (sender is Slider slider && slider.Tag is string tag && !string.IsNullOrEmpty(tag)) {
                    ViewModel.SetNoteParams(tag, slider.Value);
                }
                NotePropertiesViewModel.PanelControlPressed = false;
                DocManager.Inst.EndUndoGroup();
            }
        }

        void SliderPointerMoved(object? sender, PointerEventArgs args) {
            if (sender is Slider slider && slider.Tag is string tag && !string.IsNullOrEmpty(tag)) {
                ViewModel.SetNoteParams(tag, slider.Value);
            }
        }

        private void OnKeyDown(object? sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) {
                this.Focus();
                e.Handled = true;
            }
        }

        public void OnNext(UCommand cmd, bool isUndo) {
            if (cmd is UNotification notif) {
                if (cmd is LoadPartNotification loadPart) {
                    LoadPart(loadPart.PartId);
                } else if (cmd is LoadProjectNotification) {
                    LoadPart(null);
                }
            } else if (cmd is TrackCommand) {
                if (cmd is RemoveTrackCommand removeTrack && ViewModel.PartId is Guid openPartId && removeTrack.RemovedPartIds.Contains(openPartId)) {
                    LoadPart(null);
                }
            }
        }
    }
}
