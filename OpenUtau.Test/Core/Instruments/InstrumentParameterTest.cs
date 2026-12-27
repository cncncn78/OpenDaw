using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Instrument parameters (VST3/VST2 native values): content hash invalidation,
    /// project round-trip, instrument-change clearing and undo.
    /// </summary>
    public class InstrumentParameterTest {
        static (UProject project, UTrack track) BuildProject() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            return (project, track);
        }

        [Fact]
        public void ParametersArePartOfTheRenderHash() {
            var (project, track) = BuildProject();
            ulong empty = InstrumentRenderCache.ComputeHash(project, track, new UVoicePart { trackNo = 2 });
            var part = new UVoicePart { trackNo = 2 };
            ulong baseline = InstrumentRenderCache.ComputeHash(project, track, part);

            track.InstrumentParams["0"] = 0.25;
            ulong one = InstrumentRenderCache.ComputeHash(project, track, part);
            Assert.NotEqual(baseline, one);

            track.InstrumentParams["1"] = 0.75;
            ulong two = InstrumentRenderCache.ComputeHash(project, track, part);
            Assert.NotEqual(one, two);

            // Same values -> same hash; ordering of the dictionary must not matter.
            track.InstrumentParams = new Dictionary<string, double> { ["1"] = 0.75, ["0"] = 0.25 };
            Assert.Equal(two, InstrumentRenderCache.ComputeHash(project, track, part));
        }

        [Fact]
        public void ParametersSurviveProjectSaveAndLoad() {
            var dir = Path.Combine(Path.GetTempPath(), "opendaw-params-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var (project, track) = BuildProject();
                track.InstrumentParams = new Dictionary<string, double> { ["0"] = 0.125, ["7"] = 0.875 };
                var path = Path.Combine(dir, "params.odpx");
                Assert.True(UstxFormat.Save(path, project));
                var loaded = UstxFormat.Load(path);
                var loadedTrack = loaded.tracks[2];
                Assert.Equal(0.125, loadedTrack.InstrumentParams["0"], 6);
                Assert.Equal(0.875, loadedTrack.InstrumentParams["7"], 6);
            } finally {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void ChangingInstrumentClearsParametersAndUndoRestoresThem() {
            var (project, track) = BuildProject();
            track.InstrumentParams = new Dictionary<string, double> { ["0"] = 0.5 };
            var cmd = new TrackChangeInstrumentCommand(project, track, "builtin.crystal-bell");
            cmd.Execute();
            Assert.Equal("builtin.crystal-bell", track.InstrumentId);
            Assert.Empty(track.InstrumentParams);
            cmd.Unexecute();
            Assert.Equal("builtin.nova-saw", track.InstrumentId);
            Assert.Equal(0.5, track.InstrumentParams["0"], 6);
        }

        [Fact]
        public void ParameterEditIsUndoableAndReplacesTheDictionary() {
            var (project, track) = BuildProject();
            track.InstrumentParams = new Dictionary<string, double> { ["0"] = 0.5 };
            var cmd = new TrackChangeInstrumentParamsCommand(project, track, new Dictionary<string, double> { ["0"] = 0.25, ["3"] = 0.75 });
            cmd.Execute();
            Assert.Equal(0.25, track.InstrumentParams["0"], 6);
            Assert.Equal(0.75, track.InstrumentParams["3"], 6);
            cmd.Unexecute();
            Assert.Single(track.InstrumentParams);
            Assert.Equal(0.5, track.InstrumentParams["0"], 6);
        }

        [Fact]
        public void BuiltinProbeReportsFlagsInsteadOfPluginParameters() {
            var (_, track) = BuildProject();
            var instrument = InstrumentManager.Inst.GetOrDefault(track.InstrumentId);
            var snapshot = InstrumentParameterService.Describe(instrument);
            Assert.False(snapshot.SupportsNativeParameters);
            Assert.Empty(snapshot.Parameters);
            Assert.Contains("Flags", snapshot.Status);
        }
    }
}
