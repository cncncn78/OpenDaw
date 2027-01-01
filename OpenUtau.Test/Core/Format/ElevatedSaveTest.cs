using System;
using System.IO;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Util;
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
        [Fact]
        public void AudioTempAndMidiExportReachProtectedFolder() {
            string? helper = Environment.GetEnvironmentVariable("OPENDAW_ELEVATED_SAVE_HELPER");
            if (string.IsNullOrWhiteSpace(helper) || !File.Exists(helper)) {
                return;
            }
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dir)) {
                return;
            }
            string id = Guid.NewGuid().ToString("N");
            string wavTarget = Path.Combine(dir, $"opendaw-elevated-export-{id}.wav");
            string midiTarget = Path.Combine(dir, $"opendaw-elevated-export-{id}.mid");
            Directory.CreateDirectory(PathManager.Inst.BackupsPath);
            string tempWav = Path.Combine(PathManager.Inst.BackupsPath, $".test-export-{id}.wav");
            try {
                // Same mechanism used by PlaybackManager WAV export: write temp, copy to target.
                File.WriteAllBytes(tempWav, new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45 });
                Assert.True(Ustx.CopyFileToTarget(tempWav, wavTarget), "elevated WAV copy failed");
                Assert.True(File.Exists(wavTarget));
                Assert.Equal(12, new FileInfo(wavTarget).Length);

                // MIDI export uses the same temp + elevated copy path.
                MidiWriter.Save(midiTarget, OpenUtau.Test.TestProject.Create());
                Assert.True(File.Exists(midiTarget));
                Assert.True(new FileInfo(midiTarget).Length > 10);
            } finally {
                try {
                    if (File.Exists(tempWav)) {
                        File.Delete(tempWav);
                    }
                } catch {
                }
            }
        }
    }
}
