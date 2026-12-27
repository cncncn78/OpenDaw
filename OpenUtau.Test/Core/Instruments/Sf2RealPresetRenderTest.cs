using System;
using System.Collections.Immutable;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Instruments;
using Xunit;

namespace OpenUtau.Test.Core.Instruments {
    /// <summary>Opt-in real-bank test (DAWNOU_TEST_REAL_HOSTS=1) with a real SF2 preset.</summary>
    public class Sf2RealPresetRenderTest {
        [Fact]
        public void ChosenPresetRendersAudiblePcm() {
            if (Environment.GetEnvironmentVariable("DAWNOU_TEST_REAL_HOSTS") != "1") {
                return;
            }
            var sf2 = InstrumentManager.Inst.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            if (sf2 == null) {
                return;
            }
            var preset = SoundFontBundleInspector.ListPresets(sf2.Path).FirstOrDefault(p => p.Bank == 0 && p.Patch == 40);
            if (preset == null) {
                return;
            }
            var track = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "SF2") with {
                InstrumentId = sf2.Id,
                InstrumentPreset = preset.Id,
            };
            var part = new VoicePartDoc(Guid.NewGuid(), "P", string.Empty, 0, 0, 960,
                ImmutableArray.Create(NoteDoc.CreateDefault(60, 0, 480)));
            var doc = ProjectDoc.Empty with {
                Id = Guid.NewGuid(),
                TimeAxis = TimeAxisDoc.Default,
                Tracks = ImmutableArray.Create(track),
                Parts = ImmutableArray.Create<PartDoc>(part),
            };
            Assert.True(InstrumentRenderer.TryRenderPart(doc, track, part, out var audio));
            Assert.NotEmpty(audio.Pcm);
            Console.WriteLine($"[real] preset={preset.Name} peak={audio.Pcm.Max(Math.Abs):F4} len={audio.Pcm.Length}");
            Assert.True(audio.Pcm.Max(Math.Abs) > 0.001f);
        }
    }
}
