using System;
using System.Collections.Generic;
using Avalonia;
using OpenUtau.App.Controls;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Util;

namespace OpenUtau.App.ViewModels {
    public struct NoteHitInfo {
        public Guid NoteId;
        public NoteDoc? NoteDoc;
        public bool hitBody;
        public bool hitResizeArea;
        public bool hitResizeAreaFromStart;
        public bool hitX;
    }

    class NotesViewModelHitTest {
        private readonly NotesViewModel viewModel;

        public NotesViewModelHitTest(NotesViewModel viewModel) {
            this.viewModel = viewModel;
        }

        private bool TryGetOpenPart(out ProjectDoc doc, out VoicePartDoc partDoc) {
            doc = DocManager.Inst.ProjectDoc;
            if (viewModel.PartId is Guid partId && doc.TryGetVoicePart(partId, out var vp)) {
                partDoc = vp;
                return true;
            }
            partDoc = null!;
            return false;
        }

        public NoteHitInfo HitTestNote(Point point) {
            if (!TryGetOpenPart(out _, out var partDoc)) {
                return default;
            }
            NoteHitInfo result = default;
            int tick = viewModel.PointToTick(point);
            for (int i = 0; i < partDoc.Notes.Length; i++) {
                var note = partDoc.Notes[i];
                if (note.Position > tick || note.End < tick) {
                    continue;
                }
                result.NoteId = note.Id;
                result.NoteDoc = note;
                result.hitX = true;
                var tone = viewModel.PointToToneDouble(point);
                if (tone > note.AdjustedTone + 0.5 || tone < note.AdjustedTone - 0.5) {
                    continue;
                }
                result.hitBody = true;
                double x1 = viewModel.TickToneToPoint(note.Position, note.AdjustedTone).X;
                double x2 = viewModel.TickToneToPoint(note.End, tone).X;
                var hitLeftResizeArea = point.X >= x1 && point.X < x1 + ViewConstants.ResizeMargin;
                var hitRightResizeArea = point.X <= x2 && point.X > x2 - ViewConstants.ResizeMargin;
                result.hitResizeAreaFromStart = hitLeftResizeArea && !hitRightResizeArea;
                result.hitResizeArea = hitLeftResizeArea || hitRightResizeArea;
                break;
            }
            return result;
        }

        public Guid? HitTestOtherPartNote(Point point) {
            if (!TryGetOpenPart(out var doc, out var partDoc) || HitTestNote(point).hitBody) {
                return null;
            }
            int tick = viewModel.PointToTick(point) + partDoc.Position;
            double tone = viewModel.PointToToneDouble(point);
            return OtherPartAt(doc, partDoc, tick, other => {
                for (int i = 0; i < other.Notes.Length; i++) {
                    var note = other.Notes[i];
                    if (other.Position + note.Position <= tick && tick <= other.Position + note.End &&
                        Math.Abs(tone - note.AdjustedTone) <= 0.5) {
                        return true;
                    }
                }
                return false;
            });
        }

        private Guid? OtherPartAt(ProjectDoc doc, VoicePartDoc currentPart, int tick, Func<VoicePartDoc, bool> predicate) {
            for (int i = 0; i < doc.Parts.Length; i++) {
                if (doc.Parts[i] is not VoicePartDoc other || other.Id == currentPart.Id || other.TrackNo != currentPart.TrackNo) {
                    continue;
                }
                if (tick >= other.Position && tick <= other.End && predicate(other)) {
                    return other.Id;
                }
            }
            return null;
        }
    }
}
