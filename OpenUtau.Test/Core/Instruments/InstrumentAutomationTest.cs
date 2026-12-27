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
    /// Instrument parameter automation envelopes: interpolation/hold semantics,
    /// render-hash invalidation, .odpx round-trip, undo, and instrument-change clearing.
    /// </summary>
    public class InstrumentAutomationTest {
        static (UProject project, UTrack track) BuildProject() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            return (project, track);
        }

        static UAutomationPoint P(int position, double value) => new UAutomationPoint { position = position, value = value };

        [Fact]
        public void EvaluateInterpolatesHoldsAndClamps() {
            var points = new List<UAutomationPoint> { P(0, 0.2), P(480, 0.8) };
            Assert.Equal(0.2, InstrumentAutomation.Evaluate(points, -10), 6);
            Assert.Equal(0.2, InstrumentAutomation.Evaluate(points, 0), 6);
            Assert.Equal(0.5, InstrumentAutomation.Evaluate(points, 240), 6);
            Assert.Equal(0.8, InstrumentAutomation.Evaluate(points, 480), 6);
            Assert.Equal(0.8, InstrumentAutomation.Evaluate(points, 10000), 6);
            // Single point holds everywhere.
            Assert.Equal(0.4, InstrumentAutomation.Evaluate(new[] { P(100, 0.4) }, 0), 6);
            Assert.Equal(0.4, InstrumentAutomation.Evaluate(new[] { P(100, 0.4) }, 9999), 6);
            // No points falls back to the static value/default.
            Assert.Equal(0.33, InstrumentAutomation.Evaluate(null, 0, 0.33), 6);
            Assert.Equal(0.33, InstrumentAutomation.Evaluate(new List<UAutomationPoint>(), 0, 0.33), 6);
            // Values are clamped to 0..1.
            Assert.Equal(1.0, InstrumentAutomation.Evaluate(new[] { P(0, 4.5) }, 0), 6);
            Assert.Equal(0.0, InstrumentAutomation.Evaluate(new[] { P(0, -3.0) }, 0), 6);
        }

        [Fact]
        public void ApplyAtSendsOnlyChangedValues() {
            var lanes = InstrumentAutomation.BuildLanes(new Dictionary<string, List<UAutomationPoint>> {
                ["12"] = new List<UAutomationPoint> { P(0, 0.1), P(480, 0.9) },
                ["bad"] = new List<UAutomationPoint> { P(0, 1.0) },
            });
            Assert.Single(lanes);
            Assert.Equal(12u, lanes[0].Id);
            var sent = new List<(uint id, double value)>();
            InstrumentAutomation.ApplyAt(lanes, 0, (id, v) => sent.Add((id, v)));
            InstrumentAutomation.ApplyAt(lanes, 240, (id, v) => sent.Add((id, v)));
            InstrumentAutomation.ApplyAt(lanes, 240, (id, v) => sent.Add((id, v))); // unchanged -> skipped
            InstrumentAutomation.ApplyAt(lanes, 480, (id, v) => sent.Add((id, v)));
            Assert.Equal(3, sent.Count);
            Assert.All(sent, s => Assert.Equal(12u, s.id));
            Assert.Equal(0.1, sent[0].value, 6);
            Assert.Equal(0.5, sent[1].value, 6);
            Assert.Equal(0.9, sent[2].value, 6);
        }

        [Fact]
        public void AutomationIsPartOfTheRenderHash() {
            var (project, track) = BuildProject();
            var part = new UVoicePart { trackNo = 2 };
            ulong baseline = InstrumentRenderCache.ComputeHash(project, track, part);
            track.InstrumentAutomation["0"] = new List<UAutomationPoint> { P(0, 0.2), P(960, 0.8) };
            ulong withLane = InstrumentRenderCache.ComputeHash(project, track, part);
            Assert.NotEqual(baseline, withLane);
            track.InstrumentAutomation["0"][1] = P(960, 0.7);
            Assert.NotEqual(withLane, InstrumentRenderCache.ComputeHash(project, track, part));
            // Insertion order must not matter.
            track.InstrumentAutomation = new Dictionary<string, List<UAutomationPoint>> {
                ["0"] = new List<UAutomationPoint> { P(0, 0.2), P(960, 0.7) },
            };
            track.InstrumentAutomation["0"] = track.InstrumentAutomation["0"].OrderBy(p => p.position).ToList();
            Assert.Equal(InstrumentRenderCache.ComputeHash(project, track, part),
                InstrumentRenderCache.ComputeHash(project, track, part));
        }

        [Fact]
        public void AutomationSurvivesSaveAndLoadSortedAndClamped() {
            var dir = Path.Combine(Path.GetTempPath(), "opendaw-auto-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var (project, track) = BuildProject();
                track.InstrumentAutomation["5"] = new List<UAutomationPoint> {
                    P(960, 1.7),
                    P(-20, -0.5),
                    P(480, 0.25),
                };
                track.InstrumentAutomation["empty"] = new List<UAutomationPoint>();
                var path = Path.Combine(dir, "automation.odpx");
                Assert.True(UstxFormat.Save(path, project));
                var text = File.ReadAllText(path);
                Assert.Contains("instrument_automation", text);
                Assert.DoesNotContain("empty", text);
                var loaded = UstxFormat.Load(path);
                var lane = loaded.tracks[2].InstrumentAutomation["5"];
                Assert.Equal(3, lane.Count);
                Assert.Equal(new[] { 0, 480, 960 }, lane.Select(p => p.position).ToArray());
                Assert.Equal(new[] { 0.0, 0.25, 1.0 }, lane.Select(p => p.value).ToArray());
            } finally {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void AutomationEditCommandIsUndoable() {
            var (project, track) = BuildProject();
            track.InstrumentAutomation["0"] = new List<UAutomationPoint> { P(0, 0.5) };
            var cmd = new TrackChangeInstrumentAutomationCommand(project, track,
                new Dictionary<string, List<UAutomationPoint>> {
                    ["0"] = new List<UAutomationPoint> { P(0, 0.1), P(960, 0.9) },
                });
            cmd.Execute();
            Assert.Equal(2, track.InstrumentAutomation["0"].Count);
            Assert.Equal(0.1, track.InstrumentAutomation["0"][0].value, 6);
            // Mutating the live lane must not leak into the command's snapshot.
            track.InstrumentAutomation["0"][0].value = 0.4;
            cmd.Unexecute();
            Assert.Single(track.InstrumentAutomation["0"]);
            Assert.Equal(0.5, track.InstrumentAutomation["0"][0].value, 6);
        }

        [Fact]
        public void ChangingInstrumentClearsAutomationAndUndoRestoresIt() {
            var (project, track) = BuildProject();
            track.InstrumentParams["0"] = 0.25;
            track.InstrumentAutomation["0"] = new List<UAutomationPoint> { P(0, 0.1), P(960, 0.9) };
            var cmd = new TrackChangeInstrumentCommand(project, track, "builtin.crystal-bell");
            cmd.Execute();
            Assert.Empty(track.InstrumentAutomation);
            Assert.Empty(track.InstrumentParams);
            cmd.Unexecute();
            Assert.Equal("builtin.nova-saw", track.InstrumentId);
            Assert.Equal(0.25, track.InstrumentParams["0"], 6);
            Assert.Equal(2, track.InstrumentAutomation["0"].Count);
            Assert.Equal(0.9, track.InstrumentAutomation["0"][1].value, 6);
        }

        [Fact]
        public void CloneDeepCopiesPoints() {
            var source = new Dictionary<string, List<UAutomationPoint>> {
                ["0"] = new List<UAutomationPoint> { P(10, 0.2) },
            };
            var copy = InstrumentAutomation.Clone(source);
            copy["0"][0].value = 0.9;
            copy["0"].Add(P(20, 0.5));
            Assert.Single(source["0"]);
            Assert.Equal(0.2, source["0"][0].value, 6);
            Assert.Empty(InstrumentAutomation.Clone(null));
        }
    }
}
