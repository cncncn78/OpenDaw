using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.SignalChain;
using Xunit;

namespace OpenUtau.Test.Core.Instruments {
    public class InstrumentRenderTest {
        static ProjectDoc MakeProject(out TrackDoc track, out VoicePartDoc part, string instrumentId) {
            var t = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "Track1") with {
                InstrumentId = instrumentId,
                InstrumentFlags = "P86",
            };
            var p = new VoicePartDoc(
                Guid.NewGuid(), "Part", string.Empty, 0, 0, 960,
                ImmutableArray.Create(
                    NoteDoc.CreateDefault(60, 0, 480),
                    NoteDoc.CreateDefault(64, 480, 480)));
            track = t;
            part = p;
            return ProjectDoc.Empty with {
                Id = Guid.NewGuid(),
                TimeAxis = TimeAxisDoc.Default,
                Tracks = ImmutableArray.Create(t),
                Parts = ImmutableArray.Create<PartDoc>(p),
            };
        }

        [Fact]
        public void LibraryExposesBuiltinsAndFolders() {
            InstrumentManager.EnsureInstrumentFolders();
            Assert.True(Directory.Exists(PathManager.Inst.InstrumentsPath));
            Assert.True(Directory.Exists(PathManager.Inst.InstrumentsVst3Path));
            Assert.True(Directory.Exists(PathManager.Inst.InstrumentsVst2Path));
            Assert.True(Directory.Exists(PathManager.Inst.InstrumentsSoundFontsPath));
            Assert.True(InstrumentManager.Inst.BuiltinInstruments.Count >= 10);
            Assert.All(InstrumentManager.Inst.BuiltinInstruments, i => Assert.True(i.IsPlayable));
        }

        [Fact]
        public void BuiltinInstrumentRendersNotes() {
            var doc = MakeProject(out var track, out var part, "builtin.velvet-ep");
            Assert.True(InstrumentRenderer.TryEstimate(doc, track, part, out _, out _));
            Assert.True(InstrumentRenderer.TryRenderPart(doc, track, part, out var audio));
            Assert.NotEmpty(audio.Pcm);
            Assert.True(audio.Pcm.Max(Math.Abs) > 0.01f, "rendered PCM should be audible");
            Assert.Equal(1, audio.Channels);
        }

        [Fact]
        public void InstrumentTrackRendersIntoMixPlanner() {
            var doc = MakeProject(out var track, out var part, "builtin.velvet-ep");
            var planner = new MixPlanner();
            var specs = new System.Collections.Generic.List<MixPlanner.SlotSpec>();
            InstrumentTrackRenderer.PrepareAndRender(doc, planner, specs, -1);
            Assert.Single(specs);
            ulong hash = InstrumentTrackRenderer.ComputeHash(track, part);
            Assert.True(planner.TryGetPhrasePcm(part.Id, hash, out var placement));
            Assert.True(placement.pcm.Length > 0);
        }

        [Fact]
        public void TrackInstrumentFieldsRoundTrip() {
            var track = TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "Lead") with {
                InstrumentId = "vst3:foo",
                InstrumentFlags = "g-20 B35",
            };
            Assert.Equal("vst3:foo", track.InstrumentId);
            Assert.Equal("g-20 B35", track.InstrumentFlags);
            var cmd = new SetTrackInstrumentCommand(track.Id, "sf2:bar");
            var doc = ProjectDoc.Empty with { Tracks = ImmutableArray.Create(track) };
            var reduced = cmd.Reduce(doc);
            Assert.Equal("sf2:bar", reduced.Tracks[0].InstrumentId);
        }

        [Fact]
        public void FlagsParseAndFormat() {
            var values = InstrumentFlags.Parse("g-20 B35 A120");
            Assert.Equal(-20, values.Gender);
            Assert.Equal(35, values.Breath);
            Assert.Equal(120, values.Attack);
            var text = InstrumentFlags.Format(values);
            Assert.Contains("g-20", text);
            Assert.Contains("B35", text);
        }
    }
}
