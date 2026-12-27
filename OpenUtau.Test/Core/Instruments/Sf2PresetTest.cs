using System;
using System.Collections.Immutable;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Instruments;
using Xunit;

namespace OpenUtau.Test.Core.Instruments {
    public class Sf2PresetTest {
        static ProjectDoc MakeProject(string instrumentId, string preset) {
            var track = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "SF2") with {
                InstrumentId = instrumentId,
                InstrumentPreset = preset,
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
        public void ParsePresetHandlesDefaults() {
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset(""));
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset(null));
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset("bogus"));
            Assert.Equal((128, 0), SoundFontBundleInspector.ParsePreset("128:0"));
            Assert.Equal((0, 40), SoundFontBundleInspector.ParsePreset("0:40"));
        }

        [Fact]
        public void ListPresetsReturnsBanks() {
            var sf2 = InstrumentManager.Inst.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            if (sf2 == null) {
                return;
            }
            var presets = SoundFontBundleInspector.ListPresets(sf2.Path);
            Assert.NotEmpty(presets);
            Assert.All(presets, p => Assert.True(p.Bank >= 0 && p.Bank <= 128 && p.Patch >= 0 && p.Patch <= 127));
            Assert.Equal(presets.Count, presets.Select(p => p.Id).Distinct().Count());
        }

        [Fact]
        public void DifferentPresetsRenderDifferentAudio() {
            var sf2 = InstrumentManager.Inst.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            if (sf2 == null) {
                return;
            }
            var presets = SoundFontBundleInspector.ListPresets(sf2.Path);
            // Pick two melodic presets (bank 0) that differ.
            var bank0 = presets.Where(p => p.Bank == 0).ToList();
            if (bank0.Count < 2) {
                return;
            }
            var a = MakeProject(sf2.Id, bank0[0].Id);
            var b = MakeProject(sf2.Id, bank0[1].Id);
            Assert.True(InstrumentRenderer.TryRenderPart(a, a.Tracks[0], (VoicePartDoc)a.Parts[0], out var audioA));
            Assert.True(InstrumentRenderer.TryRenderPart(b, b.Tracks[0], (VoicePartDoc)b.Parts[0], out var audioB));
            Assert.NotEmpty(audioA.Pcm);
            Assert.NotEmpty(audioB.Pcm);
            // Either length or samples differ; identical would mean the preset was ignored.
            bool differs = audioA.Pcm.Length != audioB.Pcm.Length
                || !audioA.Pcm.AsSpan(0, Math.Min(audioA.Pcm.Length, audioB.Pcm.Length))
                    .SequenceEqual(audioB.Pcm.AsSpan(0, Math.Min(audioA.Pcm.Length, audioB.Pcm.Length)));
            Assert.True(differs, $"presets {bank0[0].Id} and {bank0[1].Id} rendered identical audio");
        }

        [Fact]
        public void PresetChangeChangesRenderHash() {
            var track = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "SF2") with {
                InstrumentId = "sf2:foo",
                InstrumentPreset = "0:0",
            };
            var part = new VoicePartDoc(Guid.NewGuid(), "P", string.Empty, 0, 0, 960,
                ImmutableArray.Create(NoteDoc.CreateDefault(60, 0, 480)));
            ulong h1 = InstrumentTrackRenderer.ComputeHash(track, part);
            ulong h2 = InstrumentTrackRenderer.ComputeHash(track with { InstrumentPreset = "0:40" }, part);
            Assert.NotEqual(h1, h2);
        }
    }
}
