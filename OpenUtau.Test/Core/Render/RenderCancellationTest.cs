using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Render {
    /// <summary>
    /// Regression: starting a new playback/pre-render/export pass used to Dispose
    /// the previous CancellationTokenSource immediately. The superseded render
    /// task could still be running and read .Token, producing
    /// "The CancellationTokenSource has been disposed" during rendering.
    /// </summary>
    public class RenderCancellationTest {
        static UProject BuildProject() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Lead" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            project.parts.Add(part);
            project.ValidateFull();
            return project;
        }

        [Fact]
        public void SupersedingARenderKeepsThePreviousTokenSourceUsable() {
            var project = BuildProject();
            var engine = new RenderEngine(project);

            // Playback-style mixdown (non-waiting), immediately superseded.
            CancellationTokenSource cts = new CancellationTokenSource();
            engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: false, applyMixFx: false, new MixPlanner());
            var firstMixdown = cts;
            engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, new MixPlanner());
            Assert.True(firstMixdown.IsCancellationRequested);
            // Would throw ObjectDisposedException before the fix.
            Assert.True(firstMixdown.Token.IsCancellationRequested);

            // Pre-render superseded by another pre-render.
            engine.PreRenderProject(ref cts, new MixPlanner());
            var firstPreRender = cts;
            engine.PreRenderProject(ref cts, new MixPlanner());
            Assert.True(firstPreRender.IsCancellationRequested);
            Assert.True(firstPreRender.Token.IsCancellationRequested);

            // Let the background passes observe cancellation and finish cleanly.
            Thread.Sleep(600);
        }
    }
}
