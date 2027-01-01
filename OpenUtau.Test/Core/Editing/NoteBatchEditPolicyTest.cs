using OpenUtau.Core.Editing;
using OpenUtau.Core.Format;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    public class NoteBatchEditPolicyTest {
        static readonly BatchEdit[] vocalOnlyEdits = {
            new AutoLegato(),
            new FixOverlap(),
            new BakePitch(),
            new LoadRenderedPitch(),
            new ResetPitchBends(),
        };

        [Fact]
        public void MonophonicNoteEditsAreDisabledOnInstrumentTracks() {
            foreach (var edit in vocalOnlyEdits) {
                Assert.False(NoteBatchEditPolicy.IsAllowed(UTrackType.Instrument, edit),
                    $"{edit.GetType().Name} must not run on Instrument tracks");
            }
        }

        [Fact]
        public void MonophonicNoteEditsStayAvailableOnVocalTracks() {
            foreach (var edit in vocalOnlyEdits) {
                Assert.True(NoteBatchEditPolicy.IsAllowed(UTrackType.Vocal, edit),
                    $"{edit.GetType().Name} must stay available on Vocal tracks");
            }
        }

        [Fact]
        public void OtherNoteEditsStayAvailableOnInstrumentTracks() {
            var edit = new AddTailNote("-", "pianoroll.menu.notes.addtaildash");
            Assert.True(NoteBatchEditPolicy.IsAllowed(UTrackType.Instrument, edit));
            Assert.True(NoteBatchEditPolicy.IsAllowed(UTrackType.Vocal, edit));
        }

        [Fact]
        public void TrackLookupUsesThePartsTrackType() {
            var project = OpenUtau.Test.TestProject.Create();
            var vocalPart = new UVoicePart { trackNo = 1 };
            var instrumentPart = new UVoicePart { trackNo = 2 };
            Assert.True(NoteBatchEditPolicy.IsAllowed(project, vocalPart, new AutoLegato()));
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, instrumentPart, new AutoLegato()));
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, instrumentPart, new FixOverlap()));
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, instrumentPart, new BakePitch()));
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, instrumentPart, new LoadRenderedPitch()));
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, instrumentPart, new ResetPitchBends()));
            Assert.True(NoteBatchEditPolicy.IsAllowed(project, null, new BakePitch()));
        }
    }
}
