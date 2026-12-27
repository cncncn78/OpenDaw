using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using Avalonia.Threading;
using DynamicData.Binding;
using OpenUtau.Core;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;

namespace OpenUtau.App.ViewModels {
    public class NotesContextMenuArgs {
        public PianoRollViewModel? ViewModel { get; set; }
        public bool ForNote { get; set; }
        public NoteHitInfo NoteHitInfo { get; set; }
    }

    public class PianorollRefreshEvent {
        public readonly string refreshItem;
        public PianorollRefreshEvent(string refreshItem) {
            this.refreshItem = refreshItem;
        }
    }

    public partial class PianoRollViewModel : ViewModelBase, ICmdSubscriber {
        [Reactive] public partial NotesViewModel NotesViewModel { get; set; }
        [Reactive] public partial PlaybackViewModel? PlaybackViewModel { get; set; }

        public double Width => Preferences.Default.PianorollWindowSize.Width;
        public double Height => Preferences.Default.PianorollWindowSize.Height;

        public bool ShowGhostNotes { get => Preferences.Default.ShowGhostNotes; }
        public bool UseTrackColor { get => Preferences.Default.UseTrackColor; }
        public bool DegreeStyle0 { get => Preferences.Default.DegreeStyle == 0; }
        public bool DegreeStyle1 { get => Preferences.Default.DegreeStyle == 1; }
        public bool DegreeStyle2 { get => Preferences.Default.DegreeStyle == 2; }
        public bool LockStartTime0 { get => Preferences.Default.LockStartTime == 0; }
        public bool LockStartTime1 { get => Preferences.Default.LockStartTime == 1; }
        public bool LockStartTime2 { get => Preferences.Default.LockStartTime == 2; }
        public bool PlaybackAutoScroll0 { get => Preferences.Default.PlaybackAutoScroll == 0; }
        public bool PlaybackAutoScroll1 { get => Preferences.Default.PlaybackAutoScroll == 1; }
        public bool PlaybackAutoScroll2 { get => Preferences.Default.PlaybackAutoScroll == 2; }
        public bool PianoRollDetached { get => Preferences.Default.DetachPianoRoll; }
        public bool HideMenuItemVisible => !Preferences.Default.DetachPianoRoll;

        public EditTool EditTool { get; set; } = Preferences.Default.EditTool;
        [Reactive] public partial int ToolIndex { get; set; } = Preferences.Default.EditTool.BaseTool;
        [Reactive] public partial int PenToolIndex { get; set; } = Preferences.Default.EditTool.PenToolVariation;

        public ObservableCollectionExtended<MenuItemViewModel> NoteBatchEdits { get; private set; }
            = new ObservableCollectionExtended<MenuItemViewModel>();
        public ObservableCollectionExtended<MenuItemViewModel> ExternalBatchEdits { get; private set; }
            = new ObservableCollectionExtended<MenuItemViewModel>();
        public ObservableCollectionExtended<MenuItemViewModel> NotesContextMenuItems { get; private set; }
            = new ObservableCollectionExtended<MenuItemViewModel>();

        [Reactive] public partial double Progress { get; set; }
        [Reactive] public partial bool CanUndo { get; set; } = false;
        [Reactive] public partial bool CanRedo { get; set; } = false;
        [Reactive] public partial string UndoText { get; set; } = ThemeManager.GetString("menu.edit.undo");
        [Reactive] public partial string RedoText { get; set; } = ThemeManager.GetString("menu.edit.redo");

        public ReactiveCommand<NoteHitInfo, RxVoid> NoteDeleteCommand { get; set; }
        public ReactiveCommand<NoteHitInfo, RxVoid> NoteCopyCommand { get; set; }

        public PianoRollViewModel() {
            NotesViewModel = new NotesViewModel();
            this.WhenAnyValue(vm => vm.ToolIndex)
                .Subscribe(index => EditTool.BaseTool = index);
            this.WhenAnyValue(vm => vm.PenToolIndex)
                .Subscribe(index => EditTool.PenToolVariation = index);
            NoteDeleteCommand = ReactiveCommand.Create<NoteHitInfo>(_ => NotesViewModel.DeleteSelectedNotes());
            NoteCopyCommand = ReactiveCommand.Create<NoteHitInfo>(_ => NotesViewModel.CopyNotes());
            DocManager.Inst.AddSubscriber(this);
        }

        private void SetUndoState() {
            CanUndo = DocManager.Inst.GetUndoState(out string? undoNameKey);
            UndoText = string.IsNullOrWhiteSpace(undoNameKey)
                ? ThemeManager.GetString("menu.edit.undo")
                : $"{ThemeManager.GetString("menu.edit.undo")}: {ThemeManager.GetString(undoNameKey)}";
            CanRedo = DocManager.Inst.GetRedoState(out string? redoNameKey);
            RedoText = string.IsNullOrWhiteSpace(redoNameKey)
                ? ThemeManager.GetString("menu.edit.redo")
                : $"{ThemeManager.GetString("menu.edit.redo")}:  {ThemeManager.GetString(redoNameKey)}";
        }

        public void Undo() => DocManager.Inst.Undo();
        public void Redo() => DocManager.Inst.Redo();
        public void Cut() => NotesViewModel.CutNotes();
        public void Copy() => NotesViewModel.CopyNotes();
        public void Paste() => NotesViewModel.PasteNotes();
        public void PastePlain() => NotesViewModel.PastePlainNotes();
        public void Delete() => NotesViewModel.DeleteSelectedNotes();
        public void SelectAll() => NotesViewModel.SelectAllNotes();

        public void OnNext(UCommand cmd, bool isUndo) {
            if (cmd is ProgressBarNotification progressBarNotification && PianoRollDetached) {
                Dispatcher.UIThread.InvokeAsync(() => {
                    Progress = progressBarNotification.Progress;
                }, DispatcherPriority.Background);
            }
            SetUndoState();
        }
    }
}
