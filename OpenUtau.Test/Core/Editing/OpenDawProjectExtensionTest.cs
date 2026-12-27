using System;
using System.IO;
using System.Linq;
using OpenUtau.Core.Format;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    public class OpenDawProjectExtensionTest {
        [Fact]
        public void ProjectsSaveAsPlainYamlInOdpFiles() {
            var dir = Path.Combine(Path.GetTempPath(), "opendaw-odp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var path = Path.Combine(dir, "song.odpx");
                var project = OpenUtau.Test.TestProject.Create();
                UstxFormat.Save(path, project);

                Assert.True(File.Exists(path));
                var text = File.ReadAllText(path);
                // The content is still the readable USTX YAML schema, not a binary container.
                Assert.Contains("ustx_version:", text);
                Assert.Contains("track_type:", text);
                Assert.False(File.ReadAllBytes(path).Take(2).SequenceEqual(new byte[] { 0x50, 0x4B }));

                // Format detection is content-based, so .odpx loads just like a project.
                Assert.Equal(ProjectFormats.Ustx, Formats.DetectProjectFormat(path));
                var loaded = UstxFormat.Load(path);
                Assert.Equal(path, loaded.FilePath);
                Assert.Equal(3, loaded.tracks.Count);

                // Legacy .ustx files remain readable (only the newly saved extension is .odpx).
                var legacy = Path.Combine(dir, "legacy.ustx");
                File.Copy(path, legacy);
                Assert.Equal(ProjectFormats.Ustx, Formats.DetectProjectFormat(legacy));
                Assert.NotNull(UstxFormat.Load(legacy));
            } finally {
                Directory.Delete(dir, true);
            }
        }
    }
}
