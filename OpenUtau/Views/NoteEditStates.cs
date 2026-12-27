using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using OpenUtau.App.Controls;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Format;
using OpenUtau.Core.Util;
using ReactiveUI;

namespace OpenUtau.App.Views {
    class KeyboardPlayState {
        private readonly TrackBackground element;
        private readonly PianoRollViewModel vm;
        private int activeTone;

        public KeyboardPlayState(TrackBackground element, PianoRollViewModel vm) {
            this.element = element;
            this.vm = vm;
        }
        public void Begin(IPointer pointer, Point point) {
            pointer.Capture(element);
            var tone = vm.NotesViewModel.PointToTone(point);
            PlaybackManager.Inst.PlayTone(MusicMath.ToneToFreq(tone));
            activeTone = tone;
        }
        public void Update(IPointer pointer, Point point) {
            var tone = vm.NotesViewModel.PointToTone(point);
            if (activeTone != tone) {
                PlaybackManager.Inst.EndTone(MusicMath.ToneToFreq(activeTone));
                PlaybackManager.Inst.PlayTone(MusicMath.ToneToFreq(tone));
                activeTone = tone;
            }
        }
        public void End(IPointer pointer, Point point) {
            pointer.Capture(null);
            PlaybackManager.Inst.EndTone(MusicMath.ToneToFreq(activeTone));
        }
    }

    /// <summary>
    /// The level a note previews at: its velocity and its own volume, on top of the
    /// editor's tone. A note at the volume minimum stays silent.
    /// </summary>
    static class NotePreview {
        public static float Gain(NoteDoc note) {
            float velocityGain = Math.Clamp(note.Velocity / 100f, 0f, 1.3f);
            return (float)(velocityGain * note.VolumeGain);
        }
    }

    class NoteEditState {
        public virtual MouseButton MouseButton => MouseButton.Left;
        public readonly Control control;
        public readonly PianoRollViewModel vm;
        public Point startPoint;
        public IValueTip valueTip;
        protected virtual bool ShowValueTip => true;
        protected virtual string? commandNameKey => null;
        /// <summary>
        /// Whether Update should also see the pointer moves the system merged into
        /// this one. Drawing states connect each point to the last, so a fast
        /// stroke would otherwise turn into long straight segments whenever the
        /// app falls behind the pointer.
        /// </summary>
        public virtual bool UsesIntermediatePoints => false;
        public bool ctrlShiftHeld = false;
        public bool altShiftHeld = false;
        public bool shiftHeld = false;
        public bool ctrlHeld = false;
        public bool altHeld = false;

        public NoteEditState(Control control, PianoRollViewModel vm, IValueTip valueTip) {
            this.control = control;
            this.vm = vm;
            this.valueTip = valueTip;
        }
        public virtual void Begin(IPointer pointer, Point point) {
            pointer.Capture(control);
            startPoint = point;
            DocManager.Inst.StartUndoGroup(commandNameKey);
            if (ShowValueTip) {
                valueTip.ShowValueTip();
            }
        }
        public virtual void End(IPointer pointer, Point point) {
            pointer.Capture(null);
            DocManager.Inst.EndUndoGroup();
            if (ShowValueTip) {
                valueTip.HideValueTip();
            }
        }
        public virtual void Update(IPointer pointer, Point point) { }
        public static void Swap<T>(ref T a, ref T b) {
            T temp = a;
            a = b;
            b = temp;
        }
        public static double Lerp(Point p1, Point p2, double x) {
            double t = (x - p1.X) / (p2.X - p1.X);
            t = Math.Clamp(t, 0, 1);
            return p1.Y + t * (p2.Y - p1.Y);
        }
    }

    class NoteSelectionEditState : NoteEditState {
        public readonly Rectangle selectionBox;
        protected override bool ShowValueTip => false;
        private int startTick;
        private int startTone;

        public NoteSelectionEditState(
            Control control,
            PianoRollViewModel vm,
            IValueTip valueTip,
            Rectangle selectionBox) : base(control, vm, valueTip) {
            this.selectionBox = selectionBox;
        }
        public override void Begin(IPointer pointer, Point point) {
            pointer.Capture(control);
            startPoint = point;
            selectionBox.IsVisible = true;
            var notesVm = vm.NotesViewModel;
            startTick = notesVm.PointToTick(point);
            startTone = notesVm.PointToTone(point);
        }
        public override void End(IPointer pointer, Point point) {
            pointer.Capture(null);
            selectionBox.IsVisible = false;
            var notesVm = vm.NotesViewModel;
            notesVm.CommitTempSelectNotes();
        }
        public override void Update(IPointer pointer, Point point) {
            var notesVm = vm.NotesViewModel;
            int tick = notesVm.PointToTick(point);
            int tone = notesVm.PointToTone(point);

            int minTick = Math.Min(tick, startTick);
            int maxTick = Math.Max(tick, startTick);
            notesVm.TickToLineTick(minTick, out int x0, out int _);
            notesVm.TickToLineTick(maxTick, out int _, out int x1);

            int y0 = Math.Min(tone, startTone) - 1;
            int y1 = Math.Max(tone, startTone);

            var leftTop = notesVm.TickToneToPoint(x0, y1);
            var Size = notesVm.TickToneToSize(x1 - x0, y1 - y0);
            Canvas.SetLeft(selectionBox, leftTop.X);
            Canvas.SetTop(selectionBox, leftTop.Y);
            selectionBox.Width = Size.Width + 1;
            selectionBox.Height = Size.Height;
            notesVm.TempSelectNotes(x0, x1, y0, y1);
        }
    }

    class NoteMoveEditState : NoteEditState {
        public Guid noteId;
        private double xOffset;
        private bool duplicated = true;
        private bool playTone;
        private int activeTone;
        protected override bool ShowValueTip => false;
        protected override string? commandNameKey => commandNameKeyLocal;
        private string commandNameKeyLocal = "command.note.move";

        public NoteMoveEditState(
            Control control,
            PianoRollViewModel vm,
            IValueTip valueTip,
            Guid noteId,
            bool duplicate = false) : base(control, vm, valueTip) {
            this.noteId = noteId;
            this.playTone = vm.NotesViewModel.PlayTone;
            if (duplicate) {
                this.duplicated = false;
                commandNameKeyLocal = "command.note.duplicate";
            }
            var notesVm = vm.NotesViewModel;
            if (!notesVm.Selection.Contains(noteId)) {
                notesVm.SelectNote(noteId);
            }
        }
        public override void Begin(IPointer pointer, Point point) {
            base.Begin(pointer, point);
            var notesVm = vm.NotesViewModel;
            var doc = DocManager.Inst.ProjectDoc;
            if (notesVm.PartId is not Guid partId || !doc.TryGetVoicePart(partId, out var partDoc) ||
                partDoc.FindNote(noteId) is not { } noteDoc) {
                return;
            }
            xOffset = point.X - notesVm.TickToneToPoint(noteDoc.Position, 0).X;
            if (playTone) {
                if (PlaybackManager.Inst.PlayingMaster) {
                    PlaybackManager.Inst.StopPlayback();
                }
                activeTone = noteDoc.Tone;
                PlaybackManager.Inst.PlayTone(MusicMath.ToneToFreq(noteDoc.Tone), NotePreview.Gain(noteDoc));
            }
        }
        public override void Update(IPointer pointer, Point point) {
            var delta = point - startPoint;
            if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 4) {
                return;
            }
            var doc = DocManager.Inst.ProjectDoc;
            var notesVm = vm.NotesViewModel;
            if (notesVm.PartId is not Guid partId || !doc.TryGetVoicePart(partId, out var partDoc) ||
                partDoc.FindNote(noteId) is not { } noteDoc) {
                return;
            }

            int deltaTone = notesVm.PointToTone(point) - noteDoc.Tone;
            int minDeltaTone;
            int maxDeltaTone;
            var selectedDocs = notesVm.Selection.ToDocList();
            if (selectedDocs.Count > 0) {
                minDeltaTone = -selectedDocs.Min(p => p.Tone);
                maxDeltaTone = ViewConstants.MaxTone - 1 - selectedDocs.Max(p => p.Tone);
            } else {
                minDeltaTone = -noteDoc.Tone;
                maxDeltaTone = ViewConstants.MaxTone - 1 - noteDoc.Tone;
            }
            deltaTone = Math.Clamp(deltaTone, minDeltaTone, maxDeltaTone);

            int snapUnit = doc.Resolution * 4 / notesVm.SnapDiv;
            int newPos = notesVm.PointToTick(point - new Point(xOffset, 0));
            if (notesVm.IsSnapOn) {
                newPos = (int)Math.Floor((double)newPos / snapUnit) * snapUnit;
            }
            int deltaTick = newPos - noteDoc.Position;
            int minDeltaTick;
            int maxDeltaTick;
            if (selectedDocs.Count > 0) {
                minDeltaTick = -selectedDocs.Min(n => n.Position);
                maxDeltaTick = partDoc.Duration - selectedDocs.Max(n => n.End);
            } else {
                minDeltaTick = -noteDoc.Position;
                maxDeltaTick = partDoc.Duration - noteDoc.End;
            }
            deltaTick = Math.Clamp(deltaTick, minDeltaTick, maxDeltaTick);

            if (playTone) {
                int tone = notesVm.PointToTone(point);
                if (activeTone != tone) {
                    PlaybackManager.Inst.EndTone(MusicMath.ToneToFreq(activeTone));
                    PlaybackManager.Inst.PlayTone(MusicMath.ToneToFreq(tone));
                    activeTone = tone;
                }
            }

            if (deltaTone == 0 && deltaTick == 0) {
                return;
            }

            List<Guid> targetIds;
            if (!duplicated) {
                var clones = new List<NoteDoc>(Math.Max(1, selectedDocs.Count));
                Guid clonedLeadId = Guid.NewGuid();
                for (int i = 0; i < selectedDocs.Count; i++) {
                    var n = selectedDocs[i];
                    if (n.Id == noteId) {
                        clones.Add(n with { Id = clonedLeadId });
                    } else {
                        clones.Add(n with { Id = Guid.NewGuid() });
                    }
                }
                if (selectedDocs.All(n => n.Id != noteId)) {
                    clones.Add(noteDoc with { Id = clonedLeadId });
                }
                noteId = clonedLeadId;
                targetIds = clones.Select(n => n.Id).ToList();
                DocManager.Inst.ExecuteCmd(new AddNoteCommand(partId, clones));
                notesVm.Selection.SelectIds(targetIds);
                MessageBus.Current.SendMessage(new NotesSelectionEvent(notesVm.Selection));
                duplicated = true;
            } else {
                targetIds = selectedDocs.Count > 0
                    ? selectedDocs.Select(n => n.Id).ToList()
                    : new List<Guid> { noteId };
            }
            if (targetIds.Count == 1) {
                DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, targetIds[0], deltaTick, deltaTone));
            } else {
                DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, targetIds, deltaTick, deltaTone));
            }
        }
        public override void End(IPointer pointer, Point point) {
            base.End(pointer, point);
            if (playTone) {
                PlaybackManager.Inst.EndTone(MusicMath.ToneToFreq(activeTone));
            }
        }
    }

    class NoteDrawEditState : NoteEditState {
        private Guid? noteId;
        private bool playTone;
        private int activeTone;
        protected override string? commandNameKey => "command.note.add";

        public NoteDrawEditState(
            Control control,
            PianoRollViewModel vm,
            IValueTip valueTip,
            bool playTone) : base(control, vm, valueTip) {
            this.playTone = playTone;
        }
        public override void Begin(IPointer pointer, Point point) {
            base.Begin(pointer, point);
            var added = vm.NotesViewModel.MaybeAddNote(point, false);
            noteId = added?.Id;
            var doc = DocManager.Inst.ProjectDoc;
            if (noteId is not Guid id || vm.NotesViewModel.PartId is not Guid partId ||
                !doc.TryGetVoicePart(partId, out var partDoc) || partDoc.FindNote(id) is not { } noteDoc) {
                return;
            }
            if (playTone) {
                if (PlaybackManager.Inst.PlayingMaster) {
                    // Stop playback if playing project
                    PlaybackManager.Inst.StopPlayback();
                }
                activeTone = noteDoc.Tone;
                PlaybackManager.Inst.PlayTone(MusicMath.ToneToFreq(noteDoc.Tone), NotePreview.Gain(noteDoc));
            }
        }
        public override void Update(IPointer pointer, Point point) {
            var notesVm = vm.NotesViewModel;
            var doc = DocManager.Inst.ProjectDoc;
            if (noteId is not Guid id || notesVm.PartId is not Guid partId ||
                !doc.TryGetVoicePart(partId, out var partDoc) || partDoc.FindNote(id) is not { } noteDoc) {
                return;
            }
            int tone = notesVm.PointToTone(point);
            if (playTone && activeTone != tone) {
                // Tone has changed
                PlaybackManager.Inst.EndTone(MusicMath.ToneToFreq(activeTone));
                PlaybackManager.Inst.PlayTone(MusicMath.ToneToFreq(tone));
                activeTone = tone;
            }
            int deltaTone = tone - noteDoc.Tone;
            int snapUnit = doc.Resolution * 4 / notesVm.SnapDiv;
            int newEnd = notesVm.PointToTick(point);
            if (notesVm.IsSnapOn) {
                newEnd = (int)Math.Floor((double)newEnd / snapUnit + 1) * snapUnit;
            }
            int deltaDuration = newEnd - noteDoc.End;
            int minNoteTicks = notesVm.IsSnapOn ? snapUnit : 15;
            if (deltaDuration < 0) {
                int maxNegDelta = noteDoc.Duration - minNoteTicks;
                var selDocs = notesVm.Selection.ToDocList();
                if (selDocs.Count > 0) {
                    maxNegDelta = selDocs.Min(n => n.Duration - minNoteTicks);
                }
                if (notesVm.IsSnapOn && snapUnit > 0) {
                    maxNegDelta = (int)Math.Floor((double)maxNegDelta / snapUnit) * snapUnit;
                }
                deltaDuration = Math.Max(deltaDuration, -maxNegDelta);
            }
            if (deltaTone != 0) {
                DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, id, 0, deltaTone));
            }
            int updatedDuration = noteDoc.Duration + deltaDuration;
            if (deltaDuration != 0) {
                DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, id, deltaDuration));
            }
            valueTip.UpdateValueTip(updatedDuration.ToString());
        }
        public override void End(IPointer pointer, Point point) {
            base.End(pointer, point);
            if (playTone) {
                PlaybackManager.Inst.EndTone(MusicMath.ToneToFreq(activeTone));
            }
        }
    }

    class NoteResizeEditState : NoteEditState {
        public readonly Guid noteId;
        public readonly bool fromStart;
        protected override string? commandNameKey => "command.note.edit";

        public NoteResizeEditState(
            Control control,
            PianoRollViewModel vm,
            IValueTip valueTip,
            Guid noteId,
            bool fromStart = false) : base(control, vm, valueTip) {
            this.noteId = noteId;
            var notesVm = vm.NotesViewModel;
            if (!notesVm.Selection.Contains(noteId)) {
                notesVm.DeselectNotes();
            }
            this.fromStart = fromStart;
        }
        public override void Update(IPointer pointer, Point point) {
            var notesVm = vm.NotesViewModel;
            var doc = DocManager.Inst.ProjectDoc;
            if (notesVm.PartId is not Guid partId || !doc.TryGetVoicePart(partId, out var partDoc) ||
                partDoc.FindNote(noteId) is not { } noteDoc) {
                return;
            }
            int snapUnit = doc.Resolution * 4 / notesVm.SnapDiv;
            int newTick = notesVm.PointToTick(point);
            if (notesVm.IsSnapOn) {
                newTick = fromStart
                    ? (int)Math.Floor((double)newTick / snapUnit) * snapUnit
                    : (int)Math.Floor((double)newTick / snapUnit) * snapUnit + snapUnit;
            }

            int deltaDuration = fromStart
                ? noteDoc.Position - newTick
                : newTick - noteDoc.End;
            int minNoteTicks = notesVm.IsSnapOn ? snapUnit : 15;
            var selectedDocs = notesVm.Selection.ToDocList();
            if (deltaDuration < 0) {
                int maxNegDelta = noteDoc.Duration - minNoteTicks;
                if (selectedDocs.Count > 0) {
                    maxNegDelta = selectedDocs.Min(n => n.Duration - minNoteTicks);
                }
                if (notesVm.IsSnapOn && snapUnit > 0) {
                    maxNegDelta = (int)Math.Floor((double)maxNegDelta / snapUnit) * snapUnit;
                }
                deltaDuration = Math.Max(deltaDuration, -maxNegDelta);
            }

            // Prevent note from moving past part start (position < 0)
            if (fromStart) {
                deltaDuration = Math.Min(deltaDuration, noteDoc.Position);
            }
            if (deltaDuration == 0) {
                valueTip.UpdateValueTip(noteDoc.Duration.ToString());
                return;
            }
            // Resize current note
            if (selectedDocs.Count <= 1) {
                if (fromStart) {
                    DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, noteId, -deltaDuration, 0));
                }
                DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, noteId, deltaDuration));
            } else {
                var ids = selectedDocs.Select(n => n.Id).ToList();
                if (fromStart) {
                    DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, ids, -deltaDuration, 0));
                }
                DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, ids, deltaDuration));
            }
            valueTip.UpdateValueTip((noteDoc.Duration + deltaDuration).ToString());
        }
    }

    class NoteSplitEditState : NoteEditState {
        public readonly Guid noteId;
        private Guid? newNoteId;
        private int oldDur;
        protected override string? commandNameKey => "command.note.split";

        public NoteSplitEditState(
            Control control,
            PianoRollViewModel vm,
            IValueTip valueTip,
            Guid noteId) : base(control, vm, valueTip) {
            this.noteId = noteId;
            var notesVm = vm.NotesViewModel;
            if (!notesVm.Selection.Contains(noteId)) {
                notesVm.DeselectNotes();
            }
            var doc = DocManager.Inst.ProjectDoc;
            if (notesVm.PartId is Guid partId && doc.TryGetVoicePart(partId, out var partDoc) &&
                partDoc.FindNote(noteId) is { } noteDoc) {
                oldDur = noteDoc.Duration;
            }
        }

        public override void Begin(IPointer pointer, Point point) {
            base.Begin(pointer, point);   // mouse-specific: capture the pointer, open the undo group
            BeginSplit(point);            // the actual split logic
        }

        public override void Update(IPointer pointer, Point point) {
            UpdateSplit(point);
        }

        /// <summary>
        /// Starts a keyboard-driven split. Returns false if nothing could be split
        /// (e.g. the note is too short), in which case no new note was created.
        /// </summary>
        public bool BeginKeyboardSplit(Point point) {
            DocManager.Inst.StartUndoGroup(commandNameKey);
            BeginSplit(point);
            UpdateSplit(point);
            return newNoteId != null;
        }

        /// <summary>Moves the cut of an ongoing keyboard split to the given point.</summary>
        public void MoveKeyboardSplit(Point point) {
            UpdateSplit(point);
        }

        /// <summary>Ends the keyboard split by closing the undo group.</summary>
        public void EndKeyboardSplit() {
            DocManager.Inst.EndUndoGroup();
        }

        private void BeginSplit(Point point) {
            var notesVm = vm.NotesViewModel;
            var doc = DocManager.Inst.ProjectDoc;
            if (notesVm.PartId is not Guid partId || !doc.TryGetVoicePart(partId, out var partDoc) ||
                partDoc.FindNote(noteId) is not { } noteDoc) {
                return;
            }
            int snapUnit = doc.Resolution * 4 / notesVm.SnapDiv;
            if (noteDoc.Duration <= snapUnit) {
                return;
            }
            int minNoteTicks = notesVm.IsSnapOn ? snapUnit : 15;
            int maxLeftNoteTicks = notesVm.IsSnapOn && snapUnit > 0
                ? (noteDoc.Duration - 1) / snapUnit * snapUnit
                : noteDoc.Duration - 15;
            if (maxLeftNoteTicks < minNoteTicks) {
                return;
            }
            var added = notesVm.MaybeAddNote(point, false);
            if (added == null) {
                return;
            }
            newNoteId = added.Id;
        }

        private void UpdateSplit(Point point) {
            var notesVm = vm.NotesViewModel;
            var doc = DocManager.Inst.ProjectDoc;
            if (notesVm.PartId is not Guid partId || newNoteId is not Guid addedId ||
                !doc.TryGetVoicePart(partId, out var partDoc) ||
                partDoc.FindNote(noteId) is not { } noteDoc ||
                partDoc.FindNote(addedId) is not { } newNoteDoc) {
                return;
            }
            int snapUnit = doc.Resolution * 4 / notesVm.SnapDiv;
            int tick = notesVm.PointToTick(point);
            int roundedSnappedTick = (int)Math.Round((double)tick / snapUnit) * snapUnit;
            int deltaDuration = notesVm.IsSnapOn
                ? roundedSnappedTick - noteDoc.End
                : tick - noteDoc.End;
            int minNoteTicks = notesVm.IsSnapOn ? snapUnit : 15;

            int maxNegDelta = noteDoc.Duration - minNoteTicks;
            if (notesVm.IsSnapOn && snapUnit > 0) {
                maxNegDelta = (int)Math.Floor((double)maxNegDelta / snapUnit) * snapUnit;
            }

            int maxNoteTicks = (notesVm.IsSnapOn && snapUnit > 0)
                ? (oldDur - 1) / snapUnit * snapUnit
                : oldDur - 15;
            int maxDelta = maxNoteTicks - noteDoc.Duration;
            if (maxDelta < -maxNegDelta) {
                maxNegDelta = -maxDelta;
            }

            deltaDuration = Math.Clamp(deltaDuration, -maxNegDelta, maxDelta);

            if (deltaDuration == 0) {
                valueTip.UpdateValueTip(noteDoc.Duration.ToString());
                return;
            }
            if (noteDoc.Duration + deltaDuration < oldDur) {
                DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, addedId, -deltaDuration));
                DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, noteId, deltaDuration));
                // Re-read fresh note durations after resize commands.
                doc = DocManager.Inst.ProjectDoc;
                if (doc.TryGetVoicePart(partId, out partDoc) &&
                    partDoc.FindNote(noteId) is { } curNote &&
                    partDoc.FindNote(addedId) is { } curNewNote) {
                    noteDoc = curNote;
                    newNoteDoc = curNewNote;
                }
                if (noteDoc.Duration > oldDur - 10) {
                    DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, noteId, oldDur - noteDoc.Duration - 10));
                }
                doc = DocManager.Inst.ProjectDoc;
                if (doc.TryGetVoicePart(partId, out partDoc) &&
                    partDoc.FindNote(noteId) is { } curNote2 &&
                    partDoc.FindNote(addedId) is { } curNewNote2) {
                    noteDoc = curNote2;
                    newNoteDoc = curNewNote2;
                }
                if (noteDoc.Duration + newNoteDoc.Duration > oldDur) {
                    DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, addedId, -(noteDoc.Duration + newNoteDoc.Duration - oldDur)));
                }
                doc = DocManager.Inst.ProjectDoc;
                if (doc.TryGetVoicePart(partId, out partDoc) &&
                    partDoc.FindNote(noteId) is { } curNote3 &&
                    partDoc.FindNote(addedId) is { } curNewNote3) {
                    noteDoc = curNote3;
                    newNoteDoc = curNewNote3;
                }
                DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, addedId, noteDoc.End - newNoteDoc.Position, 0));
                doc = DocManager.Inst.ProjectDoc;
                if (doc.TryGetVoicePart(partId, out partDoc) &&
                    partDoc.FindNote(noteId) is { } curNote4 &&
                    partDoc.FindNote(addedId) is { } curNewNote4) {
                    noteDoc = curNote4;
                    newNoteDoc = curNewNote4;
                }
            }

            valueTip.UpdateValueTip(noteDoc.Duration.ToString());
        }
    }

    class NoteEraseEditState : NoteEditState {
        public override MouseButton MouseButton => mouseButton;
        private MouseButton mouseButton;
        protected override bool ShowValueTip => false;
        protected override string? commandNameKey => "command.note.delete";

        public NoteEraseEditState(
            Control control,
            PianoRollViewModel vm,
            IValueTip valueTip,
            MouseButton mouseButton) : base(control, vm, valueTip) {
            this.mouseButton = mouseButton;
        }
        public override void Update(IPointer pointer, Point point) {
            var notesVm = vm.NotesViewModel;
            var noteHitInfo = notesVm.HitTest.HitTestNote(point);
            if (noteHitInfo.hitBody && notesVm.PartId is Guid partId && noteHitInfo.NoteId != Guid.Empty) {
                DocManager.Inst.ExecuteCmd(new RemoveNoteCommand(partId, noteHitInfo.NoteId));
            }
        }
    }

    class NotePanningState : NoteEditState {
        public override MouseButton MouseButton => MouseButton.Middle;
        protected override bool ShowValueTip => false;
        public NotePanningState(
            Control control,
            PianoRollViewModel vm,
            IValueTip valueTip) : base(control, vm, valueTip) { }
        public override void Begin(IPointer pointer, Point point) {
            pointer.Capture(control);
            startPoint = point;
        }
        public override void End(IPointer pointer, Point point) {
            pointer.Capture(null);
        }
        public override void Update(IPointer pointer, Point point) {
            var notesVm = vm.NotesViewModel;
            double deltaX = (point.X - startPoint.X) / notesVm.TickWidth;
            double deltaY = (point.Y - startPoint.Y) / notesVm.TrackHeight;
            startPoint = point;
            notesVm.TickOffset = notesVm.ClampTickOffset(notesVm.TickOffset - deltaX);
            notesVm.TrackOffset = Math.Max(0, notesVm.TrackOffset - deltaY);
        }
    }
}
