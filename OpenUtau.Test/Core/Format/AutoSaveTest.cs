using System;
using System.IO;
using OpenUtau.Core.Util;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Core.Format {
    /// <summary>
    /// AutoSave must report success/failure so DocManager can fall back to the
    /// app's Backups folder when the project folder is not writable (e.g. Windows
    /// Security Controlled folder access blocks Desktop/Documents).
    /// </summary>
    public class AutoSaveTest {
        [Fact]
        public void AutoSaveReportsSuccessAndFailure() {
            var dir = Path.Combine(Path.GetTempPath(), "opendaw-autosave-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var project = OpenUtau.Test.TestProject.Create();
                var good = Path.Combine(dir, "song-autosave.odpx");
                Assert.True(UstxFormat.AutoSave(good, project));
                Assert.True(File.Exists(good));

                // A directory cannot be overwritten as a file: forces the failure
                // path without depending on OS permissions of the machine.
                var blocked = Path.Combine(dir, "blocked.odpx");
                Directory.CreateDirectory(blocked);
                Assert.False(UstxFormat.AutoSave(blocked, project));
            } finally {
                Preferences.Default.RecoveryPath = string.Empty;
                Preferences.Save();
                try {
                    Directory.Delete(dir, true);
                } catch {
                    // Best-effort cleanup of the temp folder.
                }
            }
        }
    }
}
