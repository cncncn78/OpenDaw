using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using OpenUtau.Core;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Format;
using OpenUtau.Core.Util;
using Xunit;

namespace OpenUtau.Test.Core.USTx {
    public class EntityIdTest : IDisposable {
        public void Dispose() => DocManager.Inst.CommandSink = null;

        static ProjectDoc SampleProject() {
            var tracks = ImmutableArray.Create(
                TrackDoc.CreateDefault(ProjectDoc.Empty, 0, "Lead"),
                TrackDoc.CreateDefault(ProjectDoc.Empty, 1, "Harmony"));
            tracks = tracks.SetItem(0, tracks[0] with { Id = Guid.NewGuid() });
            tracks = tracks.SetItem(1, tracks[1] with { Id = Guid.NewGuid() });
            var leadPart = new VoicePartDoc(
                Id: Guid.NewGuid(),
                Name: "LeadPart",
                Comment: string.Empty,
                TrackNo: 0,
                Position: 0,
                Duration: 960,
                Notes: ImmutableArray.Create(
                    NoteDoc.CreateDefault(60, 0, 240),
                    NoteDoc.CreateDefault(62, 240, 240)));
            var harmonyPart = new VoicePartDoc(
                Id: Guid.NewGuid(),
                Name: "HarmonyPart",
                Comment: string.Empty,
                TrackNo: 1,
                Position: 480,
                Duration: 960,
                Notes: ImmutableArray.Create(NoteDoc.CreateDefault(64, 0, 240)));
            return ProjectDoc.Empty with {
                Id = Guid.NewGuid(),
                Tracks = tracks,
                Parts = ImmutableArray.Create<PartDoc>(leadPart, harmonyPart),
            };
        }

        static ProjectDoc RoundTrip(ProjectDoc project, string path) {
            Udx.Save(path, project);
            return Udx.Load(path);
        }

        static IEnumerable<Guid> NoteIds(ProjectDoc project) {
            return project.Parts.OfType<VoicePartDoc>().SelectMany(p => p.Notes).Select(n => n.Id);
        }

        [Fact]
        public void NewEntitiesGetDistinctNonEmptyUuids() {
            var project = SampleProject();

            Assert.NotEqual(Guid.Empty, project.Id);
            Assert.Equal(2, project.Tracks.Select(t => t.Id).Where(id => id != Guid.Empty).Distinct().Count());
            Assert.Equal(2, project.Parts.Select(p => p.Id).Where(id => id != Guid.Empty).Distinct().Count());
            var noteIds = NoteIds(project).ToList();
            Assert.Equal(3, noteIds.Where(id => id != Guid.Empty).Distinct().Count());
        }

        [Fact]
        public void IdsSurviveSaveAndLoad() {
            string dir = Path.Combine(Path.GetTempPath(), "OpenUtauEntityIdTest", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string path = Path.Combine(dir, "project.dnx");
                var project = SampleProject();
                var trackIds = project.Tracks.Select(t => t.Id).ToList();
                var partIds = project.Parts.Select(p => p.Id).ToList();
                var noteIds = NoteIds(project).ToList();

                var loaded = RoundTrip(project, path);

                Assert.Equal(project.Id, loaded.Id);
                Assert.Equal(trackIds, loaded.Tracks.Select(t => t.Id));
                Assert.Equal(partIds, loaded.Parts.Select(p => p.Id));
                Assert.Equal(noteIds, NoteIds(loaded));
            } finally {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        [Fact]
        public void MissingIdsGetUuidsOnLoadAndPersistOnSave() {
            string dir = Path.Combine(Path.GetTempPath(), "OpenUtauEntityIdTest", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "project.dnx");
            var original = SampleProject();
            Udx.Save(path, original);

            string prefsPath = PathManager.Inst.PrefsFilePath;
            byte[]? prefsBefore = File.Exists(prefsPath) ? File.ReadAllBytes(prefsPath) : null;
            string recoveryBefore = Preferences.Default.RecoveryPath;
            bool recoveredBefore = DocManager.Inst.Recovered;
            try {
                var loaded = Formats.ReadProject(new[] { path })!;
                Assert.NotEqual(Guid.Empty, loaded.Id);
                Assert.Equal(2, loaded.Tracks.Select(t => t.Id).Where(id => id != Guid.Empty).Distinct().Count());
                Assert.Equal(2, loaded.Parts.Select(p => p.Id).Where(id => id != Guid.Empty).Distinct().Count());
                var loadedNoteIds = NoteIds(loaded).ToList();
                Assert.Equal(3, loadedNoteIds.Where(id => id != Guid.Empty).Distinct().Count());

                Udx.Save(path, loaded);

                var reopened = Formats.ReadProject(new[] { path })!;
                Assert.Equal(loaded.Id, reopened.Id);
                Assert.Equal(loaded.Tracks.Select(t => t.Id), reopened.Tracks.Select(t => t.Id));
                Assert.Equal(loaded.Parts.Select(p => p.Id), reopened.Parts.Select(p => p.Id));
                Assert.Equal(loadedNoteIds, NoteIds(reopened));
            } finally {
                Preferences.Default.RecoveryPath = recoveryBefore;
                DocManager.Inst.Recovered = recoveredBefore;
                if (prefsBefore != null) {
                    File.WriteAllBytes(prefsPath, prefsBefore);
                } else if (File.Exists(prefsPath)) {
                    File.Delete(prefsPath);
                }
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        [Fact]
        public void DuplicateIdsAreResolvedOnNormalizeKeepingTheFirst() {
            var project = SampleProject();
            var duplicateTrack = project.Tracks[0].Id;
            var duplicatePart = project.Parts[0].Id;
            var duplicateNote = ((VoicePartDoc)project.Parts[0]).Notes[0].Id;
            var tracks = project.Tracks.SetItem(1, project.Tracks[1] with { Id = duplicateTrack });
            var harmony = (VoicePartDoc)project.Parts[1];
            var notes = harmony.Notes.SetItem(0, harmony.Notes[0] with { Id = duplicateNote });
            var parts = project.Parts.SetItem(1, harmony with { Id = duplicatePart, Notes = notes });
            var loaded = ProjectDocNormalizer.Normalize(project with { Tracks = tracks, Parts = parts });

            Assert.Equal(project.Tracks[0].Id, loaded.Tracks[0].Id);
            Assert.NotEqual(loaded.Tracks[0].Id, loaded.Tracks[1].Id);
            Assert.Equal(project.Parts[0].Id, loaded.Parts[0].Id);
            Assert.NotEqual(loaded.Parts[0].Id, loaded.Parts[1].Id);
            var loadedNotes = NoteIds(loaded).ToList();
            Assert.Equal(duplicateNote, loadedNotes[0]);
            Assert.Equal(3, loadedNotes.Distinct().Count());
        }

        [Fact]
        public void ImportingTheSameProjectTwiceKeepsAllIdsUnique() {
            var target = SampleProject();
            var originalTrackIds = target.Tracks.Select(t => t.Id).ToList();
            var originalPartIds = target.Parts.Select(p => p.Id).ToList();
            var source = SampleProject();
            var first = ProjectDocNormalizer.Normalize(source);
            var second = ProjectDocNormalizer.Normalize(source);
            var imported = ImportTracksForTest(target, new[] { first, second }, importTempo: false);

            Assert.Equal(originalTrackIds, imported.Tracks.Take(2).Select(t => t.Id));
            Assert.Equal(originalPartIds, imported.Parts.Take(2).Select(p => p.Id));
            Assert.Equal(6, imported.Tracks.Select(t => t.Id).Distinct().Count());
            Assert.Equal(6, imported.Parts.Select(p => p.Id).Distinct().Count());
            var noteIds = NoteIds(imported).ToList();
            Assert.Equal(9, noteIds.Distinct().Count());
        }

        static ProjectDoc ImportTracksForTest(ProjectDoc project, ProjectDoc[] loadedProjects, bool importTempo) {
            var tracks = project.Tracks.ToBuilder();
            var parts = project.Parts.ToBuilder();
            foreach (var loaded in loadedProjects) {
                int trackCount = tracks.Count;
                foreach (var track in loaded.Tracks) {
                    tracks.Add(track with { TrackNo = tracks.Count });
                }
                foreach (var part in loaded.Parts) {
                    parts.Add(part with { TrackNo = part.TrackNo + trackCount });
                }
            }
            var next = project with { Tracks = tracks.ToImmutable(), Parts = parts.ToImmutable() };
            if (importTempo) next = next with { TimeAxis = loadedProjects[0].TimeAxis };
            return ProjectDocNormalizer.Normalize(next);
        }

        [Fact]
        public void AddCommandsDeduplicateAndUndoPreservesOriginalIds() {
            var project = SampleProject();
            var duplicateTrack = project.Tracks[0] with { Id = project.Tracks[0].Id, TrackNo = 2 };
            var addTrack = new AddTrackCommand(duplicateTrack, 2);
            var afterAddTrack = addTrack.Reduce(project);
            Assert.NotEqual(project.Tracks[0].Id, addTrack.TrackId);

            var leadPart = (VoicePartDoc)project.Parts[0];
            var existingNote = leadPart.Notes[0];
            var duplicatePart = new VoicePartDoc(
                Id: project.Parts[0].Id,
                Name: "Copy",
                Comment: string.Empty,
                TrackNo: 0,
                Position: 1920,
                Duration: 480,
                Notes: ImmutableArray.Create(
                    NoteDoc.CreateDefault(65, 0, 240) with { Id = existingNote.Id }));
            var addPart = new AddPartCommand(duplicatePart);
            var afterAddPart = addPart.Reduce(afterAddTrack);
            Assert.NotEqual(project.Parts[0].Id, addPart.PartId);
            var addedPart = Assert.IsType<VoicePartDoc>(afterAddPart.Parts.First(p => p.Id == addPart.PartId));
            Assert.NotEqual(existingNote.Id, addedPart.Notes[0].Id);

            // Cross-part note deduplication in AddNoteCommand (plus undo/redo preserving ID).
            var part1 = (VoicePartDoc)afterAddPart.Parts[1];
            var dupNoteCrossPart = NoteDoc.CreateDefault(67, 480, 240) with { Id = existingNote.Id };
            var addNote = new AddNoteCommand(part1.Id, dupNoteCrossPart);
            var afterAddNote = addNote.Reduce(afterAddPart);
            Assert.NotEqual(existingNote.Id, addNote.TargetNoteIds[0]);
            var assignedId = addNote.TargetNoteIds[0];
            var undone = addNote.Reduce(afterAddPart);
            Assert.Equal(assignedId, addNote.TargetNoteIds[0]);

            // Undo of removals keeps original ids intact.
            var trackId = project.Tracks[1].Id;
            var removeTrack = new RemoveTrackCommand(trackId);
            var afterRemoveTrack = removeTrack.Reduce(afterAddNote);
            Assert.DoesNotContain(trackId, afterRemoveTrack.Tracks.Select(t => t.Id));

            var noteId = existingNote.Id;
            var removeNote = new RemoveNoteCommand(leadPart.Id, noteId);
            var afterRemoveNote = removeNote.Reduce(afterRemoveTrack);
            Assert.DoesNotContain(noteId, NoteIds(afterRemoveNote));
        }

        [Fact]
        public void TemplateRegenerateIdsReplacesAllIds() {
            var project = SampleProject();
            var oldProjectId = project.Id;
            var oldTrackIds = project.Tracks.Select(t => t.Id).ToHashSet();
            var oldPartIds = project.Parts.Select(p => p.Id).ToHashSet();
            var oldNoteIds = NoteIds(project).ToHashSet();

            var regenerated = ProjectDocNormalizer.RegenerateIds(project);

            Assert.NotEqual(oldProjectId, regenerated.Id);
            Assert.All(regenerated.Tracks, t => Assert.DoesNotContain(t.Id, oldTrackIds));
            Assert.All(regenerated.Parts, p => Assert.DoesNotContain(p.Id, oldPartIds));
            Assert.All(NoteIds(regenerated), id => Assert.DoesNotContain(id, oldNoteIds));
        }

        [Fact]
        public void LoadTemplateRegeneratesIdsBeforeLoadNotification() {
            string dir = Path.Combine(Path.GetTempPath(), "OpenUtauTemplateIdTest", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "template.dnx");
            var template = SampleProject();
            Udx.Save(path, template);

            LoadProjectNotification? received = null;
            DocManager.Inst.CommandSink = cmd => {
                if (cmd is LoadProjectNotification n) {
                    received = n;
                }
            };
            try {
                Formats.LoadTemplate(path);

                Assert.NotNull(received);
                var loaded = received!.project;
                Assert.False(loaded.Saved);
                Assert.Equal(string.Empty, loaded.FilePath);
                Assert.NotEqual(template.Id, loaded.Id);
                Assert.All(loaded.Tracks, t => Assert.DoesNotContain(t.Id, template.Tracks.Select(x => x.Id)));
                Assert.All(loaded.Parts, p => Assert.DoesNotContain(p.Id, template.Parts.Select(x => x.Id)));
                var templateNoteIds = NoteIds(template).ToHashSet();
                Assert.All(NoteIds(loaded), id => Assert.DoesNotContain(id, templateNoteIds));
            } finally {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }
    }
}
