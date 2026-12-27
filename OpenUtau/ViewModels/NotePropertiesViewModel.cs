using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Media;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Format;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;

namespace OpenUtau.App.ViewModels {
    public partial class NotePropertiesViewModel : ViewModelBase, ICmdSubscriber {
        public string Title { get => ThemeManager.GetString("noteproperty") + " (" + selectedNoteIds.Count + " notes)"; }
        [Reactive] public partial string Tone { get; set; } = string.Empty;
        [Reactive] public partial int Tuning { get; set; }
        [Reactive] public partial bool IsNoteSelected { get; set; } = false;

        public Guid? PartId { get; private set; }
        private readonly HashSet<Guid> selectedNoteIds = new HashSet<Guid>();
        public static bool PanelControlPressed { get; set; } = false;
        public static bool NoteLoading { get; set; } = false;
        private static bool AllowNoteEdit { get => PanelControlPressed && !NoteLoading; }

        private VoicePartDoc? CurrentPartDoc =>
            PartId is Guid id && DocManager.Inst.ProjectDoc.TryGetVoicePart(id, out var vp) ? vp : null;

        private List<NoteDoc> ResolveSelectedNotes() {
            var vp = CurrentPartDoc;
            if (vp == null || selectedNoteIds.Count == 0) {
                return new List<NoteDoc>();
            }
            var list = new List<NoteDoc>(selectedNoteIds.Count);
            for (int i = 0; i < vp.Notes.Length; i++) {
                if (selectedNoteIds.Contains(vp.Notes[i].Id)) {
                    list.Add(vp.Notes[i]);
                }
            }
            return list;
        }

        public NotePropertiesViewModel() {
            SubscribeExtensions.Subscribe(MessageBus.Current.Listen<NotesSelectionEvent>(), e => {
                if (PanelControlPressed) {
                    PanelControlPressed = false;
                    DocManager.Inst.EndUndoGroup();
                }
                NoteLoading = true;
                selectedNoteIds.Clear();
                selectedNoteIds.UnionWith(e.selectedNoteIds);
                selectedNoteIds.UnionWith(e.tempSelectedNoteIds);
                OnSelectNotes();
                NoteLoading = false;
            });
            DocManager.Inst.AddSubscriber(this);
        }

        /// <summary>Re-reads the shown values from the document, after an edit or an undo.</summary>
        private void RefreshSelectedValues() {
            var selected = ResolveSelectedNotes();
            if (selected.Count == 0) {
                return;
            }
            Tone = MusicMath.GetToneName(selected[0].Tone);
            Tuning = selected[0].Tuning;
            this.RaisePropertyChanged(nameof(Tone));
        }

        private void OnSelectNotes() {
            this.RaisePropertyChanged(nameof(Title));
            var selected = ResolveSelectedNotes();
            if (selected.Count > 0) {
                IsNoteSelected = true;
                Tone = MusicMath.GetToneName(selected[0].Tone);
                Tuning = selected[0].Tuning;
            } else {
                IsNoteSelected = false;
                Tone = string.Empty;
                Tuning = 0;
            }
        }

        public void LoadPart(Guid? partId) {
            var doc = DocManager.Inst.ProjectDoc;
            if (partId is Guid id && doc.TryGetVoicePart(id, out _)) {
                PartId = id;
            } else {
                PartId = null;
            }
        }

        public void OnNext(UCommand cmd, bool isUndo) {
            if (cmd is UNotification notif) {
                if (cmd is LoadPartNotification loadPart) {
                    LoadPart(loadPart.PartId);
                } else if (cmd is LoadProjectNotification) {
                    LoadPart(null);
                } else if (cmd is ValidateProjectNotification) {
                    RefreshSelectedValues();
                }
            } else if (cmd is TrackCommand) {
                if (cmd is RemoveTrackCommand removeTrack && ViewModel_PartId(removeTrack, out var openPartId)) {
                    LoadPart(null);
                }
            } else if (cmd is NoteCommand) {
                var selected = ResolveSelectedNotes();
                if (selected.Count > 0 && (cmd is MoveNoteCommand || cmd is ChangeNoteParametersCommand)) {
                    Tone = MusicMath.GetToneName(selected[0].Tone);
                    Tuning = selected[0].Tuning;
                    this.RaisePropertyChanged(nameof(Tone));
                }
            }
        }

        private bool ViewModel_PartId(RemoveTrackCommand removeTrack, out Guid openPartId) {
            openPartId = PartId ?? Guid.Empty;
            return PartId is Guid id && removeTrack.RemovedPartIds.Contains(id);
        }
        public void SetNoteParams(string tag, object? obj) {
            if (!AllowNoteEdit || PartId is not Guid partId || selectedNoteIds.Count == 0) {
                return;
            }
            var selected = ResolveSelectedNotes();
            if (selected.Count == 0) {
                return;
            }
            if (tag == "Tuning") {
                int value = obj != null && (obj is int i || int.TryParse(obj.ToString(), out i))
                    ? NoteDoc.ClampTuning(i)
                    : 0;
                EditSelectedNotes(partId, n => n.Tuning == value ? n : n with { Tuning = value });
                Tuning = value;
            } else if (tag == "Tone") {
                try {
                    if (obj is string s && !string.IsNullOrEmpty(s)) {
                        int tone = MusicMath.NameToTone(s);
                        if ((s.StartsWith("+") || s.StartsWith("-")) && int.TryParse(s, out int delta) && delta != 0) {
                            EditSelectedNotes(partId, n => n with { Tone = n.Tone + delta });
                        } else if (tone >= 0) {
                            EditSelectedNotes(partId, n => n.Tone == tone ? n : n with { Tone = tone });
                        } else {
                            throw new FormatException();
                        }
                    } else {
                        throw new FormatException();
                    }
                } catch {
                    Tone = MusicMath.GetToneName(selected[0].Tone);
                    this.RaisePropertyChanged(nameof(Tone));
                }
            }
        }

        private void EditSelectedNotes(Guid partId, Func<NoteDoc, NoteDoc> updater, string? nameKey = null) {
            var ids = new HashSet<Guid>(selectedNoteIds);
            DocManager.Inst.ExecuteDocEdit(
                doc => ProjectDocReducers.UpdateNotes(doc, partId, ids, updater),
                nameKey: nameKey,
                validateOptions: new ValidateOptions {
                    SkipTiming = true,
                    PartId = partId,
                },
                notification: new ValidateProjectNotification());
        }
    }
}
