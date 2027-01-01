using System;
using System.IO;
using System.Text;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using PluginUI.Host.Vst3;
using Xunit;

namespace OpenUtau.Core.Editing {
    /// <summary>VST3/VST2 state + preset persistence: project field, hash, undo, preset file round-trip.</summary>
    public class InstrumentStatePersistenceTest {
        static readonly Guid TestClassId = Guid.ParseExact("ABCDEF019182FAEB4447534244657864", "N");

        static string MakeBundle(string root) {
            string bundle = Path.Combine(root, "Test Synth.vst3");
            Directory.CreateDirectory(Path.Combine(bundle, "Contents", "Resources"));
            Directory.CreateDirectory(Path.Combine(bundle, "Contents", "x86_64-win"));
            File.WriteAllBytes(Path.Combine(bundle, "Contents", "x86_64-win", "Test Synth.vst3"), new byte[] { 1, 2, 3 });
            File.WriteAllText(Path.Combine(bundle, "Contents", "Resources", "moduleinfo.json"),
                "{\"Name\":\"Test Synth\",\"Classes\":[{\"CID\":\"ABCDEF019182FAEB4447534244657864\",\"Category\":\"Audio Module Class\",\"Sub Categories\":[\"Instrument\",\"Synth\"]}]}");
            return bundle;
        }

        static UInstrument TestInstrument(string bundle) => new UInstrument {
            Id = "vst3.test",
            Name = "Test Synth",
            SourceType = InstrumentSourceType.VST3,
            Path = bundle,
        };

        [Fact]
        public void StoredStateChangesRenderHash() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            track.InstrumentFlags = "g0";
            var part = new UVoicePart { trackNo = 2, Duration = 1920 };
            part.notes.Add(project.CreateNote(60, 0, 480));
            project.parts.Add(part);
            project.ValidateFull();
            ulong before = InstrumentRenderCache.ComputeHash(project, track, part);
            track.InstrumentState = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 });
            ulong after = InstrumentRenderCache.ComputeHash(project, track, part);
            Assert.NotEqual(before, after);
            track.InstrumentState = string.Empty;
            Assert.Equal(before, InstrumentRenderCache.ComputeHash(project, track, part));
        }

        [Fact]
        public void StateCommandAndInstrumentChangeAreUndoable() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            string oldState = Convert.ToBase64String(new byte[] { 9, 8, 7 });
            track.InstrumentState = oldState;
            string newState = Convert.ToBase64String(new byte[] { 5, 4, 3 });
            var stateCommand = new TrackChangeInstrumentStateCommand(project, track, newState);
            stateCommand.Execute();
            Assert.Equal(newState, track.InstrumentState);
            stateCommand.Unexecute();
            Assert.Equal(oldState, track.InstrumentState);
            // Changing the instrument clears the old plug-in's state; undo restores it.
            var change = new TrackChangeInstrumentCommand(project, track, "builtin.nova-saw", newState: "");
            change.Execute();
            Assert.Equal(string.Empty, track.InstrumentState);
            change.Unexecute();
            Assert.Equal(oldState, track.InstrumentState);
        }

        [Fact]
        public void Vst3PresetFileRoundTripsToStoredState() {
            string temp = Path.Combine(Path.GetTempPath(), "opendaw-state-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try {
                string bundle = MakeBundle(temp);
                var instrument = TestInstrument(bundle);
                var info = Vst3BundleInspector.Inspect(bundle);
                Assert.Equal("ABCDEF019182FAEB4447534244657864", info.ClassId);
                byte[] componentState = Encoding.UTF8.GetBytes("component-state-payload");
                string presetFile = Path.Combine(temp, "test.vstpreset");
                File.WriteAllBytes(presetFile, VstPreset.Write(TestClassId, componentState, ReadOnlySpan<byte>.Empty, ""));
                Assert.True(InstrumentPresetService.TryLoadPreset(instrument, presetFile, out string state, out string error), error);
                Assert.Equal(Convert.ToBase64String(componentState), state);
                string exported = Path.Combine(temp, "exported.vstpreset");
                Assert.True(InstrumentPresetService.TrySavePreset(instrument, state, exported, out error), error);
                var read = VstPreset.Read(File.ReadAllBytes(exported));
                Assert.Equal(TestClassId, read.ClassId);
                Assert.Equal(componentState, read.ComponentState);
                // A preset made for another class is rejected.
                string foreign = Path.Combine(temp, "foreign.vstpreset");
                File.WriteAllBytes(foreign, VstPreset.Write(Guid.NewGuid(), componentState, ReadOnlySpan<byte>.Empty, ""));
                Assert.False(InstrumentPresetService.TryLoadPreset(instrument, foreign, out _, out error));
                Assert.Contains("different", error, StringComparison.OrdinalIgnoreCase);
            } finally {
                try { Directory.Delete(temp, true); } catch (Exception) { }
            }
        }

        [Fact]
        public void BuiltinAndSoundFontDoNotSupportPresetState() {
            var builtin = new UInstrument { Id = "builtin.x", Name = "Builtin", SourceType = InstrumentSourceType.Builtin };
            var sf2 = new UInstrument { Id = "sf2.x", Name = "SF2", SourceType = InstrumentSourceType.SoundFont, Path = "x.sf2" };
            Assert.False(InstrumentPresetService.SupportsState(builtin));
            Assert.False(InstrumentPresetService.SupportsState(sf2));
            Assert.False(InstrumentPresetService.TryLoadPreset(builtin, "none", out _, out _));
        }
    }
}
