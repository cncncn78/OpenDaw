using System;
using System.IO;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// SoundFont preset selection: bank:patch parsing, preset metadata cache,
    /// renderer selecting that preset on MeltySynth channels, render-hash
    /// invalidation, .odpx round-trip and undo/instrument-change semantics.
    /// </summary>
    public class Sf2PresetTest {
        static string? FindRepoRoot() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null) {
                if (Directory.Exists(System.IO.Path.Combine(dir.FullName, "tools", "vsttest", "sf2"))) {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        static (UProject project, UTrack track, UVoicePart part) Build(UInstrument sf2, string preset) {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = sf2.Id;
            track.InstrumentFlags = string.Empty;
            track.InstrumentPreset = preset;
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "SF2" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            project.parts.Add(part);
            project.ValidateFull();
            return (project, track, part);
        }

        [Fact]
        public void ParsePresetHandlesDefaultsAndBounds() {
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset(""));
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset(null));
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset("bogus"));
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset("129:0"));
            Assert.Equal((0, 0), SoundFontBundleInspector.ParsePreset("0:128"));
            Assert.Equal((128, 0), SoundFontBundleInspector.ParsePreset("128:0"));
            Assert.Equal((0, 40), SoundFontBundleInspector.ParsePreset("0:40"));
            Assert.Equal((7, 12), SoundFontBundleInspector.ParsePreset("7:12"));
        }

        [Fact]
        public void ListPresetsAndRenderSelectTheRequestedPreset() {
            string? root = FindRepoRoot();
            if (root == null) {
                return; // optional local SF2 fixture
            }
            string sf2Dir = System.IO.Path.Combine(root, "tools", "vsttest", "sf2");
            if (!Directory.Exists(sf2Dir)) {
                return;
            }
            var manager = InstrumentManager.Inst;
            manager.InstallInstruments(sf2Dir);
            manager.Refresh();
            var sf2 = manager.Instruments.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            if (sf2 == null) {
                return;
            }
            var presets = SoundFontBundleInspector.ListPresets(sf2.Path);
            Assert.NotEmpty(presets);
            Assert.All(presets, p => {
                Assert.InRange(p.Bank, 0, 128);
                Assert.InRange(p.Patch, 0, 127);
                Assert.False(string.IsNullOrWhiteSpace(p.Name));
                Assert.Equal($"{p.Bank}:{p.Patch}", p.Id);
            });
            Assert.Equal(presets.Count, presets.Select(p => p.Id).Distinct().Count());
            var bank0 = presets.Where(p => p.Bank == 0).ToList();
            if (bank0.Count < 2) {
                return;
            }
            var presetA = bank0[0];
            var presetB = bank0.FirstOrDefault(p => p.Id != presetA.Id);
            if (presetB == null) {
                return;
            }
            var (projectA, trackA, partA) = Build(sf2, presetA.Id);
            var (projectB, trackB, partB) = Build(sf2, presetB.Id);
            Assert.NotEqual(InstrumentRenderCache.ComputeHash(projectA, trackA, partA),
                InstrumentRenderCache.ComputeHash(projectB, trackB, partB));
            Assert.True(InstrumentRenderer.TryRenderPart(projectA, trackA, partA, out var audioA));
            Assert.True(InstrumentRenderer.TryRenderPart(projectB, trackB, partB, out var audioB));
            Assert.NotEmpty(audioA.Pcm);
            Assert.NotEmpty(audioB.Pcm);
            int n = Math.Min(audioA.Pcm.Length, audioB.Pcm.Length);
            bool differs = audioA.Pcm.Length != audioB.Pcm.Length
                || !audioA.Pcm.AsSpan(0, n).SequenceEqual(audioB.Pcm.AsSpan(0, n));
            Assert.True(differs, $"presets {presetA.Id} and {presetB.Id} rendered identical audio");
        }

        [Fact]
        public void PresetSurvivesSaveLoadAndUndoCommands() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "sf2:bank";
            track.InstrumentPreset = "0:40";
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "opendaw-sf2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var path = System.IO.Path.Combine(dir, "preset.odpx");
                Assert.True(UstxFormat.Save(path, project));
                var loaded = UstxFormat.Load(path);
                Assert.Equal("0:40", loaded.tracks[2].InstrumentPreset);

                var cmd = new TrackChangeInstrumentPresetCommand(project, track, "0:7");
                cmd.Execute();
                Assert.Equal("0:7", track.InstrumentPreset);
                cmd.Unexecute();
                Assert.Equal("0:40", track.InstrumentPreset);

                // Switching instruments clears the old preset; undo restores it.
                var change = new TrackChangeInstrumentCommand(project, track, "builtin.nova-saw");
                change.Execute();
                Assert.Equal(string.Empty, track.InstrumentPreset);
                change.Unexecute();
                Assert.Equal("0:40", track.InstrumentPreset);
                Assert.Equal("sf2:bank", track.InstrumentId);
            } finally {
                Directory.Delete(dir, true);
            }
        }
    }
}
