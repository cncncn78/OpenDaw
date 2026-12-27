using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using OpenUtau.Core.Doc;

namespace OpenUtau.Core.Format {
    public enum ProjectFormats { Unknown, Udx, Midi };

    public static class Formats {
        const string dnxMatch = "format: dawnou";
        const string midiMatch = "MThd";

        public static ProjectFormats DetectProjectFormat(string file) {
            var lines = new List<string>();
            using (var reader = new StreamReader(file)) {
                for (int i = 0; i < 10 && !reader.EndOfStream; ++i) {
                    lines.Add(reader.ReadLine());
                }
            }
            string contents = string.Join("\n", lines);
            if (contents.Contains(dnxMatch)) {
                return ProjectFormats.Udx;
            } else if (contents.Contains(midiMatch)) {
                return ProjectFormats.Midi;
            } else {
                return ProjectFormats.Unknown;
            }
        }

        /// <summary>
        /// Read project from files to a new immutable ProjectDoc, used by LoadProject and ImportTracks.
        /// </summary>
        /// <param name="files">Names of the files to be loaded</param>
        public static ProjectDoc? ReadProject(string[] files){
            if (files.Length < 1) {
                return null;
            }
            ProjectFormats format = DetectProjectFormat(files[0]);
            return format switch {
                ProjectFormats.Udx => Udx.Load(files[0]),
                ProjectFormats.Midi => MidiWriter.LoadProject(files[0]),
                _ => throw new FileFormatException("Unknown file format"),
            };
        }

        /// <summary>
        /// Load project from files.
        /// </summary>
        /// <param name="files">Names of the files to be loaded</param>
        public static void LoadProject(string[] files) {
            ProjectDoc project = ReadProject(files);
            if (project != null) {
                DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            }
        }

        /// <summary>
        /// Load a template file as a new unsaved project, regenerating all entity UUIDs before
        /// publishing the load notification so snapshot stores never index template IDs.
        /// </summary>
        public static void LoadTemplate(string file) {
            ProjectDoc project = ReadProject(new[] { file });
            if (project != null) {
                DocManager.Inst.ExecuteCmd(new LoadProjectNotification(
                    ProjectDocNormalizer.RegenerateIds(project, filePath: string.Empty, saved: false)));
            }
        }


        /// <summary>
        /// Read multiple projects for importing tracks
        /// </summary>
        /// <param name="files">Names of the files to be loaded</param>
        /// <returns></returns>
        public static ProjectDoc[] ReadProjects(string[] files){
            if (files == null || files.Length < 1) {
                return new ProjectDoc[0];
            }
            return files
                .Select(file => ReadProject(new string[] { file }))
                .Where(p => p != null)
                .Cast<ProjectDoc>()
                .ToArray();
        }

        /// <summary>
        /// Load project from backup file.
        /// </summary>
        /// <param name="files">Names of the files to be loaded</param>
        public static void RecoveryProject(string[] files) {
            ProjectDoc project = ReadProject(files);
            if (project != null) {
                string originalPath = project.FilePath.Replace("-autosave.dnx", ".dnx").Replace("-backup.dnx", ".dnx");
                if (File.Exists(originalPath)) {
                    project = project with { FilePath = originalPath };
                } else {
                    project = project with { FilePath = string.Empty, Saved = false };
                }
                
                DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            }
        }

        /// <summary>
        /// Import tracks from files to the current existing editing project.
        /// </summary>
        /// <param name="project">The current existing editing project</param>
        /// <param name="loadedProjects">loaded project objects to be imported</param>
        /// <param name="importTempo">If set to true, the tempo of the imported project will be used</param>
        /// <exception cref="FileFormatException"></exception>
        public static void ImportTracks(ProjectDoc project, ProjectDoc[] loadedProjects, bool importTempo = true) {
            if (loadedProjects == null || loadedProjects.Length < 1) {
                return;
            }
            var tracks = project.Tracks.ToBuilder();
            var parts = project.Parts.ToBuilder();
            foreach (ProjectDoc loaded in loadedProjects) {
                int trackCount = tracks.Count;
                foreach (var track in loaded.Tracks) {
                    tracks.Add(track with { TrackNo = tracks.Count });
                }
                foreach (var part in loaded.Parts) {
                    parts.Add(part with { TrackNo = part.TrackNo + trackCount });
                }
            }
            var next = project with {
                Tracks = tracks.ToImmutable(),
                Parts = parts.ToImmutable(),
            };
            if (importTempo) {
                var loaded = loadedProjects[0];
                next = next with { TimeAxis = loaded.TimeAxis };
            }
            next = ProjectDocNormalizer.Normalize(next);
            DocManager.Inst.ExecuteCmd(new LoadProjectNotification(next));
        }

        /// <summary>
        /// Import tracks from files to the current existing editing project.
        /// </summary>
        /// <param name="project">The current existing editing project</param>
        /// <param name="files">Names of the files to be imported</param>
        /// <param name="importTempo">If set to true, the tempo of the imported project will be used</param>
        /// <exception cref="FileFormatException"></exception>
        public static void ImportTracks(ProjectDoc project, string[] files, bool importTempo = true) {
            if (files == null || files.Length < 1) {
                return;
            }
            ProjectDoc[] loadedProjects = files
                .Select(file => ReadProject(new string[] { file }))
                .Where(p => p != null)
                .Cast<ProjectDoc>()
                .ToArray();
            ImportTracks(project, loadedProjects, importTempo);
        }
    }
}
