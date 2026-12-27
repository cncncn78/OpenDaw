using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DynamicData;
using DynamicData.Binding;
using OpenUtau.App.Views;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Execution;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;
using Serilog;
using static ReactiveUI.Primitives.SubscribeExtensions;

namespace OpenUtau.App.ViewModels {
    public class NotesRefreshEvent { }
    public class NotesSelectionEvent {
        public readonly HashSet<Guid> selectedNoteIds;
        public readonly HashSet<Guid> tempSelectedNoteIds;
        public NotesSelectionEvent(NoteSelectionViewModel selection) {
            selectedNoteIds = new HashSet<Guid>(selection.SelectedIds);
            tempSelectedNoteIds = new HashSet<Guid>(selection.TempSelectedIds);
        }
    }

    public partial class NotesViewModel : ViewModelBase, ICmdSubscriber {
        [Reactive] public partial Rect Bounds { get; set; }
        public VoicePartDoc? CurrentPartDoc =>
            PartId is Guid id && DocManager.Inst.ProjectDoc.TryGetVoicePart(id, out var vp) ? vp : null;

        /// <summary>
        /// The ticks the piano roll can scroll over: the whole track of the open part, from the project
        /// start to the end of its last voice part. Ticks in the piano roll stay relative to the open part.
        /// </summary>
        public int TickCount => CurrentPartDoc == null ? 480 * 4 : TrackEnd;
        int TrackEnd {
            get {
                var open = CurrentPartDoc;
                if (open == null) {
                    return 480 * 4;
                }
                int maxEnd = open.End;
                foreach (var other in OtherPartsOnTrack) {
                    if (other.End > maxEnd) {
                        maxEnd = other.End;
                    }
                }
                return maxEnd;
            }
        }
        /// <summary>The voice parts on the open part's track other than the open part.</summary>
        public IEnumerable<VoicePartDoc> OtherPartsOnTrack {
            get {
                var open = CurrentPartDoc;
                if (open == null) {
                    yield break;
                }
                var parts = DocManager.Inst.ProjectDoc.Parts;
                for (int i = 0; i < parts.Length; i++) {
                    if (parts[i] is VoicePartDoc vp && vp.Id != open.Id && vp.TrackNo == open.TrackNo) {
                        yield return vp;
                    }
                }
            }
        }
        public int TrackCount => ViewConstants.MaxTone;
        [Reactive] public partial double TickWidth { get; set; }
        public double TrackHeightMin => ViewConstants.NoteHeightMin;
        public double TrackHeightMax => ViewConstants.NoteHeightMax;
        [Reactive] public partial double TrackHeight { get; set; }
        [Reactive] public partial int TickOrigin { get; set; }
        [Reactive] public partial double TickOffset { get; set; }
        [Reactive] public partial double TrackOffset { get; set; }
        [Reactive] public partial int SnapDiv { get; set; }
        [Reactive] public partial int Key { get; set; }
        public ObservableCollectionExtended<int> SnapTicks { get; } = new ObservableCollectionExtended<int>();
        [Reactive] public partial double PlayPosX { get; set; }
        [Reactive] public partial double PlayPosHighlightX { get; set; }
        [Reactive] public partial double PlayPosHighlightWidth { get; set; }
        [Reactive] public partial bool PlayPosWaitingRendering { get; set; }
        [Reactive] public partial int PlayPosTick { get; set; }
        [Reactive] public partial bool ShowPlaybackNoteHighlight { get; set; }
        [Reactive] public partial bool ShowPlaybackNoteBounce { get; set; }
        [Reactive] public partial bool ShowTips { get; set; }
        [Reactive] public partial bool PlayTone { get; set; }
        [Reactive] public partial bool ShowNoteParams { get; set; }
        [Reactive] public partial bool IsSnapOn { get; set; }
        [Reactive] public partial string SnapDivText { get; set; }
        [Reactive] public partial string KeyText { get; set; }
        [Reactive] public partial Guid? PartId { get; set; }
        [Reactive] public partial string WindowTitle { get; set; } = "Piano Roll";
        [Reactive] public partial SolidColorBrush TrackAccentColor { get; set; } = ThemeManager.GetTrackColor("Blue").AccentColor;
        public double ViewportTicks => viewportTicks.Value;
        public double ViewportTracks => viewportTracks.Value;
        public double SmallChangeX => smallChangeX.Value;
        public double SmallChangeY => smallChangeY.Value;
        /// <summary>The project start, relative to the open part.</summary>
        public double HScrollBarMin => -(CurrentPartDoc?.Position ?? 0);
        public double HScrollBarMax => Math.Max(HScrollBarMin, TickCount - (CurrentPartDoc?.Position ?? 0) - ViewportTicks);
        /// <summary>Limits a tick offset to where the piano roll can scroll.</summary>
        public double ClampTickOffset(double tickOffset) => Math.Clamp(tickOffset, HScrollBarMin, HScrollBarMax);
        public double VScrollBarMax => Math.Max(0, TrackCount - ViewportTracks);
        [Reactive] public partial List<MenuItemViewModel> SnapDivs { get; set; }
        [Reactive] public partial List<MenuItemViewModel> Keys { get; set; }

        public ReactiveCommand<int, RxVoid> SetSnapUnitCommand { get; set; }
        public ReactiveCommand<int, RxVoid> SetKeyCommand { get; set; }

        // See the comments on TracksViewModel.playPosXToTickOffset
        private double playPosXToTickOffset => Bounds.Width != 0 ? ViewportTicks / Bounds.Width : 0;

        private readonly ObservableAsPropertyHelper<double> viewportTicks;
        private readonly ObservableAsPropertyHelper<double> viewportTracks;
        private readonly ObservableAsPropertyHelper<double> smallChangeX;
        private readonly ObservableAsPropertyHelper<double> smallChangeY;

        public readonly NoteSelectionViewModel Selection;
        public Guid? SelectableNoteId;

        internal NotesViewModelHitTest HitTest;
        private int _lastNoteLength = 480;
        private int playPosTick;
        private PlaybackNote[] playbackNotes = Array.Empty<PlaybackNote>();
        private int[] playbackPrefixMaxRight = Array.Empty<int>();
        private int userSnapDiv = -2;
        private int userKey => DocManager.Inst.ProjectDoc.Key;

        public NotesViewModel() {
            Selection = new NoteSelectionViewModel(() => PartId);
            Selection.Changed += () => MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
            SnapDivs = new List<MenuItemViewModel>();
            SetSnapUnitCommand = ReactiveCommand.Create<int>(div => {
                userSnapDiv = div;
                UpdateSnapDiv();
            });

            Keys = new List<MenuItemViewModel>();
            SetKeyCommand = ReactiveCommand.Create<int>(key => {
                DocManager.Inst.ExecuteDocEdit(
                    doc => Core.Doc.ProjectDocReducers.SetKey(doc, key),
                    nameKey: "command.project.key");
                UpdateKey();
            });

            viewportTicks = this.WhenAnyValue(x => x.Bounds, x => x.TickWidth)
                .Select(v => v.Item1.Width / Math.Max(v.Item2, ViewConstants.TickWidthMin))
                .ToProperty(this, x => x.ViewportTicks);
            viewportTracks = this.WhenAnyValue(x => x.Bounds, x => x.TrackHeight)
                .Select(v => v.Item1.Height / v.Item2)
                .ToProperty(this, x => x.ViewportTracks);
            smallChangeX = this.WhenAnyValue(x => x.ViewportTicks)
                .Select(w => w / 8)
                .ToProperty(this, x => x.SmallChangeX);
            smallChangeY = this.WhenAnyValue(x => x.ViewportTracks)
                .Select(h => h / 8)
                .ToProperty(this, x => x.SmallChangeY);
            this.WhenAnyValue(x => x.Bounds)
                .Subscribe(_ => {
                    OnXZoomed(new Point(), 0);
                    OnYZoomed(new Point(), 0);
                });

            this.WhenAnyValue(x => x.TickWidth)
                .Subscribe(tickWidth => {
                    UpdateSnapDiv();
                    SetPlayPos(DocManager.Inst.playPosTick, false);
                });
            this.WhenAnyValue(x => x.TickOffset)
                .Subscribe(tickOffset => {
                    SetPlayPos(DocManager.Inst.playPosTick, false);
                });
            SnapDivs.Clear();
            SnapDivs.Add(new MenuItemViewModel {
                Header = ThemeManager.GetString("pianoroll.toggle.snap.auto"),
                Command = SetSnapUnitCommand,
                CommandParameter = -2,
            });
            SnapDivs.Add(new MenuItemViewModel {
                Header = ThemeManager.GetString("pianoroll.toggle.snap.autotriplet"),
                Command = SetSnapUnitCommand,
                CommandParameter = -3,
            });
            SnapDivs.AddRange(MusicMath.GetSnapDivs(DocManager.Inst.ProjectDoc.Resolution)
                .Select(div => new MenuItemViewModel {
                    Header = $"1/{div}",
                    Command = SetSnapUnitCommand,
                    CommandParameter = div,
                }));
            Keys.Clear();
            Keys.AddRange(MusicMath.KeysInOctave
                .Select((key, index) => new MenuItemViewModel {
                    Header = $"1={key.Item1}",
                    Command = SetKeyCommand,
                    CommandParameter = index,
                }));

            ShowTips = Preferences.Default.ShowTips;
            IsSnapOn = true;
            SnapDivText = string.Empty;
            KeyText = string.Empty;

            PlayTone = Preferences.Default.PlayTone;
            this.WhenAnyValue(x => x.PlayTone)
             .Subscribe(playTone => {
                 Preferences.Default.PlayTone = playTone;
                 Preferences.Save();
             });
            ShowNoteParams = Preferences.Default.ShowNoteParams;
            this.WhenAnyValue(x => x.ShowNoteParams)
            .Subscribe(showNoteParams => {
                Preferences.Default.ShowNoteParams = showNoteParams;
                Preferences.Save();
            });
            ShowPlaybackNoteHighlight = Preferences.Default.ShowPlaybackNoteHighlight;
            ShowPlaybackNoteBounce = Preferences.Default.ShowPlaybackNoteBounce;

            TickWidth = ViewConstants.PianoRollTickWidthDefault;
            TrackHeight = ViewConstants.NoteHeightDefault;
            TrackOffset = 4 * 12 + 6;
            if (Preferences.Default.ShowTips) {
                Preferences.Default.ShowTips = false;
                Preferences.Save();
            }

            HitTest = new NotesViewModelHitTest(this);
            DocManager.Inst.AddSubscriber(this);

            this.WhenAnyValue(x => x.TickOffset, x => x.ViewportTicks, x => x.Bounds)
                .Subscribe(_ => PublishPianoRollViewport());

            MessageBus.Current.Listen<PianorollRefreshEvent>()
                .Subscribe(e => {
                    switch (e.refreshItem) {
                        case "Part":
                            if (PartId is not Guid pid) {
                                UnloadPart();
                            } else {
                                LoadPart(pid);
                            }
                            break;
                        case "TrackColor":
                            LoadTrackColor(PartId);
                            break;
                        case "PlaybackNoteHighlight":
                            ShowPlaybackNoteHighlight = Preferences.Default.ShowPlaybackNoteHighlight;
                            break;
                        case "PlaybackNoteBounce":
                            ShowPlaybackNoteBounce = Preferences.Default.ShowPlaybackNoteBounce;
                            break;
                    }
                });
        }

        private void UpdateSnapDiv() {
            if (userSnapDiv > 0) {
                SnapDiv = userSnapDiv;
                SnapDivText = $"1/{userSnapDiv}";
                return;
            }
            MusicMath.GetSnapUnit(
                DocManager.Inst.ProjectDoc.Resolution,
                ViewConstants.PianoRollMinTicklineWidth / TickWidth,
                userSnapDiv % 3 == 0,
                out int ticks,
                out int div);
            SnapDiv = div;
            SnapDivText = $"(1/{div})";
        }

        private void UpdateKey() {
            Key = userKey;
            KeyText = "1=" + MusicMath.KeysInOctave[userKey].Item1;
        }

        public void OnXZoomed(Point position, double delta) {
            bool recenter = true;
            if (TickOffset == HScrollBarMin && position.X < 0.1) {
                recenter = false;
            }
            double center = TickOffset + position.X * ViewportTicks;
            double tickWidth = TickWidth * (1.0 + delta * 2);
            tickWidth = Math.Clamp(tickWidth, ViewConstants.PianoRollTickWidthMin, ViewConstants.PianoRollTickWidthMax);
            tickWidth = Math.Max(tickWidth, Bounds.Width / TickCount);
            TickWidth = tickWidth;
            double tickOffset = recenter
                    ? center - position.X * ViewportTicks
                    : TickOffset;
            TickOffset = ClampTickOffset(tickOffset);
            Notify();
        }

        public void OnYZoomed(Point position, double delta) {
            double center = TrackOffset + position.Y * ViewportTracks;
            double trackHeight = TrackHeight * (1.0 + delta * 2);
            trackHeight = Math.Clamp(trackHeight, ViewConstants.NoteHeightMin, ViewConstants.NoteHeightMax);
            trackHeight = Math.Max(trackHeight, Bounds.Height / TrackCount);
            TrackHeight = trackHeight;
            double trackOffset = center - position.Y * ViewportTracks;
            TrackOffset = Math.Clamp(trackOffset, 0, VScrollBarMax);
            Notify();
        }

        private void Notify() {
            this.RaisePropertyChanged(nameof(TickCount));
            this.RaisePropertyChanged(nameof(HScrollBarMin));
            this.RaisePropertyChanged(nameof(HScrollBarMax));
            this.RaisePropertyChanged(nameof(ViewportTicks));
            this.RaisePropertyChanged(nameof(TrackCount));
            this.RaisePropertyChanged(nameof(VScrollBarMax));
            this.RaisePropertyChanged(nameof(ViewportTracks));
            PublishPianoRollViewport();
        }

        void PublishPianoRollViewport() {
            if (PartId == null || ViewportTicks <= 0) {
                MessageBus.Current.SendMessage(new PianoRollViewportChangedEvent(0, 0));
                return;
            }
            MessageBus.Current.SendMessage(new PianoRollViewportChangedEvent(TickOffset, ViewportTicks));
        }

        /// <summary>
        /// Convert mouse position in piano roll window to tick in part
        /// </summary>
        /// <param name="point">Mouse position</param>
        /// <returns>Tick position related to the beginning of the part</returns>
        public int PointToTick(Point point) {
            return (int)(point.X / TickWidth + TickOffset);
        }

        public void TickToLineTick(int tick, out int left, out int right) {
            if (SnapTicks.Count == 0) {
                left = 0;
                right = DocManager.Inst.ProjectDoc.Resolution;
                return;
            }
            int index = SnapTicks.BinarySearch(tick + TickOrigin);
            if (index < 0) {
                index = ~index - 1;
            }
            if (0 >= SnapTicks.Count - 2) {
                left = right = tick;
                return;
            }
            index = Math.Clamp(index, 0, SnapTicks.Count - 2);
            left = SnapTicks[index] - TickOrigin;
            right = SnapTicks[index + 1] - TickOrigin;
        }

        public void PointToLineTick(Point point, out int left, out int right) {
            int tick = PointToTick(point);
            TickToLineTick(tick, out left, out right);
        }

        public int PointToTone(Point point) {
            return ViewConstants.MaxTone - 1 - (int)(point.Y / TrackHeight + TrackOffset);
        }
        public double PointToToneDouble(Point point) {
            return ViewConstants.MaxTone - 1 - (point.Y / TrackHeight + TrackOffset) + 0.5;
        }
        public Point TickToneToPoint(double tick, double tone) {
            return new Point(
                (tick - TickOffset) * TickWidth,
                (ViewConstants.MaxTone - 1 - tone - TrackOffset) * TrackHeight);
        }
        public Point TickToneToPoint(Vector2 tickTone) {
            return TickToneToPoint(tickTone.X, tickTone.Y);
        }
        public Size TickToneToSize(double ticks, double tone) {
            return new Size(ticks * TickWidth, tone * TrackHeight);
        }

        public Core.Doc.NoteDoc? MaybeAddNote(Point point, bool useLastLength) {
            if (PartId is not Guid partId) {
                return null;
            }
            int tone = PointToTone(point);
            if (tone >= ViewConstants.MaxTone || tone < 0) {
                return null;
            }
            int snapUnit = DocManager.Inst.ProjectDoc.Resolution * 4 / SnapDiv;
            int tick = PointToTick(point);
            // The piano roll also shows the track before the open part, where its notes can't go.
            if (tick < 0) {
                return null;
            }
            int snappedTick = (int)Math.Floor((double)tick / snapUnit) * snapUnit;
            var note = Core.Doc.NoteDoc.CreateDefault(tone, snappedTick,
                useLastLength ? _lastNoteLength : IsSnapOn ? snapUnit : 15);
            DocManager.Inst.ExecuteCmd(new AddNoteCommand(partId, note));
            return note;
        }

        private void LoadPart(Guid partId) {
            var doc = DocManager.Inst.ProjectDoc;
            if (!doc.TryGetVoicePart(partId, out var vp)) {
                return;
            }
            UnloadPart();
            PartId = vp.Id;
            MessageBus.Current.SendMessage(new PianoRollOpenPartChangedEvent(vp.Id));
            PublishPianoRollViewport();
            OnPartModified();
            LoadWindowTitle(partId);
            LoadTrackColor(partId);
            UpdateKey();
        }

        private void LoadWindowTitle(Guid? partId) {
            var doc = DocManager.Inst.ProjectDoc;
            if (partId is not Guid id || !doc.TryGetVoicePart(id, out var partDoc) ||
                doc.GetTrackByNo(partDoc.TrackNo) is not { } trackDoc) {
                WindowTitle = "Piano Roll";
                return;
            }
            WindowTitle = trackDoc.TrackName + " - " + partDoc.Name;
        }

        private void LoadTrackColor(Guid? partId) {
            var doc = DocManager.Inst.ProjectDoc;
            if (partId is not Guid id || !doc.TryGetVoicePart(id, out var partDoc) ||
                doc.GetTrackByNo(partDoc.TrackNo) is not { } trackDoc) {
                TrackAccentColor = ThemeManager.GetTrackColor("Blue").AccentColor;
                ThemeManager.ChangePianorollColor("Blue");
                return;
            }
            TrackAccentColor = ThemeManager.GetTrackColor(trackDoc.TrackColor).AccentColor;
            string name = Preferences.Default.UseTrackColor
                ? trackDoc.TrackColor
                : "Blue";
            ThemeManager.ChangePianorollColor(name);
        }

        private void UnloadPart() {
            DeselectNotes();
            PartId = null;
            playbackNotes = Array.Empty<PlaybackNote>();
            LoadWindowTitle(null);
        }

        private void OnPartModified() {
            var partDoc = CurrentPartDoc;
            if (partDoc == null) {
                return;
            }
            TickOrigin = partDoc.Position;
            Notify();
            // The other parts' notes are indexed relative to the open part.
            RebuildPlaybackNoteIndex();
        }

        public void DeselectNotes() {
            Selection.SelectNone();
            MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
        }

        public void ToggleSelectNote(Guid noteId) {
            /// <summary>
            /// Change the selection state of a note without affecting the selection state of the other notes.
            /// Add it to selection if it isn't selected, or deselect it if it is already selected.
            /// </summary>
            if (PartId == null) {
                return;
            }
            if (Selection.Contains(noteId)) {
                if (Selection.Remove(noteId)) {
                    MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
                }
            } else {
                SelectNote(noteId, false);
            }
        }

        public void SelectNote(Guid noteId, bool deselectExisting = true) {
            if (PartId == null) {
                return;
            }
            if (deselectExisting ? Selection.Select(noteId) : Selection.Add(noteId)) {
                MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
            }
        }
        public void MoveSelection(int delta) {
            if (Selection.Move(delta)) {
                MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
                if (Selection.HeadDoc is { } head) {
                    ScrollIntoView(head);
                }
            }
        }
        public void ExtendSelection(int delta) {
            if (Selection.Resize(delta)) {
                MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
                if (Selection.HeadDoc is { } head) {
                    ScrollIntoView(head);
                }
            }
        }
        public void ExtendSelection(Guid noteId) {
            if (Selection.SelectTo(noteId)) {
                MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
            }
        }

        public void MoveCursor(int delta) {
            if (!Selection.IsEmpty) {
                MoveSelection(delta);
                return;
            }
            var partDoc = CurrentPartDoc;
            if (partDoc == null || partDoc.Notes.Length == 0) {
                return;
            }
            var centerTick = TickOffset + ViewportTicks * 0.5;
            // get closest note to center, without going over
            int idx = 0;
            while (idx + 1 < partDoc.Notes.Length &&
                (partDoc.Notes[idx].Position < TickOffset || partDoc.Notes[idx + 1].Position < centerTick)) {
                idx++;
            }
            var target = partDoc.Notes[idx];
            SelectNote(target.Id);
            ScrollIntoView(target);
        }

        public void SelectAllNotes() {
            if (PartId == null) {
                return;
            }
            Selection.SelectAll();
            MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
        }

        public void SelectNotesUntil(Guid noteId) {
            var partDoc = CurrentPartDoc;
            if (partDoc == null) {
                return;
            }
            if (Selection.IsEmpty) {
                SelectNote(noteId);
                return;
            }
            int thisIndex = -1;
            int rangeStart = -1;
            int rangeEndInclusive = -1;
            for (int i = 0; i < partDoc.Notes.Length; i++) {
                var id = partDoc.Notes[i].Id;
                if (id == noteId) {
                    thisIndex = i;
                }
                if (Selection.Contains(id)) {
                    if (rangeStart < 0) {
                        rangeStart = i;
                    }
                    rangeEndInclusive = i;
                }
            }
            if (thisIndex < 0 || rangeStart < 0) {
                return;
            }
            int rangeToAddStart = Math.Min(thisIndex, rangeStart);
            int rangeToAddEndInclusive = Math.Max(thisIndex, rangeEndInclusive);
            var idsToAdd = new List<Guid>(rangeToAddEndInclusive - rangeToAddStart + 1);
            for (int i = rangeToAddStart; i <= rangeToAddEndInclusive; i++) {
                idsToAdd.Add(partDoc.Notes[i].Id);
            }
            if (Selection.AddIds(idsToAdd)) {
                MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
            }
        }

        public void TempSelectNotes(int x0, int x1, int y0, int y1) {
            var partDoc = CurrentPartDoc;
            if (partDoc == null) {
                return;
            }
            var tempIds = new List<Guid>();
            for (int i = 0; i < partDoc.Notes.Length; i++) {
                var note = partDoc.Notes[i];
                if (note.End > x0 && note.Position < x1 && note.Tone > y0 && note.Tone <= y1) {
                    tempIds.Add(note.Id);
                }
            }
            Selection.SetTemporarySelectionIds(tempIds);
            MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
        }

        public void CommitTempSelectNotes() {
            Selection.CommitTemporarySelection();
            MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
        }

        public void CleanupSelectedNotes() {
            Selection.Cleanup();
        }

        public void InsertNote() {
            if (PartId is not Guid partId) {
                return;
            }

            int snapUnit = DocManager.Inst.ProjectDoc.Resolution * 4 / SnapDiv;

            var fromNote = Selection.LastDocOrDefault();
            int DEFAULT_TONE = 12 * 5; // C4
            int tone = fromNote?.Tone ?? DEFAULT_TONE;
            int tick = fromNote?.End ?? (int)TickOffset;
            int dur = fromNote?.Duration ?? snapUnit;
            DocManager.Inst.StartUndoGroup("command.note.add");
            var note = NoteDoc.CreateDefault(tone, tick, dur);
            DocManager.Inst.ExecuteCmd(new AddNoteCommand(partId, note));
            SelectNote(note.Id);
            DocManager.Inst.EndUndoGroup();
        }

        public void TransposeSelection(int deltaNoteNum) {
            if (PartId is not Guid partId || Selection.IsEmpty) {
                return;
            }
            var selectedNotes = Selection.ResolveSelectedDocs();
            if (selectedNotes.Count == 0 || selectedNotes.Any(note => note.Tone + deltaNoteNum <= 0 || note.Tone + deltaNoteNum >= ViewConstants.MaxTone)) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.note.move");
            DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, selectedNotes.Select(n => n.Id), 0, deltaNoteNum));
            DocManager.Inst.EndUndoGroup();
        }
        public void MoveSelectedNotes(int deltaTicks) {
            if (PartId is not Guid partId || Selection.IsEmpty) {
                return;
            }
            var selectedNotes = Selection.ResolveSelectedDocs();
            if (selectedNotes.Count == 0) {
                return;
            }
            var delta = Math.Max(deltaTicks, -selectedNotes[0].Position);

            DocManager.Inst.StartUndoGroup("command.note.move");
            DocManager.Inst.ExecuteCmd(new MoveNoteCommand(partId, selectedNotes.Select(n => n.Id), delta, 0));
            DocManager.Inst.EndUndoGroup();
        }

        public void ResizeSelectedNotes(int deltaTicks) {
            if (PartId is not Guid partId || Selection.IsEmpty) {
                return;
            }
            var selectedNotes = Selection.ResolveSelectedDocs();
            if (selectedNotes.Count == 0) {
                return;
            }

            // ignore if change would make a note smaller than minimal size
            if (deltaTicks < 0) {
                int smallestDuration = selectedNotes.Min(n => n.Duration);
                int snapUnit = DocManager.Inst.ProjectDoc.Resolution * 4 / SnapDiv;
                int minNoteTicks = IsSnapOn ? snapUnit : 15;

                if (smallestDuration + deltaTicks < minNoteTicks) {
                    return;
                }
            }
            DocManager.Inst.StartUndoGroup("command.note.edit");
            DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, selectedNotes.Select(n => n.Id), deltaTicks));
            DocManager.Inst.EndUndoGroup();
        }

        public void MergeSelectedNotes() {
            if (PartId is not Guid partId || Selection.IsEmpty || Selection.Count <= 1) {
                return;
            }
            var notes = Selection.ResolveSelectedDocs();
            if (notes.Count <= 1) {
                return;
            }
            notes.Sort((a, b) => a.Position.CompareTo(b.Position));
            DocManager.Inst.StartUndoGroup("command.note.edit");
            DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(partId, notes[0].Id, notes[^1].End - notes[0].End));
            DocManager.Inst.ExecuteCmd(new RemoveNoteCommand(partId, notes.Skip(1).Select(n => n.Id)));
            DocManager.Inst.EndUndoGroup();
        }

        internal void DeleteSelectedNotes() {
            if (PartId is not Guid partId || Selection.IsEmpty) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.note.delete");
            DocManager.Inst.ExecuteCmd(new RemoveNoteCommand(partId, Selection.SelectedIds.ToArray()));
            DocManager.Inst.EndUndoGroup();
        }

        public void CopyNotes() {
            if (PartId != null && !Selection.IsEmpty) {
                DocManager.Inst.NotesClipboard = Selection.ToDocList();
            }
        }

        public void CutNotes() {
            if (PartId is Guid partId && !Selection.IsEmpty) {
                var selectedDocs = Selection.ToDocList();
                if (selectedDocs.Count > 0) {
                    DocManager.Inst.NotesClipboard = selectedDocs;
                    DocManager.Inst.StartUndoGroup("command.note.delete");
                    DocManager.Inst.ExecuteCmd(new RemoveNoteCommand(partId, selectedDocs.Select(n => n.Id).ToArray()));
                    DocManager.Inst.EndUndoGroup();
                }
            }
        }

        public void PasteNotes() {
            var doc = DocManager.Inst.ProjectDoc;
            if (PartId is Guid partId && doc.TryGetVoicePart(partId, out var partDoc) &&
                DocManager.Inst.NotesClipboard != null && DocManager.Inst.NotesClipboard.Count > 0) {
                int snapUnit = doc.Resolution * 4 / SnapDiv;
                int left = (DocManager.Inst.playPosTick / snapUnit) * snapUnit;
                int minPosition = DocManager.Inst.NotesClipboard.Min(note => note.Position);
                //If PlayPos is before the beginning of the part, don't paste.
                if (left < partDoc.Position) {
                    return;
                }
                int offset = left - minPosition - partDoc.Position;
                var pasted = DocManager.Inst.NotesClipboard
                    .Select(note => note with { Id = Guid.NewGuid(), Position = note.Position + offset })
                    .ToList();
                DocManager.Inst.StartUndoGroup("command.note.paste");
                DocManager.Inst.ExecuteCmd(new AddNoteCommand(partId, pasted));
                var afterPasteDoc = DocManager.Inst.ProjectDoc;
                if (afterPasteDoc.TryGetVoicePart(partId, out var afterPasteVp)) {
                    int minDurTick = afterPasteVp.GetMinDurTick(afterPasteDoc);
                    if (afterPasteVp.Duration < minDurTick) {
                        DocManager.Inst.ExecuteCmd(new ResizeVoicePartCommand(afterPasteVp.Id, minDurTick - afterPasteVp.Duration, false));
                    }
                }
                DocManager.Inst.EndUndoGroup();
                Selection.SelectIds(pasted.Select(n => n.Id));
                MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));

                var note = pasted[0];
                if (left < TickOffset || TickOffset + ViewportTicks < note.Position + note.Duration + partDoc.Position) {
                    TickOffset = ClampTickOffset(note.Position + note.Duration * 0.5 - ViewportTicks * 0.5);
                }
            }
        }

        /// <summary>Paste notes keeping only tone, relative position and duration.</summary>
        public void PastePlainNotes() {
            var doc = DocManager.Inst.ProjectDoc;
            if (PartId is Guid partId && doc.TryGetVoicePart(partId, out var partDoc) &&
                DocManager.Inst.NotesClipboard != null && DocManager.Inst.NotesClipboard.Count > 0) {
                int snapUnit = doc.Resolution * 4 / SnapDiv;
                int left = (DocManager.Inst.playPosTick / snapUnit) * snapUnit;
                int minPosition = DocManager.Inst.NotesClipboard.Min(note => note.Position);
                //If PlayPos is before the beginning of the part, don't paste.
                if (left < partDoc.Position) {
                    return;
                }
                int offset = left - minPosition - partDoc.Position;
                var pasted = DocManager.Inst.NotesClipboard
                    .Select(note => Core.Doc.NoteDoc.CreateDefault(note.Tone, note.Position + offset, note.Duration))
                    .ToList();
                DocManager.Inst.StartUndoGroup("command.note.paste");
                DocManager.Inst.ExecuteCmd(new AddNoteCommand(partId, pasted));
                var afterPasteDoc = DocManager.Inst.ProjectDoc;
                if (afterPasteDoc.TryGetVoicePart(partId, out var afterPasteVp)) {
                    int minDurTick = afterPasteVp.GetMinDurTick(afterPasteDoc);
                    if (afterPasteVp.Duration < minDurTick) {
                        DocManager.Inst.ExecuteCmd(new ResizeVoicePartCommand(afterPasteVp.Id, minDurTick - afterPasteVp.Duration, false));
                    }
                }
                DocManager.Inst.EndUndoGroup();
                Selection.SelectIds(pasted.Select(n => n.Id));
                MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));

                var note = pasted[0];
                if (left < TickOffset || TickOffset + ViewportTicks < note.Position + note.Duration + partDoc.Position) {
                    TickOffset = ClampTickOffset(note.Position + note.Duration * 0.5 - ViewportTicks * 0.5);
                }
            }
        }

        private void SetPlayPos(int tick, bool waitingRendering) {
            PlayPosWaitingRendering = waitingRendering;
            if (waitingRendering) {
                return;
            }
            tick -= CurrentPartDoc?.Position ?? 0;
            playPosTick = tick;
            PlayPosX = TickToneToPoint(tick, 0).X;
            PlayPosTick = tick;
            UpdateHighlight();
        }

        // All voice notes in the project, by where they start, with their bounds in the open
        // part's ticks. Playback highlights every note whose interval contains the playhead.
        private void RebuildPlaybackNoteIndex() {
            var partDoc = CurrentPartDoc;
            if (partDoc == null) {
                playbackNotes = Array.Empty<PlaybackNote>();
                playbackPrefixMaxRight = Array.Empty<int>();
                return;
            }
            var list = new List<PlaybackNote>(partDoc.Notes.Length);
            void AddPartNotes(VoicePartDoc vp, int offset, bool inOpenPart) {
                for (int i = 0; i < vp.Notes.Length; i++) {
                    var note = vp.Notes[i];
                    list.Add(new PlaybackNote(note.Position + offset, note.End + offset, note.Id, inOpenPart));
                }
            }
            AddPartNotes(partDoc, 0, true);
            foreach (var part in DocManager.Inst.ProjectDoc.Parts) {
                if (part is VoicePartDoc other && other.Id != partDoc.Id) {
                    AddPartNotes(other, other.Position - partDoc.Position, false);
                }
            }
            list.Sort((a, b) => a.Left.CompareTo(b.Left));
            playbackNotes = list.ToArray();
            playbackPrefixMaxRight = new int[playbackNotes.Length];
            int maxRight = int.MinValue;
            for (int i = 0; i < playbackNotes.Length; i++) {
                maxRight = Math.Max(maxRight, playbackNotes[i].Right);
                playbackPrefixMaxRight[i] = maxRight;
            }
        }

        record struct PlaybackNote(int Left, int Right, Guid NoteId, bool InOpenPart);

        private List<PlaybackNote> FindPlaybackNotesAtTick(int tick) {
            var found = new List<PlaybackNote>();
            // The last note starting at or before the tick; earlier notes may still cover it.
            int low = 0;
            int high = playbackNotes.Length - 1;
            while (low <= high) {
                int mid = low + (high - low) / 2;
                if (playbackNotes[mid].Left <= tick) {
                    low = mid + 1;
                } else {
                    high = mid - 1;
                }
            }
            for (int i = high; i >= 0; i--) {
                if (playbackPrefixMaxRight[i] <= tick) {
                    break;
                }
                var candidate = playbackNotes[i];
                if (candidate.Left <= tick && tick < candidate.Right) {
                    found.Add(candidate);
                }
            }
            found.Reverse();
            return found;
        }

        /// <summary>All voice notes whose interval contains <paramref name="tick"/>.</summary>
        public Guid[] FindVoiceNoteIdsAtTick(int tick) {
            var found = FindPlaybackNotesAtTick(tick);
            if (found.Count == 0) {
                return Array.Empty<Guid>();
            }
            var ids = new Guid[found.Count];
            for (int i = 0; i < found.Count; i++) {
                ids[i] = found[i].NoteId;
            }
            return ids;
        }

        /// <summary>
        /// The first note at a tick, preferring the open part's where notes overlap.
        /// </summary>
        public Guid? FindVoiceNoteAtTick(int tick) {
            var found = FindPlaybackNotesAtTick(tick);
            foreach (var candidate in found) {
                if (candidate.InOpenPart) {
                    return candidate.NoteId;
                }
            }
            return found.Count > 0 ? found[0].NoteId : null;
        }

        private void UpdateHighlight() {
            if (DocManager.Inst.rangeEndTick > DocManager.Inst.rangeStartTick) {
                int partPos = CurrentPartDoc?.Position ?? 0;
                int left = DocManager.Inst.rangeStartTick - partPos;
                int right = DocManager.Inst.rangeEndTick - partPos;
                PlayPosHighlightX = TickToneToPoint(left, 0).X;
                PlayPosHighlightWidth = (right - left) * TickWidth;
            } else {
                TickToLineTick((int)(PlayPosX / TickWidth + TickOffset), out int left, out int right);
                PlayPosHighlightX = TickToneToPoint(left, 0).X;
                PlayPosHighlightWidth = (right - left) * TickWidth;
            }
        }

        private void FocusNote(Core.Doc.NoteDoc note) => FocusNote(note.Position, note.Duration, note.Tone);

        private void FocusNote(int position, int duration, int tone) {
            TickOffset = ClampTickOffset(position + duration * 0.5 - ViewportTicks * 0.5);
            TrackOffset = Math.Clamp(ViewConstants.MaxTone - tone + 2 - ViewportTracks * 0.5, 0, VScrollBarMax);
        }

        private void ScrollIntoView(NoteDoc note) {
            if (note.Position < TickOffset || note.End > TickOffset + ViewportTicks) {
                AutoScroll(TickToneToPoint(note.Position, 0).X);
            }
            var toneMargin = 4;
            var noteOffset = ViewConstants.MaxTone - note.Tone - 1;
            if (noteOffset < TrackOffset + toneMargin) {
                TrackOffset = Math.Max(noteOffset - toneMargin, 0);
            } else if (noteOffset > TrackOffset + ViewportTracks - toneMargin) {
                TrackOffset = Math.Min(noteOffset + toneMargin - ViewportTracks, VScrollBarMax);
            }
        }

        public void OnNext(UCommand cmd, bool isUndo) {
            if (cmd is UNotification notif) {
                if (cmd is LoadPartNotification loadPart) {
                    var partId = loadPart.PartId;
                    if (DocManager.Inst.ProjectDoc.TryGetVoicePart(partId, out var partDoc)) {
                        LoadPart(partId);
                        double tickOffset = loadPart.tick - partDoc.Position - Bounds.Width / TickWidth / 2;
                        // Centred on the tick, but within the part where it can be, so that opening a part
                        // near its start or end puts that edge at the side of the view, as before the view
                        // could scroll past the part.
                        tickOffset = Math.Clamp(tickOffset, 0, Math.Max(0, partDoc.Duration - ViewportTicks));
                        TickOffset = ClampTickOffset(tickOffset);
                    }
                } else if (cmd is LoadProjectNotification) {
                    UnloadPart();
                } else if (cmd is SetPlayPosTickNotification setPlayPosTick) {
                    SetPlayPos(setPlayPosTick.playPosTick, setPlayPosTick.waitingRendering);
                    if (!setPlayPosTick.pause || Preferences.Default.LockStartTime == 1) {
                        MaybeAutoScroll(PlayPosX);
                    }
                } else if (cmd is SetRangeSelectionNotification) {
                    UpdateHighlight();
                } else if (cmd is FocusNoteNotification focusNote) {
                    if (PartId is Guid openPartId && focusNote.PartId == openPartId &&
                        DocManager.Inst.ProjectDoc.TryGetVoicePart(openPartId, out var partDoc)) {
                        for (int i = 0; i < partDoc.Notes.Length; i++) {
                            if (partDoc.Notes[i].Id == focusNote.NoteId) {
                                FocusNote(partDoc.Notes[i]);
                                if (Selection.Count <= 1) {
                                    SelectNote(focusNote.NoteId);
                                }
                                break;
                            }
                        }
                    }
                } else if (cmd is ValidateProjectNotification) {
                    UpdateKey();
                    OnPartModified();
                    RebuildPlaybackNoteIndex();
                    MessageBus.Current.SendMessage(new NotesRefreshEvent());
                }
            } else if (cmd is PartCommand partCommand) {
                if (cmd is ReplacePartCommand replacePart) {
                    if (!isUndo) {
                        LoadPart(replacePart.NewPartId);
                    } else {
                        LoadPart(replacePart.PartId);
                    }
                }
                if (PartId == null || partCommand.PartId != PartId) {
                    // Other parts on the track show in the piano roll, and set how far it scrolls.
                    if (PartId != null) {
                        Notify();
                        RebuildPlaybackNoteIndex();
                        MessageBus.Current.SendMessage(new NotesRefreshEvent());
                    }
                    return;
                }
                if (cmd is RemovePartCommand) {
                    if (!isUndo) {
                        UnloadPart();
                    }
                } else if (cmd is AddPartCommand addPart) {
                    if (isUndo && addPart.PartId == PartId) {
                        UnloadPart();
                    }
                } else if (cmd is ResizeVoicePartCommand) {
                    OnPartModified();
                } else if (cmd is MovePartCommand) {
                    OnPartModified();
                } else if (cmd is RenamePartCommand) {
                    LoadWindowTitle(PartId);
                }
            } else if (cmd is NoteCommand noteCommand) {
                CleanupSelectedNotes();
                if (PartId is Guid openPartId && noteCommand.PartId == openPartId) {
                    RebuildPlaybackNoteIndex();
                    MessageBus.Current.SendMessage(new NotesRefreshEvent());

                    if (noteCommand is RemoveNoteCommand && isUndo) {
                        if (Selection.SelectIds(noteCommand.TargetNoteIds)) {
                            MessageBus.Current.SendMessage(new NotesSelectionEvent(Selection));
                        }
                    }
                } else if (PartId is Guid currentPartId &&
                    DocManager.Inst.ProjectDoc.TryGetVoicePart(currentPartId, out var currentPart) &&
                    DocManager.Inst.ProjectDoc.TryGetPart(noteCommand.PartId, out var notePart) &&
                    notePart.TrackNo == currentPart.TrackNo) {
                    // Notes of other parts on the track show in the piano roll too, as after undoing an
                    // edit made while that part was open.
                    RebuildPlaybackNoteIndex();
                    MessageBus.Current.SendMessage(new NotesRefreshEvent());
                }
            } else if (cmd is TrackCommand) {
                if (cmd is RenameTrackCommand) {
                    LoadWindowTitle(PartId);
                    return;
                } else if (cmd is ChangeTrackColorCommand) {
                    LoadTrackColor(PartId);
                    return;
                } else if (cmd is RemoveTrackCommand removeTrack) {
                    if (PartId is Guid openPartId && removeTrack.RemovedPartIds.Contains(openPartId)) {
                        UnloadPart();
                    }
                }
                MessageBus.Current.SendMessage(new NotesRefreshEvent());
            }
        }

        private void MaybeAutoScroll(double positionX) {
            var autoScrollPreference = Convert.ToBoolean(Preferences.Default.PlaybackAutoScroll);
            if (autoScrollPreference) {
                AutoScroll(positionX);
            }
        }

        private void AutoScroll(double positionX) {
            double scrollDelta = GetScrollValueDelta(positionX);
            TickOffset = ClampTickOffset(TickOffset + scrollDelta);
        }

        private double GetScrollValueDelta(double positionX) {
            var pageScroll = Preferences.Default.PlaybackAutoScroll == 2;
            if (pageScroll) {
                return GetPageScrollScrollValueDelta(positionX);
            }
            return GetStationaryCursorScrollValueDelta(positionX);
        }

        private double GetStationaryCursorScrollValueDelta(double positionX) {
            double rightMargin = Preferences.Default.PlayPosMarkerMargin * Bounds.Width;
            if (positionX > rightMargin) {
                return (positionX - rightMargin) * playPosXToTickOffset;
            } else if (positionX < 0) {
                return positionX * playPosXToTickOffset;
            }
            return 0;
        }

        private double GetPageScrollScrollValueDelta(double positionX) {
            double leftMargin = (1 - Preferences.Default.PlayPosMarkerMargin) * Bounds.Width;
            if (positionX > Bounds.Width) {
                return (Bounds.Width - leftMargin) * playPosXToTickOffset;
            } else if (positionX < 0) {
                return (positionX - leftMargin) * playPosXToTickOffset;
            }
            return 0;
        }

    }
}
