using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Instruments;
using Xunit;

namespace OpenUtau.Test.Core.Instruments {
    /// <summary>
    /// Optional real-plugin checks. Only run when DAWNOU_TEST_REAL_HOSTS=1 is set,
    /// because loading third-party native modules in-process can crash the test
    /// runner and the machine's installed plug-ins are not a stable fixture.
    /// </summary>
    public class InstrumentHostRealTest {
        static bool Enabled => Environment.GetEnvironmentVariable("DAWNOU_TEST_REAL_HOSTS") == "1";

        static ProjectDoc MakeProject(string instrumentId) {
            var track = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "Inst") with {
                InstrumentId = instrumentId,
            };
            var part = new VoicePartDoc(
                Guid.NewGuid(), "Part", string.Empty, 0, 0, 960,
                ImmutableArray.Create(NoteDoc.CreateDefault(60, 0, 480)));
            return ProjectDoc.Empty with {
                Id = Guid.NewGuid(),
                TimeAxis = TimeAxisDoc.Default,
                Tracks = ImmutableArray.Create(track),
                Parts = ImmutableArray.Create<PartDoc>(part),
            };
        }

        [Fact]
        public void SoundFontHostRendersWhenFixtureInstalled() {
            if (!Enabled) {
                return;
            }
            var sf = InstrumentManager.Inst.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            if (sf == null) {
                return; // no SF2 installed in this environment
            }
            var doc = MakeProject(sf.Id);
            var track = doc.Tracks[0];
            var part = (VoicePartDoc)doc.Parts[0];
            Assert.True(InstrumentRenderer.TryRenderPart(doc, track, part, out var audio));
            Assert.True(audio.Pcm.Length > 0);
            Assert.True(audio.Pcm.Max(Math.Abs) > 0.001f, "SF2 render should produce audible PCM");
            Assert.Equal(2, audio.Channels);
        }

        [Fact]
        public void Vst3HostRendersWhenFixtureInstalled() {
            if (!Enabled) {
                return;
            }
            var vst = InstrumentManager.Inst.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.VST3 && i.IsPlayable);
            if (vst == null) {
                return; // no VST3 installed in this environment
            }
            var doc = MakeProject(vst.Id);
            var track = doc.Tracks[0];
            var part = (VoicePartDoc)doc.Parts[0];
            Assert.True(InstrumentRenderer.TryRenderPart(doc, track, part, out var audio));
            Assert.True(audio.Pcm.Length > 0);
            Assert.True(audio.Pcm.Max(Math.Abs) > 0.0001f, "VST3 render should produce PCM");
            Assert.Equal(2, audio.Channels);
        }
    }
}
