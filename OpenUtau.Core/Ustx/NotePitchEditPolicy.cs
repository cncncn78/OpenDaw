using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUtau.Core.Ustx {
    /// <summary>
    /// Selection rule for per-note PIT parameters (pitch points / pitch curves on a
    /// note block). A PIT edit is unambiguous only when it targets a selected note
    /// or when exactly one note occupies the clicked time. With chords, unison
    /// stacks or other overlapping notes the user selects the target note first.
    /// </summary>
    public static class NotePitchEditPolicy {
        public static bool CanEditPitch(
                UNote note,
                IEnumerable<UNote>? notes,
                int tick,
                IEnumerable<UNote>? selection,
                bool lockUnselected) {
            if (!lockUnselected) {
                return true;
            }
            if (selection != null && selection.Contains(note)) {
                return true;
            }
            // A click on a pitch point can fall a few pixels outside the note's
            // tick range. Clamp the lookup to the clicked note's span so a solo
            // note stays editable at its edges while every note that shares that
            // time (chord / unison / overlap) still counts as ambiguity.
            int lookupTick = note.duration > 0
                ? Math.Clamp(tick, note.position, note.End)
                : tick;
            UNote? only = null;
            int overlapping = 0;
            foreach (var candidate in notes ?? Enumerable.Empty<UNote>()) {
                if (candidate == null || candidate.Error || candidate.duration <= 0) {
                    continue;
                }
                if (candidate.position <= lookupTick && lookupTick <= candidate.End) {
                    overlapping++;
                    only = candidate;
                    if (overlapping > 1) {
                        return false;
                    }
                }
            }
            return overlapping == 1 && ReferenceEquals(only, note);
        }
    }
}
