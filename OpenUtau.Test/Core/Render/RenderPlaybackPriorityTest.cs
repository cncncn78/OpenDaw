using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    /// <summary>Playback scheduling: whichever instrument part covers/is nearest the playhead renders first.</summary>
    public class RenderPlaybackPriorityTest {
        static InstrumentPartRequest Request(double startMs, double lengthMs) {
            return new InstrumentPartRequest {
                part = new UVoicePart(),
                offsetMs = startMs,
                estimatedLengthMs = lengthMs,
            };
        }

        [Fact]
        public void InstrumentRequestsCoveringPlayheadComeFirst() {
            var far = Request(10000, 1000);
            var nearAfter = Request(2000, 1000);
            var covering = Request(0, 3000);
            var ordered = RenderEngine.OrderInstrumentRequestsForPlayback(new[] { far, nearAfter, covering }, 500);
            Assert.Same(covering, ordered[0]);
            Assert.Same(nearAfter, ordered[1]);
            Assert.Same(far, ordered[2]);
        }

        [Fact]
        public void InstrumentRequestsBeforePlayheadComeAfterCoveringOnes() {
            var before = Request(0, 1000);
            var covering = Request(900, 1200);
            var after = Request(1500, 500);
            var ordered = RenderEngine.OrderInstrumentRequestsForPlayback(new[] { after, before, covering }, 1000);
            Assert.Same(covering, ordered[0]);
            Assert.Same(after, ordered[1]);
            Assert.Same(before, ordered[2]);
        }
    }
}
