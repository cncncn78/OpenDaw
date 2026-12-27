using System;
using System.IO;
using System.Linq;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    public class OpenUtauExportTest {
        sealed class ExportSinger : USinger {
            public ExportSinger() { found = true; }
            public override string Id => "TestSinger";
            public override string Name => "TestSinger";
        }

        [Fact]
        public void OdpAssociationNeverClaimsUstx() {
            Assert.Equal(new[] { ".odpx" }, OpenDawFileAssociation.OwnedExtensions);
            Assert.DoesNotContain(".ustx", OpenDawFileAssociation.OwnedExtensions);
            Assert.Equal(".odpx", OpenDawFileAssociation.Extension);
        }

        [Fact]
        public void UstxExportDropsInstrumentTracksAndKeepsVocalSettings() {
            var dir = Path.Combine(Path.GetTempPath(), "opendaw-export-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var project = OpenUtau.Test.TestProject.Create();
                var audio = project.tracks[0];
                var vocal = project.tracks[1];
                var instrument = project.tracks[2];

                // Vocal track parameters that must survive the export.
                vocal.TrackName = "Lead Vocal";
                vocal.TrackColor = "Red";
                vocal.Volume = -7.5;
                vocal.Pan = -18;
                vocal.Singer = new ExportSinger();
                vocal.RendererSettings.renderer = "WORLDLINE-R";
                vocal.RendererSettings.resampler = "resampler.exe";
                vocal.RendererSettings.wavtool = "wavtool.exe";
                vocal.ExpressionGraph = "graph-1";
                vocal.TrackExpressions.Add(new UExpressionDescriptor("vocal custom", "vcst", 0, 100, 50));

                var vocalPart = new UVoicePart { trackNo = 1, position = 0, Duration = 1920, name = "Vocal Line" };
                var n1 = project.CreateNote(60, 0, 480);
                n1.lyric = "a";
                var n2 = project.CreateNote(64, 480, 480);
                n2.lyric = "i";
                vocalPart.notes.Add(n1);
                vocalPart.notes.Add(n2);
                project.parts.Add(vocalPart);

                var instrumentPart = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Guitar" };
                var n3 = project.CreateNote(67, 0, 480);
                n3.lyric = "C4";
                instrumentPart.notes.Add(n3);
                project.parts.Add(instrumentPart);

                var path = Path.Combine(dir, "openutau-copy.ustx");
                Assert.True(UstxFormat.SaveOpenUtauCompatible(path, project));

                var yaml = File.ReadAllText(path);
                Assert.Contains("ustx_version:", yaml);
                // Vocal settings survive in the written YAML even when a singer
                // cannot be resolved by the local test environment.
                Assert.Contains("singer: TestSinger", yaml);
                Assert.Contains("renderer: WORLDLINE-R", yaml);
                Assert.Contains("resampler: resampler.exe", yaml);
                Assert.Contains("wavtool: wavtool.exe", yaml);
                Assert.Contains("expression_graph: graph-1", yaml);
                Assert.DoesNotContain("track_type: 2", yaml);

                var loaded = UstxFormat.Load(path);
                // Audio + Vocal remain; Instrument is gone.
                Assert.Equal(2, loaded.tracks.Count);
                Assert.DoesNotContain(loaded.tracks, t => t.TrackType == UTrackType.Instrument);
                Assert.Equal(UTrackType.Audio, loaded.tracks[0].TrackType);
                Assert.Equal(UTrackType.Vocal, loaded.tracks[1].TrackType);
                Assert.Equal(new[] { 0, 1 }, loaded.tracks.Select(t => t.TrackNo).ToArray());

                var lv = loaded.tracks[1];
                Assert.Equal("Lead Vocal", lv.TrackName);
                Assert.Equal("Red", lv.TrackColor);
                Assert.Equal(-7.5, lv.Volume, 3);
                Assert.Equal(-18, lv.Pan, 3);
                Assert.NotNull(lv.Singer);
                Assert.Equal("TestSinger", lv.Singer!.Name);
                Assert.Equal("graph-1", lv.ExpressionGraph);
                Assert.Contains(lv.TrackExpressions, e => e.abbr == "vcst");

                var parts = loaded.parts.OfType<UVoicePart>().ToList();
                Assert.Single(parts);
                Assert.Equal(1, parts[0].trackNo);
                Assert.Equal("Vocal Line", parts[0].name);
                Assert.Equal(new[] { "a", "i" }, parts[0].notes.Select(n => n.lyric).ToArray());
                Assert.DoesNotContain(loaded.parts, p => p.trackNo == 2 || p.name == "Guitar");

                // The working project keeps its Instrument track and part.
                Assert.Equal(3, project.tracks.Count);
                Assert.Equal(UTrackType.Instrument, project.tracks[2].TrackType);
                Assert.Contains(project.parts, p => p.trackNo == 2);
            } finally {
                Directory.Delete(dir, true);
            }
        }
    }
}
