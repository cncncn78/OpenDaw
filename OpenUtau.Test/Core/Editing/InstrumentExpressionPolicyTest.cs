using System.Linq;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    /// <summary>
    /// Instrument tracks only offer the expressions/parameters their selected
    /// instrument source actually consumes. Vocal tracks keep everything.
    /// </summary>
    public class InstrumentExpressionPolicyTest {
        [Fact]
        public void BuiltinInstrumentNoteExpressionsAreItsSupportedParameters() {
            var exps = UTrack.GetInstrumentNoteExpressions(InstrumentSourceType.Builtin);
            foreach (var abbr in new[] { UstxFormat.VEL, UstxFormat.VOL, UstxFormat.ATK, UstxFormat.DEC, UstxFormat.GEN, UstxFormat.BRE, UstxFormat.LPF, UstxFormat.NORM, UstxFormat.MOD, UstxFormat.SHFT }) {
                Assert.Contains(abbr, exps);
            }
            Assert.DoesNotContain(UstxFormat.PITD, exps);
            Assert.DoesNotContain(UstxFormat.CLR, exps);
            Assert.DoesNotContain(UstxFormat.ENG, exps);
            Assert.DoesNotContain(UstxFormat.TENC, exps);
        }

        [Fact]
        public void HostedInstrumentNoteExpressionsMatchWhatTheHostSends() {
            Assert.Equal(new[] { UstxFormat.VEL, UstxFormat.SHFT }, UTrack.GetInstrumentNoteExpressions(InstrumentSourceType.VST3));
            Assert.Equal(new[] { UstxFormat.VEL }, UTrack.GetInstrumentNoteExpressions(InstrumentSourceType.VST));
            Assert.Equal(new[] { UstxFormat.VEL }, UTrack.GetInstrumentNoteExpressions(InstrumentSourceType.SoundFont));
        }

        [Fact]
        public void BuiltinPianoRollExpressionsIncludeOnlyCurvesItRenders() {
            var exps = UTrack.GetInstrumentPianoRollExpressions(InstrumentSourceType.Builtin);
            foreach (var abbr in new[] { UstxFormat.DYN, UstxFormat.PITD, UstxFormat.VEL, UstxFormat.GEN, UstxFormat.GENC, UstxFormat.BRE, UstxFormat.BREC, UstxFormat.SHFC }) {
                Assert.Contains(abbr, exps);
            }
            Assert.DoesNotContain(UstxFormat.CLR, exps);
            Assert.DoesNotContain(UstxFormat.ENG, exps);
            Assert.DoesNotContain(UstxFormat.TENC, exps);
            Assert.DoesNotContain(UstxFormat.VOIC, exps);
        }

        [Fact]
        public void HostedPianoRollExpressionsHideVocalAndBuiltinOnlyCurves() {
            var vst3 = UTrack.GetInstrumentPianoRollExpressions(InstrumentSourceType.VST3);
            Assert.Contains(UstxFormat.DYN, vst3);
            Assert.Contains(UstxFormat.VEL, vst3);
            Assert.Contains(UstxFormat.SHFT, vst3);
            Assert.DoesNotContain(UstxFormat.PITD, vst3);
            Assert.DoesNotContain(UstxFormat.GENC, vst3);

            var vst2 = UTrack.GetInstrumentPianoRollExpressions(InstrumentSourceType.VST);
            Assert.Equal(new[] { UstxFormat.DYN, UstxFormat.VEL }, vst2);
            var sf2 = UTrack.GetInstrumentPianoRollExpressions(InstrumentSourceType.SoundFont);
            Assert.Equal(new[] { UstxFormat.DYN, UstxFormat.VEL }, sf2);
        }

        [Fact]
        public void VocalPianoRollKeepsAllProjectExpressions() {
            var project = OpenUtau.Test.TestProject.Create();
            var vocal = project.tracks[1];
            var abbrs = vocal.GetSupportedPianoRollExps(project).Select(d => d.abbr).ToList();
            Assert.Contains(UstxFormat.PITD, abbrs);
            Assert.Contains(UstxFormat.CLR, abbrs);
            Assert.Contains(UstxFormat.ENG, abbrs);
            Assert.Contains(UstxFormat.TENC, abbrs);
            Assert.Contains(UstxFormat.XSY, abbrs);
        }

        [Fact]
        public void InstrumentNotePropertiesUseTheBuiltinFilteredSet() {
            var project = OpenUtau.Test.TestProject.Create();
            var instrument = project.tracks[2];
            var abbrs = instrument.GetSupportedExps(project).Select(d => d.abbr).ToList();
            Assert.Contains(UstxFormat.VEL, abbrs);
            Assert.Contains(UstxFormat.SHFT, abbrs);
            Assert.DoesNotContain(UstxFormat.PITD, abbrs);
            Assert.DoesNotContain(UstxFormat.CLR, abbrs);
            Assert.DoesNotContain(UstxFormat.ENG, abbrs);
        }
    }
}
