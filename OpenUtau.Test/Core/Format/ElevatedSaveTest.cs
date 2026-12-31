using System;
using System.IO;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using Xunit;

namespace OpenUtau.Test.Core.Format {
    /// <summary>
    /// Saving into a folder the low-integrity/sandboxed process cannot write
    /// (e.g. the user's C: Downloads/Documents) falls back to an elevated helper
    /// copy. Runs only when OPENDAW_ELEVATED_SAVE_HELPER points at a build of
    /// OpenDaw.exe (the manual integration check), because it needs Windows UAC.
    /// </summary>
    public class ElevatedSaveTest {
        [Fact]
        public void SaveToProtectedFolderUsesElevatedHelper() {
            string? helper = Environment.GetEnvironmentVariable("OPENDAW_ELEVATED_SAVE_HELPER");
            if (string.IsNullOrWhiteSpace(helper) || !File.Exists(helper)) {
                return;
            }
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dir)) {
                return;
            }
            string target = Path.Combine(dir, $"opendaw-elevated-test-{Guid.NewGuid():N}.odpx");
            var project = OpenUtau.Test.TestProject.Create();
            try {
                Assert.True(Ustx.Save(target, project), "expected the elevated helper save to succeed");
                Assert.True(File.Exists(target), "target file was not written by the elevated helper");
                Assert.Equal(target, project.FilePath);
                Assert.True(project.Saved);
            } finally {
                try {
                    if (File.Exists(target)) {
                        File.Delete(target);
                    }
                } catch {
                    // Low-integrity test process may not be able to delete the elevated file;
                    // the manual check cleans it with an elevated command afterwards.
                }
            }
        }
    }
}
