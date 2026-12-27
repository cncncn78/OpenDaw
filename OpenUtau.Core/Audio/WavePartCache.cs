using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using OpenUtau.Core.Doc;
using OpenUtau.Core.Execution;
using OpenUtau.Core.Format;
using Serilog;

namespace OpenUtau.Core.Audio {
    public readonly record struct WavePartKey(
        string FilePath,
        int Skip,
        int Trim,
        int FadeIn,
        int FadeOut,
        double FileDurationMs) {
        public static WavePartKey FromPart(WavePartDoc part) =>
            new WavePartKey(part.FilePath, part.Skip, part.Trim, part.FadeIn, part.FadeOut, part.FileDurationMs);
    }

    public sealed class WavePartData {
        public Guid PartId { get; }
        public WavePartKey Key { get; }
        public int SampleRate { get; }
        public int Channels { get; }
        public ReadOnlyMemory<float> Samples { get; }
        public WavePeaks? Peaks { get; }
        public bool Missing { get; }

        public WavePartData(
                Guid partId,
                WavePartKey key,
                int sampleRate,
                int channels,
                ReadOnlyMemory<float> samples,
                WavePeaks? peaks,
                bool missing) {
            PartId = partId;
            Key = key;
            SampleRate = sampleRate;
            Channels = channels;
            Samples = samples;
            Peaks = peaks;
            Missing = missing;
        }
    }

    public static class WavePartLoader {
        public static (WavePartData Data, float[]? Samples) Load(
                Guid partId,
                string? filePath,
                WavePartKey key,
                CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(filePath)) {
                return (new WavePartData(partId, key, 0, 0, ReadOnlyMemory<float>.Empty, null, missing: true), null);
            }
            try {
                var stopwatch = Stopwatch.StartNew();
                var audio = Wave.LoadStereoSamples(filePath);
                ct.ThrowIfCancellationRequested();
                stopwatch.Stop();
                Log.Information($"Loaded {filePath} {stopwatch.Elapsed}");

                stopwatch.Restart();
                var peaks = new WavePeaks(audio.Samples, audio.Channels, audio.SampleRate);
                stopwatch.Stop();
                Log.Information($"Built peaks {filePath} {stopwatch.Elapsed}");
                return (new WavePartData(partId, key, audio.SampleRate, audio.Channels, audio.Samples, peaks, missing: false), audio.Samples);
            } catch (OperationCanceledException) {
                throw;
            } catch (Exception e) {
                Log.Error(e, $"Failed to load wave part {filePath}");
                return (new WavePartData(partId, key, 0, 0, ReadOnlyMemory<float>.Empty, null, missing: true), null);
            }
        }
    }

    /// <summary>
    /// Loads wave-part metadata and starts background sample/peak loading for the
    /// immutable project document. Returns the part with its computed duration.
    /// </summary>
    public static class WavePartRuntime {
        public static WavePartDoc Prepare(WavePartDoc part, ProjectDoc doc) {
            ArgumentNullException.ThrowIfNull(part);
            ArgumentNullException.ThrowIfNull(doc);
            string? filePath = part.FilePath;
            double fileDurationMs = part.FileDurationMs;
            bool missing = false;
            try {
                using var waveStream = Wave.OpenFile(filePath ?? string.Empty);
                fileDurationMs = waveStream.TotalTime.TotalMilliseconds;
            } catch (Exception e) {
                Log.Error(e, $"Failed to load wave part {filePath}");
                missing = true;
                if (fileDurationMs == 0) {
                    fileDurationMs = 10000;
                }
            }
            var updated = part with { FileDurationMs = fileDurationMs };
            double fileStartMs = doc.TimeAxis.TickPosToMsPos(updated.Position - updated.Skip);
            int fileEnd = doc.TimeAxis.MsPosToTickPos(fileStartMs + updated.FileDurationMs);
            int ticks = fileEnd - updated.Trim - updated.Position;
            updated = updated with { Duration = ticks > 0 ? ticks : doc.Resolution };
            var key = WavePartKey.FromPart(updated);
            var session = AppSession.Current;
            if (missing) {
                session.WaveParts.Publish(new WavePartData(
                    updated.Id, key, 0, 0, ReadOnlyMemory<float>.Empty, null, missing: true));
                return updated;
            }
            _ = session.Lanes.Io.RunAsync(() => {
                var (data, _) = WavePartLoader.Load(updated.Id, filePath, key);
                session.WaveParts.Publish(data);
            });
            return updated;
        }
    }

    /// <summary>DAW-owned immutable wave sample/peak cache.</summary>
    public sealed class WavePartCache {
        readonly ConcurrentDictionary<Guid, WavePartData> latest = new();
        readonly Action? onChanged;

        public WavePartCache(Action? onChanged = null) {
            this.onChanged = onChanged;
        }

        public bool TryGet(Guid partId, [NotNullWhen(true)] out WavePartData? data) =>
            latest.TryGetValue(partId, out data);

        public void Publish(WavePartData data) {
            ArgumentNullException.ThrowIfNull(data);
            latest[data.PartId] = data;
            onChanged?.Invoke();
        }

        public void Prune(HashSet<Guid> activePartIds) {
            foreach (var partId in latest.Keys) {
                if (!activePartIds.Contains(partId)) {
                    latest.TryRemove(partId, out _);
                }
            }
        }

        public void Clear() => latest.Clear();
    }
}
