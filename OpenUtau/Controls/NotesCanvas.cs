using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace OpenUtau.App.Controls {
    class NotesCanvas : Control {
        public static readonly DirectProperty<NotesCanvas, double> TickWidthProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, double>(
                nameof(TickWidth),
                o => o.TickWidth,
                (o, v) => o.TickWidth = v);
        public static readonly DirectProperty<NotesCanvas, double> TrackHeightProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, double>(
                nameof(TrackHeight),
                o => o.TrackHeight,
                (o, v) => o.TrackHeight = v);
        public static readonly DirectProperty<NotesCanvas, double> TickOffsetProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, double>(
                nameof(TickOffset),
                o => o.TickOffset,
                (o, v) => o.TickOffset = v);
        public static readonly DirectProperty<NotesCanvas, double> TrackOffsetProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, double>(
                nameof(TrackOffset),
                o => o.TrackOffset,
                (o, v) => o.TrackOffset = v);
        public static readonly DirectProperty<NotesCanvas, Guid?> PartIdProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, Guid?>(
                nameof(PartId),
                o => o.PartId,
                (o, v) => o.PartId = v);
        public static readonly DirectProperty<NotesCanvas, bool> ShowPlaybackNoteHighlightProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, bool>(
                nameof(ShowPlaybackNoteHighlight),
                o => o.ShowPlaybackNoteHighlight,
                (o, v) => o.ShowPlaybackNoteHighlight = v);
        public static readonly DirectProperty<NotesCanvas, bool> ShowPlaybackNoteBounceProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, bool>(
                nameof(ShowPlaybackNoteBounce),
                o => o.ShowPlaybackNoteBounce,
                (o, v) => o.ShowPlaybackNoteBounce = v);
        public static readonly DirectProperty<NotesCanvas, int> PlayPosTickProperty =
            AvaloniaProperty.RegisterDirect<NotesCanvas, int>(
                nameof(PlayPosTick),
                o => o.PlayPosTick,
                (o, v) => o.PlayPosTick = v);

        public double TickWidth {
            get => tickWidth;
            private set => SetAndRaise(TickWidthProperty, ref tickWidth, value);
        }
        public double TrackHeight {
            get => trackHeight;
            private set => SetAndRaise(TrackHeightProperty, ref trackHeight, value);
        }
        public double TickOffset {
            get => tickOffset;
            private set => SetAndRaise(TickOffsetProperty, ref tickOffset, value);
        }
        public double TrackOffset {
            get => trackOffset;
            private set => SetAndRaise(TrackOffsetProperty, ref trackOffset, value);
        }
        public Guid? PartId {
            get => partId;
            set => SetAndRaise(PartIdProperty, ref partId, value);
        }
        public bool ShowPlaybackNoteHighlight {
            get => showPlaybackNoteHighlight;
            private set => SetAndRaise(ShowPlaybackNoteHighlightProperty, ref showPlaybackNoteHighlight, value);
        }
        public bool ShowPlaybackNoteBounce {
            get => showPlaybackNoteBounce;
            private set => SetAndRaise(ShowPlaybackNoteBounceProperty, ref showPlaybackNoteBounce, value);
        }
        public int PlayPosTick {
            get => playPosTick;
            private set => SetAndRaise(PlayPosTickProperty, ref playPosTick, value);
        }

        private double tickWidth;
        private double trackHeight;
        private double tickOffset;
        private double trackOffset;
        private Guid? partId;
        private bool showPlaybackNoteHighlight;
        private bool showPlaybackNoteBounce;
        private int playPosTick = int.MinValue;

        private readonly HashSet<Guid> activePlaybackNoteIds = new();
        private readonly Dictionary<Guid, float> playbackHighlights = new();
        private readonly Dictionary<Guid, double> playbackBounceElapsed = new();
        private DateTime highlightLastFrame = DateTime.UtcNow;
        private readonly DispatcherTimer highlightTimer;
        private readonly Dictionary<(Color from, Color to, byte amount), IBrush> highlightBrushes = new();
        private bool playbackSeekPending = true;
        private bool renderPassActive;
        private bool invalidatePending;

        private const double HoverGlowDuration = 0.12;
        private const float PlaybackHighlightFadeInPerSecond = 8.0f;
        private const float PlaybackHighlightFadeOutPerSecond = 6.2f;
        private const float PlaybackNoteBounceDuration = 0.25f;
        private const double PlaybackNoteBounceHeight = 12.0;
        private Guid? hoverNoteId;
        private Guid? fadingHoverNoteId;
        private float hoverGlow;
        private float hoverFadeGlow;
        private DateTime hoverLastFrame = DateTime.UtcNow;
        private readonly DispatcherTimer hoverTimer;
        private Point lastPointerPos;
        private readonly Dictionary<(Color color, byte alpha, int thickness), Pen> glowPens = new();

        private PolylineGeometry polylineGeometry = new PolylineGeometry();
        private Points points = new Points();

        private HashSet<Guid> selectedNoteIds = new HashSet<Guid>();
        private Geometry pointGeometry;

        private bool showGhostNotes = true;

        public NotesCanvas() {
            ClipToBounds = true;
            pointGeometry = new EllipseGeometry(new Rect(-2.5, -2.5, 5, 5));

            highlightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / 30.0) };
            highlightTimer.Tick += (_, _) => UpdatePlaybackHighlight(false);
            hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / 60.0) };
            hoverTimer.Tick += (_, _) => UpdateHoverGlow();

            MessageBus.Current.Listen<NotesRefreshEvent>()
                .Subscribe(_ => InvalidateVisual());
            MessageBus.Current.Listen<NotesSelectionEvent>()
                .Subscribe(e => {
                    selectedNoteIds.Clear();
                    selectedNoteIds.UnionWith(e.selectedNoteIds);
                    selectedNoteIds.UnionWith(e.tempSelectedNoteIds);
                    InvalidateVisual();
                });
            MessageBus.Current.Listen<PartRefreshEvent>()
                .Subscribe(_ => RefreshGhostNotes());
            this.WhenAnyValue(x => x.PartId)
                .Subscribe(id => {
                    if (id.HasValue) {
                        RefreshGhostNotes();
                        activePlaybackNoteIds.Clear();
                        playbackHighlights.Clear();
                        playbackBounceElapsed.Clear();
                        hoverNoteId = null;
                        fadingHoverNoteId = null;
                        hoverGlow = 0;
                        hoverFadeGlow = 0;
                        hoverTimer.Stop();
                    }
                });
        }

        void RefreshGhostNotes() {
            showGhostNotes = Convert.ToBoolean(Preferences.Default.ShowGhostNotes);
            InvalidateVisual();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
            base.OnPropertyChanged(change);
            if (change.Property == PlayPosTickProperty) {
                if (!ShowPlaybackNoteHighlight && !ShowPlaybackNoteBounce) {
                    return;
                }
                playbackSeekPending = true;
                UpdatePlaybackHighlight(true);
                return;
            }
            if (change.Property == ShowPlaybackNoteHighlightProperty ||
                change.Property == ShowPlaybackNoteBounceProperty) {
                playbackSeekPending = true;
                UpdatePlaybackHighlight(false);
                InvalidateVisual();
                return;
            }
            InvalidateVisual();
        }

        protected override void OnPointerMoved(PointerEventArgs e) {
            base.OnPointerMoved(e);
            lastPointerPos = e.GetPosition(this);
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) {
                SetHoveredNote(null);
            } else {
                UpdateHoveredNote();
            }
        }

        protected override void OnPointerExited(PointerEventArgs e) {
            base.OnPointerExited(e);
            SetHoveredNote(null);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e) {
            base.OnPointerPressed(e);
            SetHoveredNote(null);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e) {
            base.OnPointerReleased(e);
            UpdateHoveredNote();
        }

        void UpdateHoveredNote() {
            if (!Preferences.Default.NoteHoverGlow || !PartId.HasValue) {
                SetHoveredNote(null);
                return;
            }
            var viewModel = ((PianoRollViewModel?)DataContext)?.NotesViewModel;
            if (viewModel == null) {
                SetHoveredNote(null);
                return;
            }
            SetHoveredNote(viewModel.SelectableNoteId);
        }

        void SetHoveredNote(Guid? noteId) {
            if (!Preferences.Default.NoteHoverGlow) {
                noteId = null;
            }
            if (noteId == hoverNoteId) {
                return;
            }
            if (hoverNoteId.HasValue && hoverGlow > 0.001f) {
                fadingHoverNoteId = hoverNoteId;
                hoverFadeGlow = hoverGlow;
            } else if (hoverNoteId.HasValue) {
                fadingHoverNoteId = null;
                hoverFadeGlow = 0;
            }
            hoverNoteId = noteId;
            hoverGlow = 0;
            hoverLastFrame = DateTime.UtcNow;
            hoverTimer.Start();
        }

        void UpdateHoverGlow() {
            var now = DateTime.UtcNow;
            float dt = (float)Math.Clamp((now - hoverLastFrame).TotalSeconds, 0, 0.1);
            hoverLastFrame = now;
            float step = dt / (float)HoverGlowDuration;
            bool changed = false;
            float newActive = MoveTowards(hoverGlow, !hoverNoteId.HasValue ? 0f : 1f, step);
            if (newActive != hoverGlow) {
                hoverGlow = newActive;
                changed = true;
            }
            float newFade = MoveTowards(hoverFadeGlow, 0f, step);
            if (newFade != hoverFadeGlow) {
                hoverFadeGlow = newFade;
                changed = true;
            }
            if (hoverFadeGlow <= 0.001f) {
                fadingHoverNoteId = null;
                hoverFadeGlow = 0;
            }
            bool settled = (!hoverNoteId.HasValue ? hoverGlow == 0f : hoverGlow == 1f) && !fadingHoverNoteId.HasValue;
            if (!changed && settled) {
                hoverTimer.Stop();
                return;
            }
            InvalidateVisual();
        }

        float GetHoverGlow(Guid noteId) {
            if (hoverNoteId.HasValue && noteId == hoverNoteId.Value) {
                return hoverGlow;
            }
            if (fadingHoverNoteId.HasValue && noteId == fadingHoverNoteId.Value) {
                return hoverFadeGlow;
            }
            return 0f;
        }

        Pen GetGlowPen(Color color, byte alpha, int thickness) {
            var key = (color, alpha, thickness);
            if (!glowPens.TryGetValue(key, out var pen)) {
                pen = new Pen(new ImmutableSolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)), thickness) {
                    LineJoin = PenLineJoin.Round,
                };
                glowPens[key] = pen;
            }
            return pen;
        }

        void DrawHoverGlow(DrawingContext context, Point leftTop, Size size, double radius, IBrush brush, float glow) {
            if (glow <= 0.01f || !(brush is ISolidColorBrush solid)) {
                return;
            }
            byte alpha = (byte)Math.Clamp((int)Math.Round(glow * 100), 0, 255);
            context.DrawRectangle(null, GetGlowPen(solid.Color, alpha, 2),
                Inflate(leftTop, size, 1), radius + 1, radius + 1);
            context.DrawRectangle(null, GetGlowPen(solid.Color, (byte)(alpha * 2 / 5), 3),
                Inflate(leftTop, size, 2.5), radius + 2.5, radius + 2.5);
        }

        static Rect Inflate(Point leftTop, Size size, double d) =>
            new Rect(leftTop.X - d, leftTop.Y - d, size.Width + d * 2, size.Height + d * 2);

        public override void Render(DrawingContext context) {
            base.Render(context);
            if (!PartId.HasValue) {
                return;
            }
            var viewModel = ((PianoRollViewModel?)DataContext)?.NotesViewModel;
            if (viewModel == null) {
                return;
            }
            var session = Core.Execution.AppSession.Current;
            var doc = session.DocStore.Doc;
            if (!doc.TryGetPart(PartId.Value, out var pd) || pd is not VoicePartDoc partDoc) {
                return;
            }
            renderPassActive = true;
            try {
                DrawBackgroundForHitTest(context);
                double leftTick = TickOffset - 480;
                double rightTick = TickOffset + Bounds.Width / TickWidth + 480;
                bool seek = playbackSeekPending;
                playbackSeekPending = false;
                UpdatePlaybackHighlight(seek);

                if (showGhostNotes) {
                    foreach (var otherPart in doc.Parts) {
                        if (otherPart is VoicePartDoc otherVoicePart && otherVoicePart.TrackNo != partDoc.TrackNo) {
                            var xOffset = otherVoicePart.Position - partDoc.Position;
                            // Skip whole parts out of view rather than each of their notes.
                            if (xOffset + otherVoicePart.Duration <= leftTick || rightTick <= xOffset) {
                                continue;
                            }
                            var brush = ThemeManager.NeutralAccentBrushSemi;
                            var track = doc.GetTrackByNo(otherVoicePart.TrackNo);
                            if (track != null) {
                                brush = ThemeManager.GetTrackColor(track.TrackColor).AccentColorLightSemi;
                            }

                            foreach (var note in otherVoicePart.Notes) {
                                if (note.Position + xOffset >= rightTick || note.End + xOffset <= leftTick) {
                                    continue;
                                }
                                RenderGhostNote(note, viewModel, context, xOffset, brush);
                            }
                        }
                    }
                }

                RenderOutsideOpenPart(partDoc, viewModel, context);
                RenderOtherPartsOnTrack(doc, partDoc, viewModel, context, leftTick, rightTick);
                var notes = partDoc.Notes;
                for (int i = 0; i < notes.Length; i++) {
                    var note = notes[i];
                    if (NoteLeftBound(note) >= rightTick || NoteRightBound(note) <= leftTick) {
                        continue;
                    }
                    RenderNoteBody(note, viewModel, context);
                }
            } finally {
                renderPassActive = false;
            }
        }

        private static int NoteLeftBound(NoteDoc note) {
            return note.Position;
        }

        private static int NoteRightBound(NoteDoc note) {
            return note.End;
        }

        private void DrawBackgroundForHitTest(DrawingContext context) {
            context.DrawRectangle(Brushes.Transparent, null, Bounds.WithX(0).WithY(0));
        }

        private void UpdatePlaybackHighlight(bool seek) {
            var now = DateTime.UtcNow;
            float dt = (float)Math.Clamp((now - highlightLastFrame).TotalSeconds, 0, 0.1);
            highlightLastFrame = now;
            bool changed = false;
            bool playing = PlaybackManager.Inst.PlayingMaster;
            bool anyEnabled = (ShowPlaybackNoteHighlight || ShowPlaybackNoteBounce) && playing;
            var targetIds = anyEnabled ? FindPlaybackNoteIds() : Array.Empty<Guid>();

            if (activePlaybackNoteIds.Count > 0) {
                var stale = new List<Guid>();
                foreach (var id in activePlaybackNoteIds) {
                    if (Array.IndexOf(targetIds, id) < 0) {
                        stale.Add(id);
                    }
                }
                foreach (var id in stale) {
                    activePlaybackNoteIds.Remove(id);
                    playbackBounceElapsed.Remove(id);
                    if (playbackHighlights.TryGetValue(id, out var amount) && amount <= 0.001f) {
                        playbackHighlights.Remove(id);
                    }
                    changed = true;
                }
            }

            foreach (var id in targetIds) {
                if (activePlaybackNoteIds.Add(id)) {
                    if (!playbackHighlights.ContainsKey(id)) {
                        playbackHighlights[id] = 0f;
                    }
                    playbackBounceElapsed[id] = 0;
                    changed = true;
                }
            }

            if (playbackHighlights.Count > 0) {
                var ids = new List<Guid>(playbackHighlights.Keys);
                foreach (var id in ids) {
                    float current = playbackHighlights[id];
                    bool active = activePlaybackNoteIds.Contains(id);
                    float target = active && ShowPlaybackNoteHighlight ? 1f : 0f;
                    float rate = target > current
                        ? PlaybackHighlightFadeInPerSecond
                        : PlaybackHighlightFadeOutPerSecond;
                    float next = MoveTowards(current, target, rate * dt);
                    if (next != current) {
                        playbackHighlights[id] = next;
                        changed = true;
                    }
                    if (next <= 0.001f && !active) {
                        playbackHighlights.Remove(id);
                        changed = true;
                    }
                }
            }

            if (ShowPlaybackNoteBounce && playing) {
                foreach (var id in activePlaybackNoteIds) {
                    if (!playbackBounceElapsed.TryGetValue(id, out var elapsed)) {
                        elapsed = 0;
                    }
                    if (elapsed < PlaybackNoteBounceDuration) {
                        playbackBounceElapsed[id] = elapsed + dt;
                        changed = true;
                    }
                }
            }

            bool needed = false;
            foreach (var amount in playbackHighlights.Values) {
                if (amount > 0.001f) {
                    needed = true;
                    break;
                }
            }
            if (!needed && ShowPlaybackNoteBounce && playing) {
                foreach (var id in activePlaybackNoteIds) {
                    if (playbackBounceElapsed.TryGetValue(id, out var elapsed) &&
                        elapsed < PlaybackNoteBounceDuration) {
                        needed = true;
                        break;
                    }
                }
            }
            if (needed) {
                if (!highlightTimer.IsEnabled) {
                    highlightTimer.Start();
                }
            } else if (highlightTimer.IsEnabled) {
                highlightTimer.Stop();
            }
            if (changed) {
                if (renderPassActive) {
                    if (!invalidatePending) {
                        invalidatePending = true;
                        Dispatcher.UIThread.Post(() => {
                            invalidatePending = false;
                            InvalidateVisual();
                        }, DispatcherPriority.Background);
                    }
                } else {
                    InvalidateVisual();
                }
            }
        }

        private Guid[] FindPlaybackNoteIds() {
            var viewModel = ((PianoRollViewModel?)DataContext)?.NotesViewModel;
            return viewModel?.FindVoiceNoteIdsAtTick(PlayPosTick) ?? Array.Empty<Guid>();
        }

        private Vector GetPlaybackBounceOffset(Guid noteId) {
            if (!ShowPlaybackNoteBounce ||
                !activePlaybackNoteIds.Contains(noteId) ||
                !PlaybackManager.Inst.PlayingMaster ||
                !playbackBounceElapsed.TryGetValue(noteId, out var elapsed)) {
                return default;
            }
            double progress = Math.Clamp(elapsed / PlaybackNoteBounceDuration, 0, 1);
            double height = Math.Min(PlaybackNoteBounceHeight, TrackHeight * 0.4);
            return new Vector(0, -Math.Sin(progress * Math.PI) * height);
        }

        private float GetPlaybackHighlight(Guid noteId) {
            if (!ShowPlaybackNoteHighlight) {
                return 0f;
            }
            return playbackHighlights.TryGetValue(noteId, out var amount) ? amount : 0f;
        }

        private IBrush BlendBrush(IBrush from, IBrush to, float amount) {
            if (amount <= 0.001f || from is not ISolidColorBrush fromSolid || to is not ISolidColorBrush toSolid) return from;
            byte quantizedAmount = (byte)Math.Clamp((int)Math.Round(amount * 255), 0, 255);
            var key = (fromSolid.Color, toSolid.Color, quantizedAmount);
            if (!highlightBrushes.TryGetValue(key, out var brush)) {
                float t = quantizedAmount / 255f;
                var a = fromSolid.Color;
                var b = toSolid.Color;
                brush = new SolidColorBrush(Color.FromArgb(
                    (byte)(a.A + (b.A - a.A) * t),
                    (byte)(a.R + (b.R - a.R) * t),
                    (byte)(a.G + (b.G - a.G) * t),
                    (byte)(a.B + (b.B - a.B) * t)));
                highlightBrushes[key] = brush;
            }
            return brush;
        }

        private static float MoveTowards(float value, float target, float delta) =>
            Math.Abs(target - value) <= delta ? target : value + Math.Sign(target - value) * delta;

        // Shades where the open part isn't, darker on a dark theme to show as much.
        static readonly IBrush OutsideOpenPartLight = new SolidColorBrush(Avalonia.Media.Colors.Black, 0.12);
        static readonly IBrush OutsideOpenPartDark = new SolidColorBrush(Avalonia.Media.Colors.Black, 0.35);
        // How solid the notes of the other parts on the track are.
        public const double OtherPartOpacity = 0.6;

        /// <summary>Shades the piano roll before and after the open part, where its notes can't go.</summary>
        private void RenderOutsideOpenPart(VoicePartDoc partDoc, NotesViewModel viewModel, DrawingContext context) {
            double start = viewModel.TickToneToPoint(0, 0).X;
            double end = viewModel.TickToneToPoint(partDoc.Duration, 0).X;
            var brush = ThemeManager.IsDarkMode ? OutsideOpenPartDark : OutsideOpenPartLight;
            if (start > 0) {
                context.FillRectangle(brush, new Rect(0, 0, start, Bounds.Height));
            }
            if (end < Bounds.Width) {
                context.FillRectangle(brush, new Rect(end, 0, Bounds.Width - end, Bounds.Height));
            }
        }

        /// <summary>
        /// Draws the notes of the other voice parts on the open part's track, as notes of the open part
        /// look but see-through, under the open part's notes.
        /// </summary>
        private void RenderOtherPartsOnTrack(ProjectDoc doc, VoicePartDoc partDoc, NotesViewModel viewModel, DrawingContext context, double leftTick, double rightTick) {
            using var opacity = context.PushOpacity(OtherPartOpacity);
            for (int p = 0; p < doc.Parts.Length; p++) {
                if (doc.Parts[p] is not VoicePartDoc other || other.Id == partDoc.Id || other.TrackNo != partDoc.TrackNo) {
                    continue;
                }
                // Ticks of the other part, relative to the open part as the view's ticks are.
                int offset = other.Position - partDoc.Position;
                if (other.Position + other.Duration <= partDoc.Position + leftTick || partDoc.Position + rightTick <= other.Position) {
                    continue;
                }
                using var moved = context.PushTransform(Matrix.CreateTranslation(offset * TickWidth, 0));
                var otherNotes = other.Notes;
                for (int i = 0; i < otherNotes.Length; i++) {
                    var note = otherNotes[i];
                    if (NoteLeftBound(note) + offset >= rightTick || NoteRightBound(note) + offset <= leftTick) {
                        continue;
                    }
                    RenderNoteBody(note, viewModel, context);
                }
            }
        }

        private void RenderNoteBody(
                NoteDoc note,
                NotesViewModel viewModel,
                DrawingContext context) {
            Point leftTop = viewModel.TickToneToPoint(note.Position, note.AdjustedTone);
            leftTop = leftTop.WithX(leftTop.X + 1).WithY(Math.Round(leftTop.Y + 1));
            Size size = viewModel.TickToneToSize(note.Duration, 1);
            size = size.WithWidth(size.Width - 1).WithHeight(Math.Floor(size.Height - 2));
            leftTop += GetPlaybackBounceOffset(note.Id);
            Point rightBottom = new Point(leftTop.X + size.Width, leftTop.Y + size.Height);
            var brush = selectedNoteIds.Contains(note.Id)
                ? ThemeManager.AccentBrush2
                : ThemeManager.AccentBrush1;
            if (!selectedNoteIds.Contains(note.Id)) {
                float highlight = GetPlaybackHighlight(note.Id);
                if (highlight > 0.001f) {
                    brush = BlendBrush(brush, ThemeManager.AccentBrush2, highlight);
                }
            }
            context.DrawRectangle(brush, null, new Rect(leftTop, rightBottom), 2, 2);
            if (Preferences.Default.NoteHoverGlow) {
                DrawHoverGlow(context, leftTop, size, 2, brush, GetHoverGlow(note.Id));
            }
            if (TrackHeight < 10) {
                return;
            }
            string displayNoteName = MusicMath.GetToneName(note.Tone);
            int txtsize = 12;
            var textLayout = TextLayoutCache.Get(displayNoteName, Brushes.White, txtsize,
                useUiFont: Preferences.Default.UseUiFontForNotes);
            if (txtsize > size.Height) {
                return;
            }
            if (textLayout.Height + 5 < size.Height) {
                txtsize = (int)(12 * (size.Height / textLayout.Height));
                textLayout = TextLayoutCache.Get(displayNoteName, Brushes.White, txtsize,
                    useUiFont: Preferences.Default.UseUiFontForNotes);
            }
            if (textLayout.Width + 5 > size.Width) {
                displayNoteName = displayNoteName.Length > 0 ? displayNoteName[0] + ".." : string.Empty;
            }
            using (var state = context.PushTransform(Matrix.CreateTranslation(leftTop.X + 2, leftTop.Y + (size.Height - textLayout.Height) / 2))) {
                textLayout.Draw(context, new Point());
            }
        }

        private void RenderGhostNote(Core.Doc.NoteDoc note, NotesViewModel viewModel, DrawingContext context, int partOffset, IBrush brush) {
            // REVIEW should ghost note be smaller?
            double relativeSize = 0.5d;
            double height = TrackHeight * relativeSize;
            double yOffset = Math.Floor(height * 0.5f);
            Point leftTop = viewModel.TickToneToPoint(partOffset + note.Position, note.AdjustedTone);
            leftTop = leftTop.WithX(leftTop.X + 1).WithY(Math.Round(leftTop.Y + 1 + yOffset));

            Size size = viewModel.TickToneToSize(note.Duration, relativeSize);
            size = size.WithWidth(size.Width - 1).WithHeight(Math.Floor(size.Height - 2));

            Point rightBottom = new Point(leftTop.X + size.Width, leftTop.Y + size.Height);

            float highlight = GetPlaybackHighlight(note.Id);
            if (highlight > 0.001f) {
                brush = BlendBrush(brush, ThemeManager.AccentBrush2, highlight);
            }
            context.DrawRectangle(brush, null, new Rect(leftTop, rightBottom), 2, 2);
        }

    }
}
