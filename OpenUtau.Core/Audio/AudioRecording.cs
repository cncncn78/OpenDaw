using System;
using System.IO;
using System.Linq;
using System.Threading;
using NAudio.Wave;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core.Recording {
    /// <summary>
    /// Records the default Windows audio input device to a 16-bit 44.1 kHz stereo WAV.
    /// The UI starts a recording, stops it, then imports the WAV onto a new Audio track
    /// with <see cref="RecordedAudioImporter"/>.
    /// </summary>
    public sealed class AudioRecorder : IDisposable {
        private readonly object gate = new object();
        private WaveInEvent? waveIn;
        private WaveFileWriter? writer;
        private readonly ManualResetEventSlim stopped = new ManualResetEventSlim(false);
        private bool disposed;

        public bool IsRecording { get; private set; }
        public string? FilePath { get; private set; }

        public static string DefaultDirectory => Path.Combine(PathManager.Inst.DataPath, "Recordings");

        public static int InputDeviceCount {
            get {
                try {
                    return OperatingSystem.IsWindows() ? WaveInEvent.DeviceCount : 0;
                } catch (Exception) {
                    return 0;
                }
            }
        }

        public static string InputDeviceName(int index) {
            try {
                return WaveInEvent.GetCapabilities(index).ProductName;
            } catch (Exception) {
                return string.Empty;
            }
        }

        /// <summary>Starts recording the default input device to a new WAV under the given directory.</summary>
        public bool Start(string? directory, out string error) {
            error = string.Empty;
            lock (gate) {
                if (disposed) {
                    error = "Recorder was disposed.";
                    return false;
                }
                if (IsRecording) {
                    error = "Already recording.";
                    return false;
                }
                try {
                    if (!OperatingSystem.IsWindows()) {
                        error = "Audio recording is enabled on Windows in this build.";
                        return false;
                    }
                    if (WaveInEvent.DeviceCount <= 0) {
                        error = "No audio input device was found. Connect/select a microphone or line-in and try again.";
                        return false;
                    }
                    string dir = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory!;
                    Directory.CreateDirectory(dir);
                    string baseName = $"recording-{DateTime.Now:yyyyMMdd-HHmmss}";
                    string path = Path.Combine(dir, baseName + ".wav");
                    int suffix = 1;
                    while (File.Exists(path)) {
                        path = Path.Combine(dir, $"{baseName}-{suffix++}.wav");
                    }
                    var input = new WaveInEvent {
                        DeviceNumber = 0,
                        WaveFormat = new WaveFormat(44100, 16, 2),
                        BufferMilliseconds = 100,
                        NumberOfBuffers = 3,
                    };
                    var waveWriter = new WaveFileWriter(path, input.WaveFormat);
                    input.DataAvailable += (_, e) => {
                        lock (gate) {
                            try {
                                if (writer != null && e.BytesRecorded > 0) {
                                    writer.Write(e.Buffer, 0, e.BytesRecorded);
                                }
                            } catch (Exception) {
                                // Capture errors are reported via the file size / error path; never throw on the audio thread.
                            }
                        }
                    };
                    input.RecordingStopped += (_, e) => {
                        lock (gate) {
                            try {
                                writer?.Flush();
                                writer?.Dispose();
                                writer = null;
                                input.Dispose();
                                waveIn = null;
                            } catch (Exception) {
                            }
                            IsRecording = false;
                            stopped.Set();
                        }
                    };
                    stopped.Reset();
                    waveIn = input;
                    writer = waveWriter;
                    FilePath = path;
                    IsRecording = true;
                    input.StartRecording();
                    return true;
                } catch (Exception e) {
                    error = "Could not start audio recording: " + e.Message;
                    try {
                        writer?.Dispose();
                    } catch (Exception) {
                    }
                    writer = null;
                    try {
                        waveIn?.Dispose();
                    } catch (Exception) {
                    }
                    waveIn = null;
                    IsRecording = false;
                    FilePath = null;
                    return false;
                }
            }
        }

        /// <summary>Stops recording and returns the finalized WAV path (or null when nothing was recorded).</summary>
        public string? Stop(out string error) {
            error = string.Empty;
            WaveInEvent? input;
            lock (gate) {
                if (!IsRecording || waveIn == null) {
                    return null;
                }
                input = waveIn;
            }
            try {
                input.StopRecording();
            } catch (Exception e) {
                error = "Could not stop audio recording: " + e.Message;
            }
            if (!stopped.Wait(TimeSpan.FromSeconds(5))) {
                lock (gate) {
                    try {
                        writer?.Flush();
                        writer?.Dispose();
                        writer = null;
                        waveIn?.Dispose();
                        waveIn = null;
                    } catch (Exception) {
                    }
                    IsRecording = false;
                }
                if (string.IsNullOrEmpty(error)) {
                    error = "Timed out while finalizing the recording.";
                }
            }
            string? path = FilePath;
            if (!string.IsNullOrEmpty(error) || path == null || !File.Exists(path) || new FileInfo(path).Length <= 44) {
                if (string.IsNullOrEmpty(error)) {
                    error = "No audio was captured. Check the input device and try again.";
                }
                return null;
            }
            return path;
        }

        public void Dispose() {
            lock (gate) {
                if (disposed) {
                    return;
                }
                disposed = true;
            }
            if (IsRecording) {
                try {
                    waveIn?.StopRecording();
                } catch (Exception) {
                }
                stopped.Wait(TimeSpan.FromSeconds(2));
            }
            lock (gate) {
                try {
                    writer?.Dispose();
                } catch (Exception) {
                }
                writer = null;
                try {
                    waveIn?.Dispose();
                } catch (Exception) {
                }
                waveIn = null;
                IsRecording = false;
            }
            stopped.Dispose();
        }
    }

    /// <summary>Builds a UTrack + UWavePart pair for a recorded WAV at the tick where recording started.</summary>
    public static class RecordedAudioImporter {
        public static (UTrack track, UWavePart part) Prepare(UProject project, string file, int startTick, string? trackName = null) {
            if (project == null) {
                throw new ArgumentNullException(nameof(project));
            }
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) {
                throw new FileNotFoundException("Recorded audio file not found.", file);
            }
            int trackNo = project.tracks.Count;
            var part = new UWavePart {
                FilePath = file,
                position = Math.Max(0, startTick),
                trackNo = trackNo,
            };
            part.Load(project);
            string baseName = string.IsNullOrWhiteSpace(trackName) ? "Recording" : trackName!.Trim();
            int number = project.tracks.Count(t => t.TrackType == UTrackType.Audio) + 1;
            string name = trackName != null ? baseName : $"{baseName} {number}";
            while (trackName == null && project.tracks.Any(t => string.Equals(t.TrackName, name, StringComparison.OrdinalIgnoreCase))) {
                number++;
                name = $"{baseName} {number}";
            }
            var track = new UTrack(project) {
                TrackName = name,
                TrackType = UTrackType.Audio,
                TrackColor = "Green",
                TrackNo = trackNo,
            };
            return (track, part);
        }
    }
}
