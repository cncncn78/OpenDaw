using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    /// <summary>Instrument tracks expose VEL as a drawable curve lane; renderers consume it at note onset.</summary>
    public class InstrumentVelocityCurveTest {
        static (UProject project, UTrack track, UVoicePart part, UNote note) BuildProject() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            track.InstrumentFlags = "g0 B10";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Lead" };
            var note = project.CreateNote(60, 0, 960);
            part.notes.Add(note);
            project.parts.Add(part);
            project.ValidateFull();
            return (project, track, part, note);
        }

        static UCurve VelCurve(params (int tick, int value)[] points) {
            var curve = new UCurve(UstxFormat.VEL) { abbr = UstxFormat.VEL };
            foreach (var (tick, value) in points) {
                curve.xs.Add(tick);
                curve.ys.Add(value);
            }
            return curve;
        }

        static float Rms(float[] pcm) {
            double sum = 0;
            foreach (var v in pcm) {
                sum += v * v;
            }
            return (float)System.Math.Sqrt(sum / System.Math.Max(1, pcm.Length));
        }

        [Fact]
        public void DrawnVelCurveOverridesPerNoteVelocityAtNoteOnset() {
            var (project, track, part, note) = BuildProject();
            var curves = new Dictionary<string, UCurve> { [UstxFormat.VEL] = VelCurve((0, 20), (960, 200)) };
            Assert.Equal(20f, InstrumentRenderer.NoteVelocity(part, note, curves), 3);
            note.position = 960;
            Assert.Equal(200f, InstrumentRenderer.NoteVelocity(part, note, curves), 3);
            note.position = 0;
            Assert.Equal(100f, InstrumentRenderer.NoteVelocity(part, note, null), 3);
            note.phonemeExpressions.Add(new UExpression(UstxFormat.VEL) { index = 0, value = 140f });
            Assert.Equal(140f, InstrumentRenderer.NoteVelocity(part, note, null), 3);
        }

        [Fact]
        public void BuiltinRendererAppliesDrawnVelCurveToAudio() {
            var (project, track, part, note) = BuildProject();
            var curve = VelCurve((0, 15));
            part.curves.Add(curve);
            Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var low));
            var lowRms = Rms(low.Pcm);
            curve.ys[0] = 200;
            Assert.True(InstrumentRenderer.TryRenderPart(project, track, part, out var high));
            var highRms = Rms(high.Pcm);
            Assert.True(lowRms > 0 && highRms > 0);
            Assert.True(highRms > lowRms * 1.5f, $"expected VEL curve to raise level: low={lowRms}, high={highRms}");
        }

        [Fact]
        public void InstrumentTracksNoLongerExposeAnchorPitchOrPitdLane() {
            var (project, track, part, note) = BuildProject();
            var abbrs = track.GetSupportedPianoRollExps(project).Select(d => d.abbr).ToList();
            Assert.DoesNotContain(UstxFormat.PITD, abbrs);
            Assert.Contains(UstxFormat.VEL, abbrs);
            Assert.Contains(UstxFormat.DYN, abbrs);
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, part, new BakePitch()));
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, part, new LoadRenderedPitch()));
            Assert.False(NoteBatchEditPolicy.IsAllowed(project, part, new ResetPitchBends()));
        }
    }
}
