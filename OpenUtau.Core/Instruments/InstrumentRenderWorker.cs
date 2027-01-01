using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using Serilog;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Request written by the main process for one out-of-process instrument render.
    /// </summary>
    public sealed class InstrumentRenderRequest {
        public string Project { get; set; } = string.Empty;
        public int TrackNo { get; set; }
        public int Position { get; set; }
        public string PartName { get; set; } = string.Empty;
        public string PcmPath { get; set; } = string.Empty;
        public string ResponsePath { get; set; } = string.Empty;
        /// <summary>When non-null, render these note-group chunk indices instead of the whole part.</summary>
        public int[]? ChunkIndices { get; set; }
        /// <summary>Output PCM paths, parallel to ChunkIndices.</summary>
        public string[]? ChunkPcmPaths { get; set; }
    }

    public sealed class InstrumentChunkResponse {
        public int Index { get; set; }
        public int Channels { get; set; } = 1;
        public double OffsetMs { get; set; }
        public double DurationMs { get; set; }
        public string PcmPath { get; set; } = string.Empty;
    }

    public sealed class InstrumentRenderResponse {
        public bool Ok { get; set; }
        public string Error { get; set; } = string.Empty;
        public int Channels { get; set; } = 1;
        public double OffsetMs { get; set; }
        public double DurationMs { get; set; }
        public List<InstrumentChunkResponse>? Chunks { get; set; }
    }

    /// <summary>
    /// Worker entry point: runs in a separate OpenDaw.exe process (`--instrument-worker`)
    /// so a crashing VST3/VST2/SF2 instrument only kills the worker, never the editor.
    /// It never starts Avalonia, the audio engine, the effect scan or the single-instance
    /// guard; it loads one project snapshot, renders one part and writes a small response
    /// plus raw float32 PCM, then exits.
    /// </summary>
    public static class InstrumentRenderWorker {
        public static void Run(string requestPath) {
            var request = new InstrumentRenderRequest();
            string responsePath = string.Empty;
            try {
                request = JsonSerializer.Deserialize<InstrumentRenderRequest>(File.ReadAllText(requestPath, Encoding.UTF8))
                    ?? throw new InvalidOperationException("empty worker request");
                responsePath = request.ResponsePath;
                string text = File.ReadAllText(request.Project, Encoding.UTF8);
                var project = Yaml.DefaultDeserializer.Deserialize<UProject>(text)
                    ?? throw new InvalidOperationException("could not load project snapshot");
                project.AfterLoad();
                project.ValidateFull();
                if (request.TrackNo < 0 || request.TrackNo >= project.tracks.Count) {
                    throw new InvalidOperationException("track not found in snapshot");
                }
                var track = project.tracks[request.TrackNo];
                var candidates = project.parts.OfType<UVoicePart>()
                    .Where(p => p.trackNo == request.TrackNo && p.position == request.Position)
                    .ToList();
                if (candidates.Count == 0) {
                    throw new InvalidOperationException("part not found in snapshot");
                }
                var part = candidates.FirstOrDefault(p => string.Equals(p.name, request.PartName, StringComparison.Ordinal))
                    ?? candidates[0];
                if (!InstrumentRenderer.TryRenderPart(project, track, part, out var audio)) {
                    WriteResponse(responsePath, new InstrumentRenderResponse { Ok = false, Error = "renderer returned false" });
                    return;
                }
                var bytes = new byte[audio.Pcm.Length * sizeof(float)];
                Buffer.BlockCopy(audio.Pcm, 0, bytes, 0, bytes.Length);
                File.WriteAllBytes(request.PcmPath, bytes);
                WriteResponse(responsePath, new InstrumentRenderResponse {
                    Ok = true,
                    Channels = audio.Channels,
                    OffsetMs = audio.OffsetMs,
                    DurationMs = audio.DurationMs,
                });
            } catch (Exception e) {
                try {
                    if (!string.IsNullOrEmpty(responsePath) || !string.IsNullOrEmpty(request.ResponsePath)) {
                        WriteResponse(string.IsNullOrEmpty(responsePath) ? request.ResponsePath : responsePath,
                            new InstrumentRenderResponse { Ok = false, Error = e.ToString() });
                    }
                } catch {
                }
            }
        }

        /// <summary>
        /// Persistent worker mode used by one render pass: loads the snapshot once and
        /// renders every request sent as a JSON line on stdin. Reusing the worker (and
        /// the loaded project) avoids paying process startup + snapshot YAML parse for
        /// every instrument part, which dominated render latency on heavy projects.
        /// If a native crash kills the worker, the main process marks only that part
        /// failed and starts a fresh worker for the following parts.
        /// </summary>
        public static void RunServer(string snapshotPath, int parentPid = 0) {
            // Watch the parent editor process: if it exits without closing our stdin
            // pipe cleanly (crash/forced close), the daemon must not linger as an
            // orphan OpenDaw.exe process.
            if (parentPid > 0) {
                var watcher = new Thread(() => {
                    while (true) {
                        Thread.Sleep(1000);
                        try {
                            using var parent = System.Diagnostics.Process.GetProcessById(parentPid);
                            if (parent.HasExited) {
                                break;
                            }
                        } catch {
                            break;
                        }
                    }
                    Environment.Exit(0);
                });
                watcher.IsBackground = true;
                watcher.Start();
            }
            // Long-lived worker daemon: the project snapshot is (re)loaded only when a
            // request points at a different snapshot file, and VST3 host instances are
            // cached across requests/passes (see Vst3InstrumentRenderer.HostCacheEnabled).
            Vst3InstrumentRenderer.HostCacheEnabled = true;
            string? currentPath = null;
            UProject? project = null;
            string? line;
            while ((line = Console.In.ReadLine()) != null) {
                if (string.IsNullOrWhiteSpace(line)) {
                    continue;
                }
                InstrumentRenderRequest? request = null;
                string responsePath = string.Empty;
                try {
                    request = JsonSerializer.Deserialize<InstrumentRenderRequest>(line);
                    if (request == null) {
                        throw new InvalidOperationException("empty worker request");
                    }
                    responsePath = request.ResponsePath;
                    if (!string.Equals(currentPath, request.Project, StringComparison.Ordinal) || project == null) {
                        string text = File.ReadAllText(request.Project, Encoding.UTF8);
                        var loaded = Yaml.DefaultDeserializer.Deserialize<UProject>(text)
                            ?? throw new InvalidOperationException("could not load project snapshot");
                        loaded.AfterLoad();
                        loaded.ValidateFull();
                        project = loaded;
                        currentPath = request.Project;
                    }
                    RenderOne(project, request);
                } catch (Exception e) {
                    try {
                        string rp = !string.IsNullOrEmpty(responsePath) ? responsePath : (request?.ResponsePath ?? string.Empty);
                        WriteResponse(rp, new InstrumentRenderResponse { Ok = false, Error = e.ToString() });
                    } catch {
                    }
                }
                try {
                    Console.Out.WriteLine("done");
                    Console.Out.Flush();
                } catch {
                    break;
                }
            }
        }

        private static void RenderOne(UProject project, InstrumentRenderRequest request) {
            if (request.TrackNo < 0 || request.TrackNo >= project.tracks.Count) {
                throw new InvalidOperationException("track not found in snapshot");
            }
            var track = project.tracks[request.TrackNo];
            var candidates = project.parts.OfType<UVoicePart>()
                .Where(p => p.trackNo == request.TrackNo && p.position == request.Position)
                .ToList();
            if (candidates.Count == 0) {
                throw new InvalidOperationException("part not found in snapshot");
            }
            var part = candidates.FirstOrDefault(p => string.Equals(p.name, request.PartName, StringComparison.Ordinal))
                ?? candidates[0];
            if (request.ChunkIndices != null) {
                if (!InstrumentRenderer.TryRenderChunks(project, track, part, request.ChunkIndices, out var audios)
                    || audios.Count != request.ChunkIndices.Length) {
                    WriteResponse(request.ResponsePath, new InstrumentRenderResponse { Ok = false, Error = "chunk renderer returned false" });
                    return;
                }
                var chunkResponses = new List<InstrumentChunkResponse>();
                for (int i = 0; i < audios.Count; ++i) {
                    string pcmPath = request.ChunkPcmPaths != null && i < request.ChunkPcmPaths.Length
                        ? request.ChunkPcmPaths[i] : string.Empty;
                    if (string.IsNullOrEmpty(pcmPath)) {
                        throw new InvalidOperationException("missing chunk PCM path");
                    }
                    var chunk = audios[i];
                    var chunkBytes = new byte[chunk.Pcm.Length * sizeof(float)];
                    Buffer.BlockCopy(chunk.Pcm, 0, chunkBytes, 0, chunkBytes.Length);
                    File.WriteAllBytes(pcmPath, chunkBytes);
                    chunkResponses.Add(new InstrumentChunkResponse {
                        Index = request.ChunkIndices[i],
                        Channels = chunk.Channels,
                        OffsetMs = chunk.OffsetMs,
                        DurationMs = chunk.DurationMs,
                        PcmPath = pcmPath,
                    });
                }
                WriteResponse(request.ResponsePath, new InstrumentRenderResponse { Ok = true, Chunks = chunkResponses });
                return;
            }
            if (!InstrumentRenderer.TryRenderPart(project, track, part, out var audio)) {
                WriteResponse(request.ResponsePath, new InstrumentRenderResponse { Ok = false, Error = "renderer returned false" });
                return;
            }
            var bytes = new byte[audio.Pcm.Length * sizeof(float)];
            Buffer.BlockCopy(audio.Pcm, 0, bytes, 0, bytes.Length);
            File.WriteAllBytes(request.PcmPath, bytes);
            WriteResponse(request.ResponsePath, new InstrumentRenderResponse {
                Ok = true,
                Channels = audio.Channels,
                OffsetMs = audio.OffsetMs,
                DurationMs = audio.DurationMs,
            });
        }

        private static void WriteResponse(string path, InstrumentRenderResponse response) {
            if (string.IsNullOrEmpty(path)) {
                return;
            }
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) {
                Directory.CreateDirectory(dir);
            }
            // Write-then-move so the main process never reads a half-written response.
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(response), Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
        }
    }

    /// <summary>
    /// Main-process side of instrument rendering isolation. Each instrument part is
    /// rendered in a fresh worker process (same executable, `--instrument-worker`),
    /// so a native crash in a VST3/VST2/SF2 plug-in cannot take down the editor:
    /// the worker exits without a response and the part is marked failed, while the
    /// rest of the project keeps playing/exporting. If the worker executable is not
    /// available (for example unit tests using a different host executable), the
    /// caller falls back to in-process rendering.
    /// </summary>
    public sealed class InstrumentRenderSession : IDisposable {
        private static int workerRenderCount;
        public static int WorkerRenderCount => Volatile.Read(ref workerRenderCount);
        /// <summary>PID of the shared worker daemon (0 when not running); diagnostics/tests.</summary>
        public static int WorkerProcessId {
            get {
                try {
                    var p = workerProcess;
                    return p != null && !p.HasExited ? p.Id : 0;
                } catch {
                    return 0;
                }
            }
        }

        private readonly string workerExe;
        private readonly string snapshotPath;
        private readonly string workDir;
        // One worker daemon is shared by every render session in this process so
        // plugin instances (VST3 host cache) and the loaded snapshot survive across
        // playback/export passes instead of being recreated for every pass.
        private static Process? workerProcess;
        private static StreamWriter? workerInput;
        private static Task? workerOutTask;
        private static Task? workerErrTask;
        private static string? workerExePath;
        private bool disposed;

        /// <summary>Set OPENDAW_INSTRUMENT_WORKER to a build of OpenDaw.exe to test isolation.</summary>
        public static string? ResolveWorkerExecutable() {
            if (Environment.GetEnvironmentVariable("OPENDAW_DISABLE_INSTRUMENT_ISOLATION") == "1") {
                return null;
            }
            string? overridePath = Environment.GetEnvironmentVariable("OPENDAW_INSTRUMENT_WORKER");
            if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) {
                return overridePath;
            }
            string processPath = Environment.ProcessPath ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(processPath);
            if (name.Equals("OpenDaw", StringComparison.OrdinalIgnoreCase) && File.Exists(processPath)) {
                return processPath;
            }
            string local = Path.Combine(AppContext.BaseDirectory, "OpenDaw.exe");
            if (File.Exists(local)) {
                return local;
            }
            return null;
        }

        public static bool IsAvailable => ResolveWorkerExecutable() != null;

        private InstrumentRenderSession(string workerExe, string workDir, string snapshotPath) {
            this.workerExe = workerExe;
            this.workDir = workDir;
            this.snapshotPath = snapshotPath;
        }

        /// <summary>
        /// Creates a render session for one render pass. Returns null when no worker
        /// executable is available or the snapshot cannot be written (caller then
        /// uses the legacy in-process renderer).
        /// </summary>
        public static InstrumentRenderSession? TryCreate(UProject project) {
            string? exe = ResolveWorkerExecutable();
            if (exe == null) {
                return null;
            }
            string workDir = Path.Combine(PathManager.Inst.CachePath, "instrument-worker");
            try {
                Directory.CreateDirectory(workDir);
                string id = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
                string snapshot = Path.Combine(workDir, $"project-{id}.odpx");
                project.BeforeSave();
                string text = Yaml.DefaultSerializer.Serialize(project);
                project.AfterSave();
                File.WriteAllText(snapshot, text, Encoding.UTF8);
                return new InstrumentRenderSession(exe, workDir, snapshot);
            } catch (Exception e) {
                Log.Warning(e, "Could not create isolated instrument render session; using in-process renderer");
                return null;
            }
        }

        /// <summary>
        /// Renders one part in a fresh worker process. Never throws: a crash, timeout
        /// or non-zero exit simply returns false so the caller can mark the part failed.
        /// </summary>
        public bool TryRender(int trackNo, UVoicePart part, out InstrumentPartAudio audio) {
            audio = new InstrumentPartAudio();
            if (disposed) {
                return false;
            }
            string id = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
            string requestPath = Path.Combine(workDir, $"request-{id}.json");
            string responsePath = Path.Combine(workDir, $"response-{id}.json");
            string pcmPath = Path.Combine(workDir, $"pcm-{id}.f32");
            try {
                var request = new InstrumentRenderRequest {
                    Project = snapshotPath,
                    TrackNo = trackNo,
                    Position = part.position,
                    PartName = part.name ?? string.Empty,
                    PcmPath = pcmPath,
                    ResponsePath = responsePath,
                };
                Interlocked.Increment(ref workerRenderCount);
                if (!EnsureWorker()) {
                    Log.Warning("Instrument worker did not start for track {Track}.", trackNo);
                    return false;
                }
                try {
                    workerInput!.WriteLine(JsonSerializer.Serialize(request));
                    workerInput.Flush();
                } catch (Exception e) {
                    Log.Warning(e, "Instrument worker input failed for track {Track}; marking part failed.", trackNo);
                    StopWorker();
                    return false;
                }
                // Drain native VST stdout/stderr so the child never blocks on a full pipe.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!File.Exists(responsePath)) {
                    if (workerProcess == null || workerProcess.HasExited) {
                        break;
                    }
                    if (sw.ElapsedMilliseconds >= 180000) {
                        Log.Warning("Instrument worker timed out for track {Track}; marking part failed.", trackNo);
                        StopWorker();
                        return false;
                    }
                    Thread.Sleep(10);
                }
                if (!File.Exists(responsePath)) {
                    int code = -1;
                    try { code = workerProcess?.ExitCode ?? -1; } catch { }
                    StopWorker();
                    Log.Warning("Instrument worker exited without a response for track {Track} (exit {Code}); the plug-in may have crashed. Main process keeps running.",
                        trackNo, code);
                    return false;
                }
                var response = JsonSerializer.Deserialize<InstrumentRenderResponse>(File.ReadAllText(responsePath, Encoding.UTF8));
                if (response == null || !response.Ok) {
                    Log.Warning("Instrument worker failed for track {Track}: {Error}", trackNo, response?.Error ?? "unknown error");
                    return false;
                }
                if (!File.Exists(pcmPath)) {
                    return false;
                }
                byte[] bytes = File.ReadAllBytes(pcmPath);
                if (bytes.Length % sizeof(float) != 0) {
                    return false;
                }
                var pcm = new float[bytes.Length / sizeof(float)];
                Buffer.BlockCopy(bytes, 0, pcm, 0, bytes.Length);
                audio = new InstrumentPartAudio {
                    Pcm = pcm,
                    Channels = Math.Max(1, response.Channels),
                    OffsetMs = response.OffsetMs,
                    DurationMs = response.DurationMs,
                };
                return true;
            } catch (Exception e) {
                Log.Warning(e, "Instrument worker render failed for track {Track}; marking part failed.", trackNo);
                return false;
            } finally {
                foreach (var path in new[] { requestPath, responsePath, pcmPath }) {
                    try {
                        if (File.Exists(path)) {
                            File.Delete(path);
                        }
                    } catch {
                    }
                }
            }
        }

        /// <summary>
        /// Renders missing note-group chunks of one part through the persistent
        /// worker. The worker re-splits the snapshot with the same deterministic
        /// rules and uses one VST3 plug-in instance for all requested chunks.
        /// Never throws: a worker crash/timeout returns false for the whole part.
        /// </summary>
        public bool TryRenderChunks(int trackNo, UVoicePart part, IReadOnlyList<int> chunkIndices, out List<InstrumentPartAudio> audios) {
            audios = new List<InstrumentPartAudio>();
            if (disposed) {
                return false;
            }
            if (chunkIndices == null || chunkIndices.Count == 0) {
                return true;
            }
            string id = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
            string responsePath = Path.Combine(workDir, $"chunk-response-{id}.json");
            var pcmPaths = chunkIndices.Select((_, i) => Path.Combine(workDir, $"chunk-pcm-{id}-{i}.f32")).ToArray();
            try {
                var request = new InstrumentRenderRequest {
                    Project = snapshotPath,
                    TrackNo = trackNo,
                    Position = part.position,
                    PartName = part.name ?? string.Empty,
                    ResponsePath = responsePath,
                    ChunkIndices = chunkIndices.ToArray(),
                    ChunkPcmPaths = pcmPaths,
                };
                Interlocked.Increment(ref workerRenderCount);
                if (!EnsureWorker()) {
                    Log.Warning("Instrument worker did not start for chunk render on track {Track}.", trackNo);
                    return false;
                }
                try {
                    workerInput!.WriteLine(JsonSerializer.Serialize(request));
                    workerInput.Flush();
                } catch (Exception e) {
                    Log.Warning(e, "Instrument worker input failed for chunk render on track {Track}; marking part failed.", trackNo);
                    StopWorker();
                    return false;
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!File.Exists(responsePath)) {
                    if (workerProcess == null || workerProcess.HasExited) {
                        break;
                    }
                    if (sw.ElapsedMilliseconds >= 180000) {
                        Log.Warning("Instrument worker timed out for chunk render on track {Track}; marking part failed.", trackNo);
                        StopWorker();
                        return false;
                    }
                    Thread.Sleep(10);
                }
                if (!File.Exists(responsePath)) {
                    int code = -1;
                    try { code = workerProcess?.ExitCode ?? -1; } catch { }
                    StopWorker();
                    Log.Warning("Instrument worker exited without a chunk response for track {Track} (exit {Code}); the plug-in may have crashed. Main process keeps running.",
                        trackNo, code);
                    return false;
                }
                var response = JsonSerializer.Deserialize<InstrumentRenderResponse>(File.ReadAllText(responsePath, Encoding.UTF8));
                if (response == null || !response.Ok || response.Chunks == null) {
                    Log.Warning("Instrument worker failed for chunk render on track {Track}: {Error}", trackNo, response?.Error ?? "unknown error");
                    return false;
                }
                var byIndex = response.Chunks.ToDictionary(c => c.Index);
                foreach (int index in chunkIndices) {
                    if (!byIndex.TryGetValue(index, out var chunk) || string.IsNullOrEmpty(chunk.PcmPath) || !File.Exists(chunk.PcmPath)) {
                        return false;
                    }
                    byte[] bytes = File.ReadAllBytes(chunk.PcmPath);
                    if (bytes.Length % sizeof(float) != 0) {
                        return false;
                    }
                    var pcm = new float[bytes.Length / sizeof(float)];
                    Buffer.BlockCopy(bytes, 0, pcm, 0, bytes.Length);
                    audios.Add(new InstrumentPartAudio {
                        Pcm = pcm,
                        Channels = Math.Max(1, chunk.Channels),
                        OffsetMs = chunk.OffsetMs,
                        DurationMs = chunk.DurationMs,
                    });
                }
                return audios.Count == chunkIndices.Count;
            } catch (Exception e) {
                Log.Warning(e, "Instrument worker chunk render failed for track {Track}; marking part failed.", trackNo);
                audios.Clear();
                return false;
            } finally {
                foreach (var path in pcmPaths.Append(responsePath)) {
                    try {
                        if (File.Exists(path)) {
                            File.Delete(path);
                        }
                    } catch {
                    }
                }
            }
        }

        private bool EnsureWorker() {
            if (workerProcess != null && !workerProcess.HasExited
                && string.Equals(workerExePath, workerExe, StringComparison.OrdinalIgnoreCase)) {
                return workerInput != null;
            }
            StopWorker();
            try {
                var psi = new ProcessStartInfo {
                    FileName = workerExe,
                    Arguments = $"--instrument-worker-server \"{snapshotPath}\" {Environment.ProcessId}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(workerExe) ?? AppContext.BaseDirectory,
                };
                workerProcess = Process.Start(psi);
                if (workerProcess == null) {
                    return false;
                }
                workerInput = workerProcess.StandardInput;
                workerInput.AutoFlush = true;
                workerOutTask = workerProcess.StandardOutput.ReadToEndAsync();
                workerErrTask = workerProcess.StandardError.ReadToEndAsync();
                workerExePath = workerExe;
                return true;
            } catch (Exception e) {
                Log.Warning(e, "Could not start instrument worker server; parts in this pass will be marked failed.");
                StopWorker();
                return false;
            }
        }

        private static void StopWorker() {
            try {
                workerInput?.Close();
            } catch {
            }
            workerInput = null;
            var process = workerProcess;
            workerProcess = null;
            if (process != null) {
                try {
                    if (!process.HasExited) {
                        if (!process.WaitForExit(1000)) {
                            process.Kill(entireProcessTree: true);
                        }
                    }
                } catch {
                }
                try {
                    process.Dispose();
                } catch {
                }
            }
            try {
                Task.WhenAll(workerOutTask ?? Task.CompletedTask, workerErrTask ?? Task.CompletedTask).Wait(1000);
            } catch {
            }
            workerOutTask = null;
            workerErrTask = null;
            workerExePath = null;
        }

        public void Dispose() {
            if (disposed) {
                return;
            }
            disposed = true;
            // The daemon intentionally survives this session (it is reused by the next
            // render pass); only the per-pass snapshot file is removed.
            try {
                if (File.Exists(snapshotPath)) {
                    File.Delete(snapshotPath);
                }
            } catch {
            }
        }
    }
}
