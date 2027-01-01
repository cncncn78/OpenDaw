using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Test.Core.Instruments {
    public class InstrumentXSupportTest {
        private static byte[] SyntheticState(string database = "", double bpm = 120, bool ara = true) {
            var content = new JsonObject {
                ["version"] = 204,
                ["time"] = new JsonObject {
                    ["meter"] = new JsonArray(new JsonObject { ["index"] = 0, ["numerator"] = 4, ["denominator"] = 4 }),
                    ["tempo"] = new JsonArray(new JsonObject { ["position"] = 0, ["bpm"] = bpm }),
                    ["startTimeSeconds"] = 0.0,
                },
                ["tracks"] = new JsonArray(new JsonObject {
                    ["name"] = "Unnamed Track",
                    ["renderEnabled"] = false,
                    ["mainRef"] = new JsonObject {
                        ["database"] = new JsonObject { ["name"] = database, ["backendType"] = "", ["version"] = "-2" },
                        ["blickAbsoluteBegin"] = 0,
                        ["blickAbsoluteEnd"] = -1,
                    },
                    ["mainGroup"] = new JsonObject { ["notes"] = new JsonArray() },
                }),
                ["renderConfig"] = new JsonObject { ["sampleRate"] = 48000 },
            };
            var outer = new JsonObject {
                ["projectPath"] = "",
                ["projectContent"] = content.ToJsonString(),
                ["sessionConfiguration"] = new JsonObject { ["channelLayout"] = 536870929 },
                ["araBridgeEnabled"] = ara,
            };
            byte[] json = Encoding.UTF8.GetBytes(outer.ToJsonString());
            byte[] suffix = Encoding.UTF8.GetBytes("JUCEPrivateData\0\0\0Bypass\0");
            byte[] result = new byte[json.Length + suffix.Length];
            Buffer.BlockCopy(json, 0, result, 0, json.Length);
            Buffer.BlockCopy(suffix, 0, result, json.Length, suffix.Length);
            return result;
        }

        private static UProject ProjectWithTempo() {
            var project = OpenUtau.Test.TestProject.Create();
            project.tempos.Clear();
            project.tempos.Add(new UTempo(0, 90));
            project.tempos.Add(new UTempo(1920, 140));
            project.timeSignatures.Clear();
            project.timeSignatures.Add(new UTimeSignature(0, 3, 4));
            project.timeSignatures.Add(new UTimeSignature(4, 4, 4));
            return project;
        }

        private static (string db, JsonObject content, bool ara) ReadPatched(byte[] patched) {
            string text = Encoding.UTF8.GetString(patched);
            int end = text.IndexOf("JUCEPrivateData", StringComparison.Ordinal);
            var outer = JsonNode.Parse(text.Substring(0, end))!.AsObject();
            var content = JsonNode.Parse(outer["projectContent"]!.GetValue<string>())!.AsObject();
            var track = content["tracks"]![0]!.AsObject();
            return (track["mainRef"]!["database"]!["name"]!.GetValue<string>(), content, outer["araBridgeEnabled"]!.GetValue<bool>());
        }

        [Fact]
        public void PatchStateWritesExpansionTempoMeterSampleRateAndKeepsSuffix() {
            var project = ProjectWithTempo();
            var track = project.tracks[0];
            track.InstrumentPreset = "Orchestral Flute 1";
            byte[] state = SyntheticState();
            Assert.True(InstrumentXSupport.TryPatchState(state, project, track, 44100, out byte[] patched));
            var (db, content, ara) = ReadPatched(patched);
            Assert.Equal("Orchestral Flute 1", db);
            Assert.False(ara);
            Assert.Contains("JUCEPrivateData", Encoding.UTF8.GetString(patched));
            Assert.True(content["tracks"]![0]!["renderEnabled"]!.GetValue<bool>());
            var tempo = content["time"]!["tempo"]!.AsArray();
            Assert.Equal(2, tempo.Count);
            Assert.Equal(90.0, tempo[0]!["bpm"]!.GetValue<double>());
            Assert.Equal(1920.0 * 705600000.0 / 480.0, tempo[1]!["position"]!.GetValue<double>(), 3);
            Assert.Equal(140.0, tempo[1]!["bpm"]!.GetValue<double>());
            var meter = content["time"]!["meter"]!.AsArray();
            Assert.Equal(3, meter[0]!["numerator"]!.GetValue<int>());
            Assert.Equal(4, meter[1]!["index"]!.GetValue<int>());
            Assert.Equal(44100, content["renderConfig"]!["sampleRate"]!.GetValue<int>());
            Assert.True(content["tracks"]![0]!["mainRef"]!["blickAbsoluteEnd"]!.GetValue<long>() > 0);
        }

        [Fact]
        public void PatchStateUsesDefaultExpansionWhenTrackPresetIsEmpty() {
            var project = ProjectWithTempo();
            var track = project.tracks[0];
            track.InstrumentPreset = string.Empty;
            byte[] state = SyntheticState();
            Assert.True(InstrumentXSupport.TryPatchState(state, project, track, 44100, out byte[] patched));
            var (db, _, _) = ReadPatched(patched);
            var installed = InstrumentXSupport.ListInstalledExpansions();
            string expected = installed.Count > 0 ? InstrumentXSupport.DefaultExpansion(installed) : string.Empty;
            Assert.Equal(expected, db);
        }

        [Fact]
        public void PatchStateRejectsUnrelatedBinaryState() {
            var project = ProjectWithTempo();
            var track = project.tracks[0];
            byte[] state = Encoding.UTF8.GetBytes("not an ix state");
            Assert.False(InstrumentXSupport.TryPatchState(state, project, track, 44100, out _));
        }

        [Fact]
        public void DetectsInstrumentXByPathOrName() {
            Assert.True(InstrumentXSupport.IsInstrumentX(new UInstrument { Name = "Instrument X Plugin", Path = @"C:\Program Files\Common Files\VST3\Instrument X Plugin.vst3" }));
            Assert.False(InstrumentXSupport.IsInstrumentX(new UInstrument { Name = "Dexed", Path = @"C:\VST3\Dexed.vst3" }));
        }

        [Fact]
        public void ListsInstalledExpansionsAndPicksAViolinDefaultWhenPresent() {
            var expansions = InstrumentXSupport.ListInstalledExpansions();
            if (expansions.Count == 0) {
                return; // Instrument X is not installed on this machine.
            }
            Assert.Contains(expansions, e => e.Equals("Orchestral Violin 1", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Orchestral Violin 1", InstrumentXSupport.DefaultExpansion(expansions));
            Assert.Equal(expansions.Count, expansions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
    }
}
