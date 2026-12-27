using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace OpenUtau.App.Controls {
    internal enum NoteParameterKind { Velocity, Pan, Volume }
    /// <summary>
    /// The fixed three-slot note parameter lane. The middle canvas shows the selected
    /// slot's values using the original group-line layout: notes sharing a start tick form
    /// one group, selected notes inside that group are edited instead of the whole group,
    /// and drags preview locally until pointer release.
    /// </summary>
    public sealed class NoteParameterCanvas : Control {
        public static readonly DirectProperty<NoteParameterCanvas, double> TickWidthProperty =
            AvaloniaProperty.RegisterDirect<NoteParameterCanvas, double>(
                nameof(TickWidth),
                o => o.TickWidth,
                (o, v) => o.TickWidth = v);
        public static readonly DirectProperty<NoteParameterCanvas, double> TickOffsetProperty =
            AvaloniaProperty.RegisterDirect<NoteParameterCanvas, double>(
                nameof(TickOffset),
                o => o.TickOffset,
                (o, v) => o.TickOffset = v);
        public static readonly DirectProperty<NoteParameterCanvas, Guid?> PartIdProperty =
            AvaloniaProperty.RegisterDirect<NoteParameterCanvas, Guid?>(
                nameof(PartId),
                o => o.PartId,
                (o, v) => o.PartId = v);

        public double TickWidth {
            get => tickWidth;
            private set => SetAndRaise(TickWidthProperty, ref tickWidth, value);
        }
        public double TickOffset {
            get => tickOffset;
            private set => SetAndRaise(TickOffsetProperty, ref tickOffset, value);
        }
        public Guid? PartId {
            get => partId;
            set => SetAndRaise(PartIdProperty, ref partId, value);
        }

        private double tickWidth = 1;
        private double tickOffset;
        private Guid? partId;
        private readonly HashSet<Guid> selectedNoteIds = new HashSet<Guid>();
        private readonly Dictionary<Guid, double> previewValues = new Dictionary<Guid, double>();
        private double[]? groupPositions;
        private bool dragging;
        private int dragGroup = -1;
        private double dragStartValue;
        private double dragStartY;
        private NoteDoc[] dragGroupNotes = Array.Empty<NoteDoc>();
        private double dragLastValue;
        private Point lastPointer;
        private double lastLaneHeight = 150;
        private bool pointerCaptured;
        private NoteParameterKind activeKind = NoteParameterKind.Velocity;

        public NoteParameterCanvas() {
            ClipToBounds = true;
            MessageBus.Current.Listen<NotesRefreshEvent>()
                .Subscribe(_ => InvalidateVisual());
            MessageBus.Current.Listen<NotesSelectionEvent>()
                .Subscribe(e => {
                    selectedNoteIds.Clear();
                    selectedNoteIds.UnionWith(e.selectedNoteIds);
                    selectedNoteIds.UnionWith(e.tempSelectedNoteIds);
                    InvalidateVisual();
                });
            MessageBus.Current.Listen<ThemeChangedEvent>()
                .Subscribe(_ => InvalidateVisual());
            MessageBus.Current.Listen<NoteParameterSelectionEvent>()
                .Subscribe(e => {
                    activeKind = (NoteParameterKind)Math.Clamp(e.Index, 0, 2);
                    InvalidateVisual();
                });
            this.WhenAnyValue(x => x.PartId)
                .Subscribe(_ => {
                    previewValues.Clear();
                    dragging = false;
                    dragGroup = -1;
                    pointerCaptured = false;
                    InvalidateVisual();
                });
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
            base.OnPropertyChanged(change);
            if (change.Property == TickWidthProperty ||
                change.Property == TickOffsetProperty ||
                change.Property == PartIdProperty) {
                InvalidateVisual();
            }
        }

        private bool TryGetPart(out VoicePartDoc part, out ProjectDoc doc) {
            doc = DocManager.Inst.ProjectDoc;
            if (PartId is Guid id && doc.TryGetVoicePart(id, out var found)) {
                part = found;
                return true;
            }
            part = null!;
            return false;
        }

        private void RebuildGroups(VoicePartDoc part) {
            var ordered = part.Notes
                .OrderBy(n => n.Position)
                .ThenBy(n => n.Tone)
                .ThenBy(n => n.Id)
                .ToArray();
            var positions = new List<double>();
            for (int i = 0; i < ordered.Length; i++) {
                if (i > 0 && ordered[i].Position == ordered[i - 1].Position) {
                    continue;
                }
                positions.Add(ordered[i].Position);
            }
            groupPositions = positions.ToArray();
        }

        private static double Normalize(NoteParameterKind kind, NoteDoc note) {
            return kind switch {
                NoteParameterKind.Velocity => (note.Velocity - NoteDoc.MinVelocity) /
                    (double)(NoteDoc.MaxVelocity - NoteDoc.MinVelocity),
                NoteParameterKind.Pan => note.Pan / (double)NoteDoc.MaxPan,
                NoteParameterKind.Volume => (note.VolumeDb - NoteDoc.MinVolumeDb) /
                    (NoteDoc.MaxVolumeDb - NoteDoc.MinVolumeDb),
                _ => 0,
            };
        }

        private static double DefaultNormalize(NoteParameterKind kind) {
            return kind switch {
                NoteParameterKind.Velocity => 100.0 / 127.0,
                NoteParameterKind.Pan => 0.5,
                NoteParameterKind.Volume => (0 - NoteDoc.MinVolumeDb) / (NoteDoc.MaxVolumeDb - NoteDoc.MinVolumeDb),
                _ => 0.5,
            };
        }

        private static NoteDoc ApplyValue(NoteParameterKind kind, NoteDoc note, double normalized) {
            normalized = Math.Clamp(normalized, 0, 1);
            return kind switch {
                NoteParameterKind.Velocity => NoteDoc.Normalize(note with {
                    Velocity = (int)Math.Round(NoteDoc.MinVelocity +
                        normalized * (NoteDoc.MaxVelocity - NoteDoc.MinVelocity)),
                }),
                NoteParameterKind.Pan => NoteDoc.Normalize(note with {
                    Pan = (int)Math.Round(normalized * NoteDoc.MaxPan),
                }),
                NoteParameterKind.Volume => NoteDoc.Normalize(note with {
                    VolumeDb = Math.Round(
                        NoteDoc.MinVolumeDb + normalized * (NoteDoc.MaxVolumeDb - NoteDoc.MinVolumeDb),
                        1),
                }),
                _ => note,
            };
        }

        private double RawValue(NoteDoc note) {
            return previewValues.TryGetValue(note.Id, out var preview)
                ? preview
                : Normalize(activeKind, note);
        }

        private double GroupValue(NoteDoc[] groupNotes) {
            if (groupNotes.Length == 0) {
                return DefaultNormalize(activeKind);
            }
            var selected = groupNotes.Where(n => selectedNoteIds.Contains(n.Id)).ToArray();
            var targetNotes = selected.Length > 0 ? selected : groupNotes;
            return targetNotes.Average(RawValue);
        }

        private void ApplyGroupDelta(NoteDoc[] groupNotes, double delta) {
            var selected = groupNotes.Where(n => selectedNoteIds.Contains(n.Id)).ToArray();
            var targetNotes = selected.Length > 0 ? selected : groupNotes;
            foreach (var note in targetNotes) {
                double current = RawValue(note);
                previewValues[note.Id] = Math.Clamp(current + delta, 0.0, 1.0);
            }
        }

        private int GroupEnd(VoicePartDoc part, int position) {
            int end = position;
            foreach (var note in part.Notes) {
                if (note.Position == position && note.End > end) {
                    end = note.End;
                }
            }
            return end;
        }

        private static string ValueText(NoteParameterKind kind, double normalized) {
            normalized = Math.Clamp(normalized, 0, 1);
            return kind switch {
                NoteParameterKind.Velocity => ((int)Math.Round(NoteDoc.MinVelocity +
                    normalized * (NoteDoc.MaxVelocity - NoteDoc.MinVelocity))).ToString(),
                NoteParameterKind.Pan => $"{(int)Math.Round(normalized * NoteDoc.MaxPan)}",
                NoteParameterKind.Volume => $"{NoteDoc.MinVolumeDb + normalized * (NoteDoc.MaxVolumeDb - NoteDoc.MinVolumeDb):0.#} dB",
                _ => string.Empty,
            };
        }

        public override void Render(DrawingContext context) {
            base.Render(context);
            context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            if (!TryGetPart(out var part, out _)) {
                return;
            }
            RebuildGroups(part);
            if (groupPositions == null || groupPositions.Length == 0) {
                return;
            }
            double height = Math.Max(Bounds.Height, 1);
            lastLaneHeight = height;
            double top = 6;
            double bottom = Math.Max(height - 18, top + 1);
            double usable = Math.Max(bottom - top, 1);

            double defaultY = bottom - usable * DefaultNormalize(activeKind);
            var dashedPen = new Pen(ThemeManager.NeutralAccentBrushSemi, 1, new DashStyle(new double[] { 4, 4 }, 0));
            context.DrawLine(dashedPen, new Point(0, defaultY), new Point(Bounds.Width, defaultY));

            for (int group = 0; group < groupPositions.Length; group++) {
                int position = (int)groupPositions[group];
                var groupNotes = part.Notes.Where(n => n.Position == position).ToArray();
                if (groupNotes.Length == 0) {
                    continue;
                }
                int end = GroupEnd(part, position);
                int barEnd = group + 1 < groupPositions.Length
                    ? (int)groupPositions[group + 1]
                    : end;
                if (barEnd <= position) {
                    barEnd = Math.Max(position + 1, end);
                }
                double x0 = (position - TickOffset) * TickWidth;
                double x1 = (barEnd - TickOffset) * TickWidth;
                if (x1 < -8 || x0 > Bounds.Width + 8) {
                    continue;
                }
                x0 = Math.Max(0, x0);
                x1 = Math.Min(Bounds.Width, x1);
                if (x1 <= x0) {
                    continue;
                }
                double value = GroupValue(groupNotes);
                double y = bottom - usable * Math.Clamp(value, 0.0, 1.0);
                bool anySelected = groupNotes.Any(n => selectedNoteIds.Contains(n.Id));
                var pen = anySelected
                    ? ThemeManager.AccentPen2Thickness3
                    : ThemeManager.AccentPen1Thickness3;
                context.DrawLine(pen, new Point(x0, y), new Point(x1, y));
                context.DrawEllipse(
                    anySelected ? ThemeManager.AccentBrush2 : ThemeManager.AccentBrush1,
                    null,
                    new Point(x0, y),
                    3.5,
                    3.5);
                if (anySelected) {
                    context.DrawRectangle(
                        null,
                        new Pen(ThemeManager.AccentBrush2, 1),
                        new Rect(x0, top, Math.Max(1, x1 - x0), usable));
                }
                if (x1 - x0 >= 28) {
                    var text = TextLayoutCache.Get(ValueText(activeKind, value), ThemeManager.ForegroundBrush, 10);
                    text.Draw(context, new Point(x0 + 4, Math.Max(top, y - 14)));
                }
            }
        }

        private int HitGroup(Point point, out VoicePartDoc part) {
            part = null!;
            if (!TryGetPart(out var p, out _)) {
                return -1;
            }
            part = p;
            RebuildGroups(part);
            if (groupPositions == null || groupPositions.Length == 0) {
                return -1;
            }
            double height = Math.Max(Bounds.Height, 1);
            double top = 6;
            double bottom = Math.Max(height - 18, top + 1);
            double usable = Math.Max(bottom - top, 1);
            double best = double.MaxValue;
            int bestGroup = -1;
            for (int i = 0; i < groupPositions.Length; i++) {
                int position = (int)groupPositions[i];
                var groupNotes = part.Notes.Where(n => n.Position == position).ToArray();
                if (groupNotes.Length == 0) {
                    continue;
                }
                int end = GroupEnd(part, position);
                int barEnd = i + 1 < groupPositions.Length
                    ? (int)groupPositions[i + 1]
                    : end;
                if (barEnd <= position) {
                    barEnd = Math.Max(position + 1, end);
                }
                double x0 = (position - TickOffset) * TickWidth;
                double x1 = (barEnd - TickOffset) * TickWidth;
                if (point.X < x0 - 4 || point.X > x1 + 4) {
                    continue;
                }
                double value = GroupValue(groupNotes);
                double y = bottom - usable * Math.Clamp(value, 0.0, 1.0);
                bool nearStart = Math.Abs(point.X - x0) <= 8;
                bool nearBar = Math.Abs(point.Y - y) <= 8;
                if (!nearStart && !nearBar) {
                    continue;
                }
                double distance = nearStart ? Math.Abs(point.X - x0) : Math.Abs(point.Y - y);
                if (distance < best) {
                    best = distance;
                    bestGroup = i;
                }
            }
            return bestGroup;
        }

        private void CommitPreview(Guid partId, VoicePartDoc part) {
            if (previewValues.Count == 0) {
                return;
            }
            var changed = new Dictionary<Guid, NoteDoc>();
            foreach (var note in part.Notes) {
                if (!previewValues.TryGetValue(note.Id, out var normalized)) {
                    continue;
                }
                var updated = ApplyValue(activeKind, note, normalized);
                if (updated != note) {
                    changed[note.Id] = updated;
                }
            }
            if (changed.Count == 0) {
                previewValues.Clear();
                return;
            }
            DocManager.Inst.StartUndoGroup("command.note.parameters");
            DocManager.Inst.ExecuteCmd(new ChangeNoteParametersCommand(partId, changed));
            DocManager.Inst.EndUndoGroup();
            previewValues.Clear();
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e) {
            base.OnPointerPressed(e);
            if (!TryGetPart(out var part, out _)) {
                return;
            }
            var point = e.GetPosition(this);
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsRightButtonPressed) {
                int group = HitGroup(point, out _);
                if (group < 0 || groupPositions == null) {
                    return;
                }
                int position = (int)groupPositions[group];
                var groupNotes = part.Notes.Where(n => n.Position == position).ToArray();
                var changed = new Dictionary<Guid, NoteDoc>();
                foreach (var note in groupNotes) {
                    var updated = ApplyValue(activeKind, note, DefaultNormalize(activeKind));
                    if (updated != note) {
                        changed[note.Id] = updated;
                    }
                }
                if (changed.Count > 0 && PartId is Guid partId) {
                    DocManager.Inst.StartUndoGroup("command.note.parameters.reset");
                    DocManager.Inst.ExecuteCmd(new ChangeNoteParametersCommand(partId, changed));
                    DocManager.Inst.EndUndoGroup();
                }
                e.Handled = true;
                return;
            }
            if (!props.IsLeftButtonPressed) {
                return;
            }
            int hit = HitGroup(point, out _);
            if (hit < 0 || groupPositions == null) {
                return;
            }
            dragging = true;
            dragGroup = hit;
            dragGroupNotes = part.Notes.Where(n => n.Position == (int)groupPositions[hit]).ToArray();
            dragStartValue = GroupValue(dragGroupNotes);
            dragLastValue = dragStartValue;
            dragStartY = point.Y;
            lastPointer = point;
            pointerCaptured = true;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e) {
            base.OnPointerMoved(e);
            lastPointer = e.GetPosition(this);
            if (!dragging || dragGroup < 0 || !pointerCaptured) {
                return;
            }
            double usable = Math.Max(lastLaneHeight - 24, 1);
            double delta = (dragStartY - lastPointer.Y) / usable;
            double nextValue = Math.Clamp(dragStartValue + delta, 0.0, 1.0);
            double step = nextValue - dragLastValue;
            if (Math.Abs(step) > 0.0001) {
                ApplyGroupDelta(dragGroupNotes, step);
                dragLastValue = nextValue;
                InvalidateVisual();
            }
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e) {
            base.OnPointerReleased(e);
            if (!dragging) {
                return;
            }
            if (TryGetPart(out var part, out _)) {
                if (PartId is Guid partId) {
                    CommitPreview(partId, part);
                }
            }
            dragging = false;
            dragGroup = -1;
            if (pointerCaptured) {
                pointerCaptured = false;
                e.Pointer.Capture(null);
            }
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
            base.OnPointerCaptureLost(e);
            dragging = false;
            dragGroup = -1;
            previewValues.Clear();
            pointerCaptured = false;
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e) {
            base.OnPointerWheelChanged(e);
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt) || !TryGetPart(out var part, out _)) {
                return;
            }
            if (PartId is not Guid partId) {
                return;
            }
            var changed = new Dictionary<Guid, NoteDoc>();
            double step = activeKind switch {
                NoteParameterKind.Velocity => 4.0 / 126.0 * Math.Sign(e.Delta.Y),
                NoteParameterKind.Pan => 4.0 / 127.0 * Math.Sign(e.Delta.Y),
                NoteParameterKind.Volume => 1.0 / 44.0 * Math.Sign(e.Delta.Y),
                _ => 0,
            };
            if (step == 0) {
                return;
            }
            IEnumerable<NoteDoc> targets;
            if (selectedNoteIds.Count > 0) {
                targets = part.Notes.Where(n => selectedNoteIds.Contains(n.Id));
            } else {
                int group = HitGroup(e.GetPosition(this), out _);
                if (group < 0 || groupPositions == null) {
                    return;
                }
                int position = (int)groupPositions[group];
                targets = part.Notes.Where(n => n.Position == position);
            }
            foreach (var note in targets) {
                double next = Math.Clamp(Normalize(activeKind, note) + step, 0, 1);
                var updated = ApplyValue(activeKind, note, next);
                if (updated != note) {
                    changed[note.Id] = updated;
                }
            }
            if (changed.Count > 0) {
                DocManager.Inst.StartUndoGroup("command.note.parameters");
                DocManager.Inst.ExecuteCmd(new ChangeNoteParametersCommand(partId, changed));
                DocManager.Inst.EndUndoGroup();
            }
            e.Handled = true;
        }
    }
}
