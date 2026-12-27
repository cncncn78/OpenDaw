using OpenUtau.Core.Format;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Test {
    /// <summary>Test-only project with the legacy three default tracks.</summary>
    public static class TestProject {
        public static UProject Create() {
            var project = Ustx.Create();
            project.tracks.Add(new UTrack("Audio 1") { TrackNo = 0, TrackType = UTrackType.Audio, TrackColor = "Green" });
            project.tracks.Add(new UTrack("Vocal 1") { TrackNo = 1, TrackType = UTrackType.Vocal, TrackColor = "Blue" });
            project.tracks.Add(new UTrack("Instrument 1") {
                TrackNo = 2, TrackType = UTrackType.Instrument, TrackColor = "Orange",
                InstrumentId = OpenUtau.Core.Instruments.InstrumentManager.DefaultInstrumentId, InstrumentFlags = string.Empty,
            });
            return project;
        }
    }
}
