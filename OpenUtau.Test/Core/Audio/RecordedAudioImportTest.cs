using System;
using System.IO;
using NAudio.Wave;
using OpenUtau.Core.Recording;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    /// <summary>Recording output maps to a new Audio track + UWavePart at the record start tick.</summary>
    public class RecordedAudioImportTest {
        static string MakeWav(string dir, double seconds = 0.25) {
            string file = Path.Combine(dir, "recording-test.wav");
            using var writer = new WaveFileWriter(file, new WaveFormat(44100, 16, 2));
            int frames = (int)(44100 * seconds);
            var pcm = new byte[frames * 4];
            for (int i = 0; i < frames; ++i) {
                short v = (short)(Math.Sin(i * 0.05) * 8000);
                pcm[i * 4] = (byte)(v & 0xFF);
                pcm[i * 4 + 1] = (byte)((v >> 8) & 0xFF);
                pcm[i * 4 + 2] = (byte)(v & 0xFF);
                pcm[i * 4 + 3] = (byte)((v >> 8) & 0xFF);
            }
            writer.Write(pcm, 0, pcm.Length);
            return file;
        }

        [Fact]
        public void RecordedWavBecomesAudioTrackAndWavePartAtStartTick() {
            string temp = Path.Combine(Path.GetTempPath(), "opendaw-rec-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try {
                string wav = MakeWav(temp);
                var project = OpenUtau.Test.TestProject.Create();
                int beforeTracks = project.tracks.Count;
                var (track, part) = RecordedAudioImporter.Prepare(project, wav, 960);
                Assert.Equal(beforeTracks, track.TrackNo);
                Assert.Equal(UTrackType.Audio, track.TrackType);
                Assert.Equal("Green", track.TrackColor);
                Assert.StartsWith("Recording", track.TrackName);
                Assert.Equal(track.TrackNo, part.trackNo);
                Assert.Equal(960, part.position);
                Assert.Equal(wav, part.FilePath);
                Assert.True(part.fileDurationMs > 200 && part.fileDurationMs < 300, $"duration={part.fileDurationMs}");
                Assert.True(part.Peaks != null);
                part.Peaks.Wait(5000);
                Assert.NotNull(part.Samples);
                Assert.True(part.Samples.Length > 0);
                Assert.True(part.End > part.position);
            } finally {
                try { Directory.Delete(temp, true); } catch (Exception) { }
            }
        }
    }
}
