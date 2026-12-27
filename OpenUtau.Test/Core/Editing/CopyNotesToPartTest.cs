using System;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Test.Core.Editing {
    /// <summary>
    /// "Copy notes to part": right-click a part, copy all its notes into another
    /// part. Source part/notes stay, target notes stay, copies are deep clones and
    /// one undo removes them and restores the target duration.
    /// </summary>
    public class CopyNotesToPartTest {
        static (UProject project, UVoicePart source, UVoicePart target) Build() {
            var project = OpenUtau.Test.TestProject.Create();
            var source = new UVoicePart { trackNo = 0, position = 0, Duration = 1920, name = "Source" };
            var target = new UVoicePart { trackNo = 1, position = 960, Duration = 960, name = "Target" };
            var a = project.CreateNote(60, 0, 480);
            a.lyric = "ni";
            a.tuning = 15;
            a.pitch = new UPitch { snapFirst = false };
            a.pitch.AddPoint(new PitchPoint(20, 30));
            a.vibrato.length = 100;
            a.vibrato.depth = 35;
            var b = project.CreateNote(64, 1200, 480);
            b.lyric = "hao";
            b.tuning = -10;
            source.notes.Add(a);
            source.notes.Add(b);
            var existing = project.CreateNote(72, 0, 240);
            existing.lyric = "keep";
            target.notes.Add(existing);
            project.parts.Add(source);
            project.parts.Add(target);
            project.ValidateFull();
            return (project, source, target);
        }

        [Fact]
        public void CopiesAllNotesDeeplyAndKeepsSourceAndTargetNotes() {
            var (project, source, target) = Build();
            int sourceCount = source.notes.Count;
            int oldDur = target.Duration;
            var cmd = new CopyNotesToPartCommand(project, source, target);
            Assert.Equal(sourceCount, cmd.Copies.Count);
            cmd.Execute();

            // Source part + notes are untouched.
            Assert.Equal(sourceCount, source.notes.Count);
            Assert.Contains(source.notes, n => n.lyric == "ni" && n.tone == 60);
            Assert.Contains(source.notes, n => n.lyric == "hao" && n.tone == 64);
            // Target keeps its existing note and gained one clone per source note.
            Assert.Equal(1 + sourceCount, target.notes.Count);
            Assert.Contains(target.notes, n => n.lyric == "keep" && n.tone == 72);
            var copiedNi = target.notes.Single(n => n.lyric == "ni");
            var copiedHao = target.notes.Single(n => n.lyric == "hao");
            Assert.Equal(0, copiedNi.position);
            Assert.Equal(480, copiedNi.duration);
            Assert.Equal(60, copiedNi.tone);
            Assert.Equal(15, copiedNi.tuning);
            Assert.Equal(35, copiedNi.vibrato.depth);
            Assert.Single(copiedNi.pitch.data);
            Assert.Equal(20, copiedNi.pitch.data[0].X);
            Assert.Equal(30, copiedNi.pitch.data[0].Y);
            Assert.Equal(1200, copiedHao.position);
            Assert.Equal(480, copiedHao.duration);
            // Copies are independent objects (not shared references).
            Assert.DoesNotContain(source.notes, n => ReferenceEquals(n, copiedNi));
            copiedNi.pitch.data[0].Y = 99;
            copiedNi.vibrato.depth = 1;
            copiedNi.tuning = 99;
            Assert.Equal(30, source.notes.Single(n => n.lyric == "ni").pitch.data[0].Y);
            Assert.Equal(35, source.notes.Single(n => n.lyric == "ni").vibrato.depth);
            Assert.Equal(15, source.notes.Single(n => n.lyric == "ni").tuning);
            // Target grows to fit the copied notes (the last copied note ends at 1680).
            int expectedDur = Math.Max(oldDur, target.GetMinDurTickForNoteEdit(project, 1680));
            Assert.Equal(expectedDur, target.Duration);
            Assert.True(target.Duration > oldDur);
        }

        [Fact]
        public void UndoRemovesOnlyCopiesAndRestoresTargetDuration() {
            var (project, source, target) = Build();
            int oldDur = target.Duration;
            var cmd = new CopyNotesToPartCommand(project, source, target);
            cmd.Execute();
            Assert.Equal(3, target.notes.Count);
            Assert.True(target.Duration > oldDur);
            cmd.Unexecute();
            Assert.Single(target.notes);
            Assert.Equal("keep", target.notes.Single().lyric);
            Assert.Equal(oldDur, target.Duration);
            Assert.Equal(2, source.notes.Count);
            // Redo works with the same clones.
            cmd.Execute();
            Assert.Equal(3, target.notes.Count);
            Assert.True(target.Duration > oldDur);
        }

        [Fact]
        public void EmptySourceOrSamePartIsAStableNoOp() {
            var (project, source, target) = Build();
            int targetCount = target.notes.Count;
            int targetDur = target.Duration;
            var same = new CopyNotesToPartCommand(project, source, source);
            Assert.Empty(same.Copies);
            same.Execute();
            Assert.Equal(2, source.notes.Count);
            Assert.Equal(1920, source.Duration);
            same.Unexecute();
            Assert.Equal(2, source.notes.Count);

            var empty = new UVoicePart { trackNo = 2, position = 0, Duration = 960, name = "Empty" };
            project.parts.Add(empty);
            var fromEmpty = new CopyNotesToPartCommand(project, empty, target);
            Assert.Empty(fromEmpty.Copies);
            fromEmpty.Execute();
            Assert.Equal(targetCount, target.notes.Count);
            Assert.Equal(targetDur, target.Duration);
            fromEmpty.Unexecute();
            Assert.Equal(targetCount, target.notes.Count);
            Assert.Equal(targetDur, target.Duration);
        }

        [Fact]
        public void TargetThatIsAlreadyLongEnoughKeepsItsDuration() {
            var project = OpenUtau.Test.TestProject.Create();
            var source = new UVoicePart { trackNo = 0, position = 0, Duration = 960, name = "Source" };
            var target = new UVoicePart { trackNo = 1, position = 0, Duration = 19200, name = "Long target" };
            source.notes.Add(project.CreateNote(60, 0, 240));
            project.parts.Add(source);
            project.parts.Add(target);
            project.ValidateFull();
            var cmd = new CopyNotesToPartCommand(project, source, target);
            cmd.Execute();
            Assert.Equal(19200, target.Duration);
            Assert.Single(target.notes);
            cmd.Unexecute();
            Assert.Equal(19200, target.Duration);
            Assert.Empty(target.notes);
        }
    }
}
