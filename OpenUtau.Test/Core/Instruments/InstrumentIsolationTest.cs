using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Render;
using OpenUtau.Core.SignalChain;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Test.Core.Instruments {
    /// <summary>
    /// Out-of-process instrument rendering: parts are rendered in a separate
    /// OpenDaw.exe worker, a worker crash is reported as a failed part instead of
    /// killing the host, and RenderMixdown consumes the worker's PCM. Runs when a
    /// Debug/Release OpenDaw.exe is present and can act as the worker; otherwise
    /// the product falls back to the legacy in-process path.
    /// </summary>
    public class InstrumentIsolationTest {
        static string? FindWorker() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null) {
                foreach (var cfg in new[] { "Debug", "Release" }) {
                    var p = Path.Combine(dir.FullName, "src", "OpenUtau", "bin", cfg, "net10.0-windows", "OpenDaw.exe");
                    if (File.Exists(p)) {
                        return p;
                    }
                }
                dir = dir.Parent;
            }
            return null;
        }

        static (UProject project, UVoicePart part) BuildSynthProject() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            track.InstrumentFlags = "g0 B10";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Lead" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            project.parts.Add(part);
            project.ValidateFull();
            return (project, part);
        }

        static void WithWorkerEnv(string worker, Action action) {
            string? old = Environment.GetEnvironmentVariable("OPENDAW_INSTRUMENT_WORKER");
            string? oldDisable = Environment.GetEnvironmentVariable("OPENDAW_DISABLE_INSTRUMENT_ISOLATION");
            try {
                Environment.SetEnvironmentVariable("OPENDAW_DISABLE_INSTRUMENT_ISOLATION", null);
                Environment.SetEnvironmentVariable("OPENDAW_INSTRUMENT_WORKER", worker);
                action();
            } finally {
                Environment.SetEnvironmentVariable("OPENDAW_INSTRUMENT_WORKER", old);
                Environment.SetEnvironmentVariable("OPENDAW_DISABLE_INSTRUMENT_ISOLATION", oldDisable);
            }
        }

        [Fact]
        public void WorkerRendersInstrumentPartInSeparateProcess() {
            string? worker = FindWorker();
            if (worker == null) {
                return;
            }
            WithWorkerEnv(worker, () => {
                var (project, part) = BuildSynthProject();
                int before = InstrumentRenderSession.WorkerRenderCount;
                using var session = InstrumentRenderSession.TryCreate(project);
                Assert.NotNull(session);
                Assert.True(session!.TryRender(2, part, out var audio), "worker render failed");
                Assert.NotEmpty(audio.Pcm);
                Assert.True(audio.Pcm.Any(s => Math.Abs(s) > 0.001f), "worker rendered silence");
                Assert.True(audio.DurationMs > 100);
                Assert.True(InstrumentRenderSession.WorkerRenderCount > before, "worker process was not used");
            });
        }

        [Fact]
        public void WorkerDaemonIsReusedAcrossRenderSessions() {
            string? worker = FindWorker();
            if (worker == null) {
                return;
            }
            WithWorkerEnv(worker, () => {
                var (project1, part1) = BuildSynthProject();
                using (var s1 = InstrumentRenderSession.TryCreate(project1)) {
                    Assert.NotNull(s1);
                    Assert.True(s1!.TryRender(2, part1, out _), "first worker render failed");
                }
                int pid1 = InstrumentRenderSession.WorkerProcessId;
                Assert.True(pid1 > 0, "worker daemon not running");
                // A second render pass/session (new snapshot after an edit) must reuse
                // the same daemon process instead of spawning a new worker.
                var (project2, part2) = BuildSynthProject();
                part2.notes.First().tone = 62;
                project2.ValidateFull();
                using (var s2 = InstrumentRenderSession.TryCreate(project2)) {
                    Assert.NotNull(s2);
                    Assert.True(s2!.TryRender(2, part2, out var audio), "second worker render failed");
                    Assert.NotEmpty(audio.Pcm);
                }
                Assert.Equal(pid1, InstrumentRenderSession.WorkerProcessId);
            });
        }

        [Fact]
        public void CrashingWorkerDoesNotThrowAndNextRenderStillWorks() {
            string? worker = FindWorker();
            if (worker == null) {
                return;
            }
            string where = Path.Combine(Environment.SystemDirectory, "where.exe");
            if (!File.Exists(where)) {
                return;
            }
            var (project, part) = BuildSynthProject();
            // where.exe exits immediately without a response = simulated worker crash.
            WithWorkerEnv(where, () => {
                using var session = InstrumentRenderSession.TryCreate(project);
                Assert.NotNull(session);
                Assert.False(session!.TryRender(2, part, out var audio));
                Assert.Empty(audio.Pcm);
            });
            // The host test process is still alive and a real worker succeeds again.
            WithWorkerEnv(worker, () => {
                using var session = InstrumentRenderSession.TryCreate(project);
                Assert.NotNull(session);
                Assert.True(session!.TryRender(2, part, out var audio));
                Assert.NotEmpty(audio.Pcm);
            });
        }

        [Fact]
        public void RenderMixdownUsesWorkerAndPublishesPcm() {
            string? worker = FindWorker();
            if (worker == null) {
                return;
            }
            WithWorkerEnv(worker, () => {
                InstrumentRenderCache.Clear();
                var (project, part) = BuildSynthProject();
                int before = InstrumentRenderSession.WorkerRenderCount;
                var engine = new RenderEngine(project);
                var planner = new MixPlanner();
                var cts = new CancellationTokenSource();
                var result = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
                ulong hash = InstrumentRenderCache.ComputeHash(project, project.tracks[2], part);
                Assert.True(planner.TryGetPhrasePcm(part, hash, out var placement), "worker PCM was not published to MixPlanner");
                Assert.True(placement.pcm.Length > 0);
                Assert.True(InstrumentRenderSession.WorkerRenderCount > before, "RenderMixdown did not use the isolated worker");
                var buffer = new float[8192];
                result.Item1.Mix(0, buffer, 0, buffer.Length);
                Assert.True(buffer.Any(x => Math.Abs(x) > 0.0001f), "mix from worker PCM is silent");
            });
        }
    }
}
