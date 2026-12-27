using System.Linq;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core.Editing {
    /// <summary>
    /// Track-kind rules for automatic overlap avoidance while editing notes by hand.
    /// Instrument tracks are polyphonic: drawing a new note over existing notes, or
    /// resizing a note into its neighbour, must leave the other notes untouched.
    /// Vocal tracks keep the original monophonic behaviour (drawing a note shortens
    /// the note underneath, and edge-dragging a note trims its neighbour).
    /// </summary>
    public static class NoteOverlapEditPolicy {
        public static bool AutoShortenOverlappingNotes(UTrackType trackType) =>
            trackType != UTrackType.Instrument;

        public static bool AutoShortenOverlappingNotes(UProject project, UVoicePart? part) {
            if (part == null || part.trackNo < 0 || part.trackNo >= project.tracks.Count) {
                return true;
            }
            return AutoShortenOverlappingNotes(project.tracks[part.trackNo].TrackType);
        }

        /// <summary>
        /// The existing note that drawing <paramref name="newNote"/> should shorten,
        /// or null when the track allows the overlap as-is (Instrument tracks).
        /// </summary>
        public static UNote? PreviousNoteToShorten(UProject project, UVoicePart part, UNote newNote) {
            if (!AutoShortenOverlappingNotes(project, part)) {
                return null;
            }
            return part.notes.FirstOrDefault(n => n.position < newNote.position && newNote.position < n.End);
        }
    }
}
