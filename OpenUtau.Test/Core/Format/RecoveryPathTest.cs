using OpenUtau.Core.Format;
using Xunit;

namespace OpenUtau.Core.Format {
    /// <summary>
    /// Regression for save failures like
    /// "C:\...\vocal-autosave.odpx access denied": opening a crash backup used to
    /// load it as a normal project, leaving Project.FilePath pointing at the
    /// autosave file; the next Save then wrote back to "*-autosave.odpx" instead of
    /// the real project (or asking for a path when the original is gone).
    /// </summary>
    public class RecoveryPathTest {
        const string Dir = @"C:\Users\Lenovo\Desktop\南京夜无电波讯号 【洛天依原创 告别作】";

        [Fact]
        public void AutosaveAndBackupNamesAreRecoveryFiles() {
            Assert.True(Formats.IsRecoveryFile($@"{Dir}\vocal-autosave.odpx"));
            Assert.True(Formats.IsRecoveryFile($@"{Dir}\vocal-backup.odpx"));
            Assert.True(Formats.IsRecoveryFile($@"{Dir}\vocal-AUTOSAVE.ODP"));
            Assert.True(Formats.IsRecoveryFile($@"{Dir}\vocal-autosave.ustx"));
            Assert.True(Formats.IsRecoveryFile($@"{Dir}\vocal-backup.ustx"));
        }

        [Fact]
        public void NormalProjectsAndOtherFilesAreNotRecoveryFiles() {
            Assert.False(Formats.IsRecoveryFile($@"{Dir}\vocal.odpx"));
            Assert.False(Formats.IsRecoveryFile($@"{Dir}\vocal.ustx"));
            Assert.False(Formats.IsRecoveryFile($@"{Dir}\vocal.ust"));
            Assert.False(Formats.IsRecoveryFile($@"{Dir}\vocal-autosave.ust"));
            Assert.False(Formats.IsRecoveryFile(null));
            Assert.False(Formats.IsRecoveryFile(string.Empty));
        }

        [Fact]
        public void RecoveryMapsBackToTheOriginalProjectPath() {
            Assert.Equal($@"{Dir}\vocal.odpx", Formats.RecoveryOriginalPath($@"{Dir}\vocal-autosave.odpx"));
            Assert.Equal($@"{Dir}\vocal.odpx", Formats.RecoveryOriginalPath($@"{Dir}\vocal-backup.odpx"));
            Assert.Equal($@"{Dir}\vocal.ustx", Formats.RecoveryOriginalPath($@"{Dir}\vocal-autosave.ustx"));
            Assert.Equal($@"{Dir}\vocal.ustx", Formats.RecoveryOriginalPath($@"{Dir}\vocal-backup.ustx"));
            // Non-recovery paths are unchanged.
            Assert.Equal($@"{Dir}\vocal.odpx", Formats.RecoveryOriginalPath($@"{Dir}\vocal.odpx"));
        }
    }
}
