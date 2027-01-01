using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.SignalChain;
using OpenUtau.Core.Effects;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using OpenUtau.Classic;
using Serilog;

namespace OpenUtau.Core.Render {
    public class Progress {
        readonly int total;
        int completed = 0;

        // Coalesced dispatch: at most one UI post is in flight; pings that
        // arrive while it is running only update the pending values.
        Task pending = null;
        double pendingProgress;
        string pendingInfo = string.Empty;

        internal bool DispatchInFlight => pending != null && !pending.IsCompleted;

        public Progress(int total) {
            this.total = total;
        }

        public void Complete(int n, string info) {
            Interlocked.Add(ref completed, n);
            Notify(completed * 100.0 / total, info);
        }

        public void Clear() {
            Notify(0, string.Empty);
        }

        private void Notify(double progress, string info) {
            lock (this) {
                pendingProgress = progress;
                pendingInfo = info;
                if (pending == null || pending.IsCompleted) {
                    StartPending();
                }
            }
        }

        // Under lock.
        private void StartPending() {
            pending = new Task(Dispatch);
            // MainScheduler is null only in test hosts without a UI thread.
            pending.Start(DocManager.Inst.MainScheduler ?? TaskScheduler.Default);
        }

        private void Dispatch() {
            double progress;
            string info;
            lock (this) {
                progress = pendingProgress;
                info = pendingInfo;
            }
            DocManager.Inst.ExecuteCmd(new ProgressBarNotification(progress, info));
            lock (this) {
                // A newer update piled up while dispatching: this task's work is
                // done, hand the slot to a follow-up. The restart decision lives
                // here — inside the task — so no update can be lost in the
                // window between task completion and the next notify.
                if (progress != pendingProgress || info != pendingInfo) {
                    StartPending();
                }
            }
        }
    }

    class RenderPartRequest {
        public UVoicePart part;
        public long timestamp;
        public int trackNo;
        public RenderPhrase[] phrases;
        // Parallel to phrases: the phrase placement in the 44.1 kHz transport domain.
        public double[] phraseOffsetMs;
        public double[] phraseEstimatedLengthMs;
        // Phrases finished in the current render pass. The request is freshly created
        // per pass, so plain per-pass state is safe.
        public int completedPhrases = 0;
    }

    class InstrumentPartRequest {
        public UVoicePart part;
        public int trackNo;
        public double offsetMs;
        public double estimatedLengthMs;
        public int channels;
        /// <summary>Content hash of all inputs that affect this part's PCM.</summary>
        public ulong hash;
    }

    class RenderEngine {
        readonly UProject project;
        readonly int startTick;
        readonly int endTick;
        readonly int trackNo;
        readonly UVoicePart focusPart;
        readonly int focusTick;

        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, float[]> XsyBlendCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, float[]>();

        public RenderEngine(
            UProject project,
            int startTick = 0,
            int endTick = -1,
            int trackNo = -1,
            UVoicePart focusPart = null,
            int focusTick = -1) {
            this.project = project;
            this.startTick = startTick;
            this.endTick = endTick;
            this.trackNo = trackNo;
            this.focusPart = focusPart;
            this.focusTick = focusTick;
        }

        /// <summary>
        /// For playback or export. The track tree is built over <paramref name="planner"/>'s
        /// per-track slot sources and the render pass publishes each finished phrase into
        /// the planner. Export passes its own throwaway planner so a long export does not
        /// clobber the live playback session.
        /// </summary>
        public Tuple<WaveMix, List<Fader>> RenderMixdown(
                TaskScheduler uiScheduler, ref CancellationTokenSource cancellation, bool wait, bool applyMixFx, MixPlanner planner) {
            var newCancellation = new CancellationTokenSource();
            var oldCancellation = Interlocked.Exchange(ref cancellation, newCancellation);
            if (oldCancellation != null) {
                // Only cancel the previous pass; do NOT Dispose it. Its render
                // task may still be running and reading the token (for example
                // RenderInstruments below), and disposing it here races with
                // that pass and throws ObjectDisposedException. The CTS has no
                // timer/wait handle, so letting GC collect it is safe.
                oldCancellation.Cancel();
            }
            // Capture the token on the calling thread so the background task
            // never has to read .Token from a source that a later pass has
            // already superseded.
            var cancellationToken = newCancellation.Token;
            double startMs = project.timeAxis.TickPosToMsPos(startTick);
            double endMs = endTick == -1 ? double.PositiveInfinity : project.timeAxis.TickPosToMsPos(endTick);
            var faders = new List<Fader>();
            // Each track is wrapped with its own UMixFx (no global FX bus).
            // Tracks with MixFx == null or Enabled = false pass through unchanged
            // (zero-overhead bypass).  All tracks sum into a single mix.
            var trackOutputs = new List<ISignalSource>();
            var requests = PrepareRequests()
                .Where(request => request.phrases.Length > 0
                    && request.phraseOffsetMs.Zip(request.phraseEstimatedLengthMs, (o, l) => o + l).Max() > startMs
                    && (double.IsPositiveInfinity(endMs) || request.phraseOffsetMs.Min() < endMs))
                .ToArray();
            // Instrument parts are synthesized as a whole-part, content-addressed PCM slot
            // and share the same per-track fader / FX / pan chain as voice phrases.
            var instrumentRequests = PrepareInstrumentRequests();
            // Session: specs for every voice phrase, instrument part and loaded wave part.
            var specs = new List<MixPlanner.SlotSpec>();
            foreach (var request in requests) {
                for (int i = 0; i < request.phrases.Length; ++i) {
                    specs.Add(new MixPlanner.SlotSpec(
                        request.part, request.trackNo, request.phrases[i].hash,
                        request.phraseOffsetMs[i], request.phraseEstimatedLengthMs[i], 1));
                }
            }
            foreach (var request in instrumentRequests) {
                specs.Add(new MixPlanner.SlotSpec(
                    request.part, request.trackNo, request.hash, request.offsetMs, request.estimatedLengthMs, request.channels));
            }
            Dictionary<UWavePart, (double offsetMs, double estimatedLengthMs, int channels, float[] pcm)> waveTrims = null;
            foreach (var part in project.parts.OfType<UWavePart>()) {
                if (trackNo != -1 && part.trackNo != trackNo) {
                    continue;
                }
                if (part.Samples == null) {
                    continue;
                }
                var trim = part.GetTrimmedSamples(project);
                if (waveTrims == null) {
                    waveTrims = new Dictionary<UWavePart, (double offsetMs, double estimatedLengthMs, int channels, float[] pcm)>();
                }
                waveTrims[part] = trim;
                specs.Add(new MixPlanner.SlotSpec(part, part.trackNo, 0, trim.offsetMs, trim.estimatedLengthMs, trim.channels));
            }
            planner.BeginSession(specs);
            for (int i = 0; i < project.tracks.Count; ++i) {
                if (trackNo != -1 && trackNo != i) {
                    continue;
                }
                var track = project.tracks[i];
                // Publish this track's wave parts on the setup thread, before
                // playback can read the slots.
                if (waveTrims != null) {
                    foreach (var wave in waveTrims.Keys) {
                        if (wave.trackNo != i) {
                            continue;
                        }
                        var trim = waveTrims[wave];
                        planner.RegisterWavePcm(wave, trim.offsetMs, trim.estimatedLengthMs, trim.channels, trim.pcm);
                    }
                }
                var fader = new Fader(planner.GetTrackSource(i));
                fader.Scale = PlaybackManager.DecibelToVolume(track.Muted ? -24 : track.Volume);
                fader.Pan = (float)track.Pan;
                fader.SetScaleToTarget();
                faders.Add(fader);

                // Playback follows the track's MixFx live so Track Polish
                // edits are heard while playing; export uses a fixed snapshot.
                ISignalSource trackOut = !applyMixFx ? fader
                    : wait ? MixFxSource.WrapWith(fader, track.MixFx)
                    : MixFxSource.WrapLive(fader, track);
                // Effect tracks targeting this track run after its fader/MixFx.
                trackOut = EffectChainBuilder.Wrap(trackOut, project, i);
                trackOutputs.Add(trackOut);
            }
            var task = Task.Run(() => {
                var passWatch = Stopwatch.StartNew();
                if (!wait) {
                    // Playback: start with whichever group (vocal phrases or instrument
                    // parts) has work closest to / covering the playhead, then the other.
                    // Export keeps the original full-project order.
                    double playbackMs = project.timeAxis.TickPosToMsPos(startTick);
                    var orderedInstruments = OrderInstrumentRequestsForPlayback(instrumentRequests, playbackMs);
                    if (InstrumentsFirstForPlayback(requests, orderedInstruments, playbackMs)) {
                        RenderInstruments(orderedInstruments, cancellationToken, planner, startTick);
                        RenderRequests(requests, newCancellation, playing: true, planner);
                    } else {
                        RenderRequests(requests, newCancellation, playing: true, planner);
                        RenderInstruments(orderedInstruments, cancellationToken, planner, startTick);
                    }
                } else {
                    RenderRequests(requests, newCancellation, playing: false, planner);
                    RenderInstruments(instrumentRequests, cancellationToken, planner);
                }
                Log.Information("RenderMixdown pass done in {Ms} ms (playback={Playback}, vocalParts={Vocal}, instrumentParts={Instruments})",
                    passWatch.ElapsedMilliseconds, !wait, requests.Length, instrumentRequests.Length);
            });
            task.ContinueWith(task => {
                if (task.IsFaulted && !wait) {
                    Log.Error(task.Exception.Flatten(), "Failed to render.");
                    PlaybackManager.Inst.StopPlayback();
                    var flatEx = task.Exception.Flatten();
                    var innerEx = flatEx.InnerExceptions.ToList();
                    if (innerEx.Count == 1 && innerEx[0] is MessageCustomizableException mce) {
                        DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(mce));
                    } else if (innerEx.Any(e => e is DllNotFoundException)) {
                        DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(
                            new MessageCustomizableException("Failed to render.", "<translate:errors.failed.render>: <translate:errors.install.cpp>", flatEx)));
                    } else if (innerEx.Any(e => e is ResamplerFailedException)) {
                        DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(
                            new MessageCustomizableException("Failed to render.", "<translate:errors.resampler.failed.message>", flatEx)));
                    } else {
                        DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(
                            new MessageCustomizableException("Failed to render.", "<translate:errors.failed.render>", flatEx)));
                    }
                }
            }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, uiScheduler);
            if (wait) {
                task.Wait();
            }
            // Build the final mix.  All tracks (FX-wrapped or dry) sum into
            // a single WaveMix.  Bypass-as-pointer-identity in WrapWith keeps
            // disabled tracks zero-cost on export.
            var resultMix = new WaveMix(trackOutputs);
            return Tuple.Create(resultMix, faders);
        }

        // for export
        public List<ISignalSource?> RenderTracks(TaskScheduler uiScheduler, ref CancellationTokenSource cancellation, MixPlanner planner) {
            var newCancellation = new CancellationTokenSource();
            var oldCancellation = Interlocked.Exchange(ref cancellation, newCancellation);
            if (oldCancellation != null) {
                // See RenderMixdown: cancel only, never dispose while the
                // superseded pass may still be reading its token.
                oldCancellation.Cancel();
            }
            var cancellationToken = newCancellation.Token;
            var trackMixes = new List<ISignalSource?>();
            var requests = PrepareRequests();
            var instrumentRequests = PrepareInstrumentRequests();
            if (requests.Length == 0 && instrumentRequests.Length == 0 && !project.parts.OfType<UWavePart>().Any(p => p.Samples != null)) {
                return trackMixes;
            }
            var specs = new List<MixPlanner.SlotSpec>();
            foreach (var request in requests) {
                for (int i = 0; i < request.phrases.Length; ++i) {
                    specs.Add(new MixPlanner.SlotSpec(
                        request.part, request.trackNo, request.phrases[i].hash,
                        request.phraseOffsetMs[i], request.phraseEstimatedLengthMs[i], 1));
                }
            }
            foreach (var request in instrumentRequests) {
                specs.Add(new MixPlanner.SlotSpec(
                    request.part, request.trackNo, request.hash, request.offsetMs, request.estimatedLengthMs, request.channels));
            }
            Dictionary<UWavePart, (double offsetMs, double estimatedLengthMs, int channels, float[] pcm)> waveTrims = null;
            foreach (var part in project.parts.OfType<UWavePart>()) {
                if (part.Samples == null) {
                    continue;
                }
                var trim = part.GetTrimmedSamples(project);
                if (waveTrims == null) {
                    waveTrims = new Dictionary<UWavePart, (double offsetMs, double estimatedLengthMs, int channels, float[] pcm)>();
                }
                waveTrims[part] = trim;
                specs.Add(new MixPlanner.SlotSpec(part, part.trackNo, 0, trim.offsetMs, trim.estimatedLengthMs, trim.channels));
            }
            planner.BeginSession(specs);
            for (int t = 0; t < project.tracks.Count; ++t) {
                var trackRequests = requests.Where(req => req.trackNo == t).ToArray();
                var trackInstruments = instrumentRequests.Where(req => req.trackNo == t).ToArray();
                var trackWaves = waveTrims == null
                    ? new List<UWavePart>()
                    : waveTrims.Keys.Where(w => w.trackNo == t).ToList();
                if (trackRequests.Length == 0 && trackInstruments.Length == 0 && trackWaves.Count == 0) {
                    trackMixes.Add(null);
                    continue;
                }
                foreach (var wave in trackWaves) {
                    var trim = waveTrims![wave];
                    planner.RegisterWavePcm(wave, trim.offsetMs, trim.estimatedLengthMs, trim.channels, trim.pcm);
                }
                RenderRequests(trackRequests, newCancellation, false, planner);
                RenderInstruments(trackInstruments, cancellationToken, planner);
                trackMixes.Add(EffectChainBuilder.Wrap(planner.GetTrackSource(t), project, t));
            }
            return trackMixes;
        }

        // for pre render
        public void PreRenderProject(ref CancellationTokenSource cancellation, MixPlanner planner) {
            var newCancellation = new CancellationTokenSource();
            var oldCancellation = Interlocked.Exchange(ref cancellation, newCancellation);
            if (oldCancellation != null) {
                // See RenderMixdown: cancel only, never dispose while the
                // superseded pre-render task may still be reading its token.
                oldCancellation.Cancel();
            }
            var cancellationToken = newCancellation.Token;
            Task.Run(() => {
                try {
                    Thread.Sleep(200);
                    if (cancellationToken.IsCancellationRequested) {
                        return;
                    }
                    // Instrument parts are quick to synthesize; refreshing them
                    // first also makes their waveform appear while vocals render.
                    // Order them by the same focus/playhead priority as phrases.
                    var preWatch = Stopwatch.StartNew();
                    RenderInstruments(OrderInstrumentRequestsForPreRender(PrepareInstrumentRequests()), cancellationToken, planner,
                        focusTick >= 0 ? focusTick : -1);
                    RenderRequests(PrepareRequests(), newCancellation, false, planner);
                    Log.Information("PreRender pass done in {Ms} ms (focusTick={FocusTick})", preWatch.ElapsedMilliseconds, focusTick);
                } catch (Exception e) {
                    if (!newCancellation.IsCancellationRequested) {
                        Log.Error(e, "Failed to pre-render.");
                        // During playback this pass is what feeds the session, so a
                        // failure ends playback just like a failed playback pass.
                        if (PlaybackManager.Inst.PlayingMaster) {
                            PlaybackManager.Inst.StopPlayback();
                        }
                        DocManager.Inst.ExecuteCmd(new ToastNotification("Pianoroll", "Failed to pre-render.", "errors.failed.prerender", e));
                    }
                }
            });
        }

        private RenderPartRequest[] PrepareRequests() {
            UVoicePart[] parts;
            lock (project) {
                parts = project.parts
                    .Where(part => part is UVoicePart && (trackNo == -1 || part.trackNo == trackNo))
                    .Where(part => part.trackNo >= 0 && part.trackNo < project.tracks.Count
                        && project.tracks[part.trackNo].TrackType == UTrackType.Vocal)
                    .Where(part => !Preferences.Default.SkipRenderingMutedTracks || !project.tracks[part.trackNo].Muted)
                    .Select(part => part as UVoicePart)
                    .ToArray();
            }
            // Wait for each part's latest phrase build, outside the project
            // lock, so the pass renders the newest phrases.
            foreach (var part in parts) {
                part.WaitPhraseSource(TimeSpan.FromSeconds(10));
            }
            RenderPartRequest[] requests;
            lock (project) {
                requests = parts
                    .Select(part => part.GetRenderRequest())
                    .Where(request => request != null)
                    .ToArray();
            }
            foreach (var request in requests) {
                if (endTick != -1) {
                    request.phrases = request.phrases
                        .Where(phrase => phrase.end > startTick && (endTick == -1 || phrase.position < endTick))
                        .ToArray();
                }
                request.phraseOffsetMs = new double[request.phrases.Length];
                request.phraseEstimatedLengthMs = new double[request.phrases.Length];
                for (var i = 0; i < request.phrases.Length; i++) {
                    var layout = request.phrases[i].renderer.Layout(request.phrases[i]);
                    request.phraseOffsetMs[i] = layout.positionMs - layout.leadingMs;
                    request.phraseEstimatedLengthMs[i] = layout.estimatedLengthMs;
                }
            }
            return requests;
        }

        /// <summary>
        /// Parts that the OpenDaw instrument synth renders: every UVoicePart on an
        /// instrument track. There is one whole-part PCM placement per part.
        /// </summary>
        private InstrumentPartRequest[] PrepareInstrumentRequests() {
            var result = new List<InstrumentPartRequest>();
            lock (project) {
                foreach (var part in project.parts.OfType<UVoicePart>()) {
                    if (trackNo != -1 && part.trackNo != trackNo) {
                        continue;
                    }
                    if (part.trackNo < 0 || part.trackNo >= project.tracks.Count) {
                        continue;
                    }
                    var track = project.tracks[part.trackNo];
                    if (track.TrackType != UTrackType.Instrument) {
                        continue;
                    }
                    if (Preferences.Default.SkipRenderingMutedTracks && track.Muted) {
                        continue;
                    }
                    if (!InstrumentRenderer.TryEstimate(project, track, part, out double offsetMs, out double estimatedLengthMs)) {
                        continue;
                    }
                    result.Add(new InstrumentPartRequest {
                        part = part,
                        trackNo = part.trackNo,
                        offsetMs = offsetMs,
                        estimatedLengthMs = estimatedLengthMs,
                        channels = InstrumentRenderer.GetChannels(track),
                        hash = InstrumentRenderCache.ComputeHash(project, track, part),
                    });
                }
            }
            return result.ToArray();
        }

        /// <summary>
        /// Synthesizes instrument parts and publishes them into the planner under
        /// their content hash. A part already present in the planner cache, or in
        /// the shared instrument render cache (from a previous pre-render/playback
        /// or export pass), is reused without touching the plug-in/synth again.
        /// Failures mark the slot failed so one bad instrument can never stall the
        /// transport.
        /// </summary>
        private void RenderInstruments(InstrumentPartRequest[] requests, CancellationToken cancellation, MixPlanner planner, int priorityStartTick = -1) {
            if (requests.Length == 0 || cancellation.IsCancellationRequested) {
                return;
            }
            double priorityMs = priorityStartTick >= 0 ? project.timeAxis.TickPosToMsPos(priorityStartTick) : -1;
            if (priorityMs >= 0) {
                requests = OrderInstrumentRequestsForPlayback(requests, priorityMs);
            }
            var passWatch = Stopwatch.StartNew();
            Log.Information("Instrument render pass start (playbackTick={Tick}, requests={Count}, priorityMs={Ms})",
                priorityStartTick, requests.Length, priorityMs);
            // Isolate instrument rendering in worker processes when available. A
            // crashing plug-in only kills the worker; this loop then marks the part
            // failed and keeps the editor/other tracks alive. Tests/other hosts
            // without an OpenDaw worker executable keep the in-process path.
            bool isolationRequested = InstrumentRenderSession.IsAvailable;
            // Created lazily on the first cache miss: a pass whose parts/chunks are all
            // cached does not need to serialize a project snapshot or touch the worker.
            InstrumentRenderSession? isolation = null;
            try {
                foreach (var request in requests) {
                    if (cancellation.IsCancellationRequested) {
                        break;
                    }
                    ulong hash = request.hash;
                    // Already in this planner (pre-render -> playback, repeated export):
                    // no rendering at all.
                    if (planner.TryGetPhrasePcm(request.part, hash, out _)) {
                        planner.MarkPartComplete(request.part, new ulong[] { hash });
                        continue;
                    }
                    // Rendered earlier by another pass/planner (playback -> export, or a
                    // new playback pass): publish the cached PCM into this planner.
                    if (InstrumentRenderCache.TryGet(hash, out var cached)) {
                        if (cancellation.IsCancellationRequested) {
                            break;
                        }
                        planner.RegisterPcm(request.part, hash, cached.OffsetMs, cached.DurationMs, cached.Channels, cached.Pcm);
                        planner.MarkPartComplete(request.part, new ulong[] { hash });
                        NotifyWaveformReady();
                        continue;
                    }
                    var track = project.tracks[request.trackNo];
                    try {
                        // Note-group chunk cache ("分片内部再切成音符组小块", DiffSinger-like):
                        // a part with rests (or capped long/dense runs) is split into chunks;
                        // each chunk is cached independently, so editing one note group only
                        // re-renders that chunk. A single-chunk part keeps the faster
                        // whole-part path above (part-level disk cache).
                        var chunkPlan = InstrumentChunker.Split(project, track, request.part);
                        if (chunkPlan.Count > 1) {
                            var chunkAudios = new InstrumentPartAudio[chunkPlan.Count];
                            var missing = new List<int>();
                            for (int ci = 0; ci < chunkPlan.Count; ++ci) {
                                if (InstrumentRenderCache.TryGet(chunkPlan[ci].Hash, out var cachedChunk)) {
                                    chunkAudios[ci] = cachedChunk;
                                } else {
                                    missing.Add(ci);
                                }
                            }
                            if (missing.Count > 0) {
                                if (priorityMs >= 0 && missing.Count > 1) {
                                    // Render the chunk covering / nearest the playhead first;
                                    // completed chunks are cached even if the pass is cancelled.
                                    missing = missing
                                        .Select((ci, order) => (ci, order))
                                        .OrderBy(x => RenderPriority.PlaybackBucket(
                                            project.timeAxis.TickPosToMsPos(request.part.position + chunkPlan[x.ci].StartTick),
                                            project.timeAxis.TickPosToMsPos(request.part.position + chunkPlan[x.ci].EndTick), priorityMs))
                                        .ThenBy(x => RenderPriority.PlaybackDistance(
                                            project.timeAxis.TickPosToMsPos(request.part.position + chunkPlan[x.ci].StartTick),
                                            project.timeAxis.TickPosToMsPos(request.part.position + chunkPlan[x.ci].EndTick), priorityMs))
                                        .ThenBy(x => x.order)
                                        .Select(x => x.ci)
                                        .ToList();
                                }
                                if (isolationRequested && isolation == null) {
                                    isolation = InstrumentRenderSession.TryCreate(project);
                                }
                                var renderedChunks = new List<InstrumentPartAudio>();
                                bool chunkOk = isolationRequested
                                    ? isolation != null && isolation.TryRenderChunks(request.trackNo, request.part, missing, out renderedChunks)
                                    : InstrumentRenderer.TryRenderChunks(project, track, request.part, missing, out renderedChunks);
                                if (!chunkOk || renderedChunks.Count != missing.Count) {
                                    planner.MarkFailed(request.part, hash);
                                    continue;
                                }
                                for (int mi = 0; mi < missing.Count; ++mi) {
                                    int ci = missing[mi];
                                    chunkAudios[ci] = renderedChunks[mi];
                                    InstrumentRenderCache.Put(chunkPlan[ci].Hash, renderedChunks[mi]);
                                }
                            }
                            if (cancellation.IsCancellationRequested) {
                                break;
                            }
                            var assembled = InstrumentChunker.Assemble(chunkAudios);
                            planner.RegisterPcm(request.part, hash, assembled.OffsetMs, assembled.DurationMs, assembled.Channels, assembled.Pcm);
                            planner.MarkPartComplete(request.part, new ulong[] { hash });
                            NotifyWaveformReady();
                            continue;
                        }
                        if (isolationRequested && isolation == null) {
                            isolation = InstrumentRenderSession.TryCreate(project);
                        }
                                    InstrumentPartAudio audio = new InstrumentPartAudio();
                        // When isolation is available it is mandatory: if the snapshot
                        // or worker failed we mark the part failed instead of silently
                        // loading the plug-in in the main process (which could crash it).
                        bool rendered = isolationRequested
                            ? isolation != null && isolation.TryRender(request.trackNo, request.part, out audio)
                            : InstrumentRenderer.TryRenderPart(project, track, request.part, out audio);
                                    if (rendered) {
                            // Cache before checking cancellation: a pass cancelled while the
                            // worker/plugin was rendering must keep the completed PCM for the
                            // next playback/pre-render instead of throwing the work away.
                            InstrumentRenderCache.Put(hash, audio);
                            if (cancellation.IsCancellationRequested) {
                                break;
                            }
                            planner.RegisterPcm(request.part, hash, audio.OffsetMs, audio.DurationMs, audio.Channels, audio.Pcm);
                            planner.MarkPartComplete(request.part, new ulong[] { hash });
                                            NotifyWaveformReady();
                            Log.Information("Instrument part rendered track={Track} part={Part} hash={Hash:x16} ms={Ms}",
                                request.trackNo, request.part.name, hash, passWatch.ElapsedMilliseconds);
                        } else {
                            // Empty part, a non-hosted plug-in, a crashed worker, or nothing to play.
                            planner.MarkFailed(request.part, hash);
                        }
                    } catch (Exception e) {
                                    Log.Error(e, "Failed to render instrument part on track {Track}", request.trackNo);
                        planner.MarkFailed(request.part, hash);
                    }
                }
            } finally {
                isolation?.Dispose();
                Log.Information("Instrument render pass done in {Ms} ms (playbackTick={Tick})", passWatch.ElapsedMilliseconds, priorityStartTick);
            }
        }

        static int waveformNotifyPending;

        /// <summary>
        /// Execute a notification on the UI scheduler. ExecuteCmd logs a warning when
        /// called from the render thread, so every render-thread notification is
        /// dispatched here; the UI-thread work itself is unchanged.
        /// </summary>
        private static void DispatchUi(Action action) {
            var uiScheduler = DocManager.Inst.MainScheduler;
            if (uiScheduler == null) {
                // Headless test hosts have no UI thread; ExecuteCmd is not safe there.
                return;
            }
            Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.None, uiScheduler);
        }

        /// <summary>Coalesced waveform-ready notification: at most one post in flight.</summary>
        private static void NotifyWaveformReady() {
            if (DocManager.Inst.MainScheduler == null) {
                return;
            }
            if (Interlocked.Exchange(ref waveformNotifyPending, 1) == 1) {
                return;
            }
            DispatchUi(() => {
                Interlocked.Exchange(ref waveformNotifyPending, 0);
                DocManager.Inst.ExecuteCmd(new WaveformReadyNotification());
            });
        }

        private void RenderRequests(
            RenderPartRequest[] requests,
            CancellationTokenSource cancellation,
            bool playing,
            MixPlanner planner) {
            if (requests.Length == 0 || cancellation.IsCancellationRequested) {
                return;
            }
            var tuples = new List<(RenderPhrase phrase, double offsetMs, double estimatedLengthMs, RenderPartRequest request)>();
            foreach (var req in requests) {
                for (int i = 0; i < req.phrases.Length; ++i) {
                    tuples.Add((req.phrases[i], req.phraseOffsetMs[i], req.phraseEstimatedLengthMs[i], req));
                }
            }
            var tupleArray = tuples.ToArray();
            if (tupleArray.Length == 0) {
                return;
            }
            if (playing) {
                tupleArray = OrderForPlayback(tupleArray);
            } else if (focusPart != null || focusTick >= 0) {
                tupleArray = OrderForPreRender(tupleArray);
            }
            var progress = new Progress(tupleArray.Sum(t => t.phrase.phones.Length));
            // Only full-project passes (pre-render / export) maintain the real-curve coverage
            // invariant. Partial playback passes must not trim curves outside their tick window.
            bool maintainCoverage = startTick == 0 && endTick == -1;
            var coverageRanges = maintainCoverage
                ? new Dictionary<UVoicePart, List<(int start, int end)>>()
                : null;
            foreach (var tuple in tupleArray) {
                if (cancellation.IsCancellationRequested) {
                    break;
                }
                var phrase = tuple.phrase;
                var request = tuple.request;
                RealCurveUpdate[]? publishedUpdates = null;
                var renderEvents = phrase.renderer.SupportsRealCurve
                    ? new RenderPhraseEvents(realCurves => {
                        publishedUpdates = PublishRealCurveUpdates(request.part, phrase, realCurves);
                    })
                    : null;
                bool useXsy = phrase.xsy != null && phrase.xsy.Any(x => x > 0);
                if (!useXsy) {
                    var task = phrase.renderer.Render(phrase, progress, request.trackNo, cancellation, true, renderEvents);
                    task.Wait();
                    if (cancellation.IsCancellationRequested) {
                        break;
                    }
                    planner.RegisterPcm(request.part, phrase.hash, tuple.offsetMs, tuple.estimatedLengthMs, 1, task.Result.samples);
                } else {
                    string xsyKey = $"{phrase.hash:x16}|" +
                        string.Join(",", phrase.phones.Select(p => $"{p.oto2?.Set}:{p.oto2?.Alias}"));
                    if (!XsyBlendCache.TryGetValue(xsyKey, out var blended)) {
                        var taskA = phrase.renderer.Render(phrase, progress, request.trackNo, cancellation, true, renderEvents);
                        taskA.Wait();
                        if (cancellation.IsCancellationRequested) {
                            break;
                        }
                        float[] samplesA = taskA.Result.samples;
                        // The secondary render runs on a separate phrase with oto2
                        // substituted, so the live phrase is never mutated.
                        var variant = RenderPhrase.BuildXsyVariant(phrase);
                        var taskB = phrase.renderer.Render(variant, progress, request.trackNo, cancellation, true);
                        taskB.Wait();
                        if (cancellation.IsCancellationRequested) {
                            break;
                        }
                        float[] samplesB = taskB.Result.samples;

                        const int fftSize = 2048;
                        const int hopSize = 512;
                        int totalSamples = Math.Max(samplesA.Length, samplesB.Length);
                        int frameCount = Math.Max(1, (totalSamples - fftSize) / hopSize + 1);
                        float[] frameRatios = new float[frameCount];
                        int pitchStart = phrase.position - phrase.leading;
                        for (int f = 0; f < frameCount; f++) {
                            double timeMs = phrase.positionMs - phrase.leadingMs
                                + (double)(f * hopSize) / 44100.0 * 1000.0;
                            double tick = project.timeAxis.MsPosToTickPos(timeMs);
                            int curveIndex = (int)Math.Max(0, (tick - pitchStart) / 5);
                            if (phrase.xsy.Length > 0) {
                                frameRatios[f] = curveIndex < phrase.xsy.Length
                                    ? Math.Clamp(phrase.xsy[curveIndex] / 100f, 0f, 1f)
                                    : Math.Clamp(phrase.xsy.Last() / 100f, 0f, 1f);
                            }
                        }
                        blended = CrossSynthDSP.StftBlend(samplesA, samplesB, frameRatios);
                        if (XsyBlendCache.Count > 1024) {
                            XsyBlendCache.Clear();
                        }
                        XsyBlendCache[xsyKey] = blended;
                    }
                    planner.RegisterPcm(request.part, phrase.hash, tuple.offsetMs, tuple.estimatedLengthMs, 1, blended);
                }
                // Progressive waveform: coalesced to a ~10 Hz repaint rate.
                WaveformRefresh.Request();
                if (publishedUpdates == null) {
                    publishedUpdates = PublishRealCurveUpdates(request.part, phrase);
                }
                if (coverageRanges != null && publishedUpdates != null) {
                    AccumulateCoverage(coverageRanges, request.part, publishedUpdates);
                }
                if (++request.completedPhrases == request.phrases.Length) {
                    planner.MarkPartComplete(request.part, request.phrases.Select(p => p.hash));
                    if (coverageRanges != null &&
                        phrase.renderer.SupportsRealCurve &&
                        coverageRanges.TryGetValue(request.part, out var ranges) &&
                        ranges.Count > 0) {
                        DispatchUi(() => DocManager.Inst.ExecuteCmd(new RealCurveCoverageNotification(request.part, ranges)));
                    }
                    DispatchUi(() => DocManager.Inst.ExecuteCmd(new PartRenderedNotification(request.part)));
                }
            }
            progress.Clear();
            // Immediate final refresh once the pass is done.
            NotifyWaveformReady();
        }

        private RealCurveUpdate[]? PublishRealCurveUpdates(UVoicePart part, RenderPhrase phrase) {
            if (!phrase.renderer.SupportsRealCurve) {
                return null;
            }
            try {
                var updates = RealCurveUpdater.LoadPhraseUpdates(part, phrase);
                if (updates.Length > 0) {
                    DispatchUi(() => DocManager.Inst.ExecuteCmd(new RealCurvesUpdatedNotification(part, updates)));
                    return updates;
                }
            } catch (Exception e) {
                Log.Debug(e, "Failed to refresh rendered real curves.");
            }
            return null;
        }

        private RealCurveUpdate[]? PublishRealCurveUpdates(
            UVoicePart part,
            RenderPhrase phrase,
            IReadOnlyList<RenderRealCurveResult> realCurves) {
            if (realCurves.Count == 0) {
                return null;
            }
            try {
                var updates = RealCurveUpdater.BuildUpdates(part, phrase, realCurves);
                if (updates.Length > 0) {
                    DispatchUi(() => DocManager.Inst.ExecuteCmd(new RealCurvesUpdatedNotification(part, updates)));
                    return updates;
                }
            } catch (Exception e) {
                Log.Debug(e, "Failed to publish rendered real curves.");
            }
            return null;
        }

        private static void AccumulateCoverage(
            Dictionary<UVoicePart, List<(int start, int end)>> coverage,
            UVoicePart part,
            RealCurveUpdate[] updates) {
            if (!coverage.TryGetValue(part, out var ranges)) {
                ranges = new List<(int start, int end)>();
                coverage[part] = ranges;
            }
            foreach (var update in updates) {
                if (update.IsValid) {
                    ranges.Add((update.startTick, update.endTick));
                }
            }
        }

        internal static InstrumentPartRequest[] OrderInstrumentRequestsForPlayback(InstrumentPartRequest[] requests, double playbackStartMs) {
            return requests
                .Select((request, index) => (request, index))
                .OrderBy(item => RenderPriority.PlaybackBucket(
                    item.request.offsetMs, item.request.offsetMs + item.request.estimatedLengthMs, playbackStartMs))
                .ThenBy(item => RenderPriority.PlaybackDistance(
                    item.request.offsetMs, item.request.offsetMs + item.request.estimatedLengthMs, playbackStartMs))
                .ThenBy(item => item.index)
                .Select(item => item.request)
                .ToArray();
        }

        private InstrumentPartRequest[] OrderInstrumentRequestsForPreRender(InstrumentPartRequest[] requests) {
            if (focusPart == null && focusTick < 0) {
                return requests;
            }
            var axis = project.timeAxis;
            return requests
                .Select((request, index) => (request, index))
                .OrderBy(item => {
                    double startMs = item.request.offsetMs;
                    double endMs = item.request.offsetMs + item.request.estimatedLengthMs;
                    bool isPriority = focusPart != null && ReferenceEquals(item.request.part, focusPart);
                    bool overlaps = focusTick >= 0 &&
                        axis.TickPosToMsPos(item.request.part.position) <= axis.TickPosToMsPos(focusTick) &&
                        axis.TickPosToMsPos(item.request.part.position + item.request.part.Duration) > axis.TickPosToMsPos(focusTick);
                    bool after = focusTick < 0 || endMs > axis.TickPosToMsPos(focusTick);
                    return RenderPriority.PreRenderBucket(isPriority, overlaps, after);
                })
                .ThenBy(item => focusTick >= 0
                    ? RenderPriority.PlaybackDistance(item.request.offsetMs, item.request.offsetMs + item.request.estimatedLengthMs, axis.TickPosToMsPos(focusTick))
                    : 0)
                .ThenBy(item => item.index)
                .Select(item => item.request)
                .ToArray();
        }

        private static (int bucket, double distance) PlaybackKey(double startMs, double endMs, double playbackMs) {
            return (RenderPriority.PlaybackBucket(startMs, endMs, playbackMs),
                RenderPriority.PlaybackDistance(startMs, endMs, playbackMs));
        }

        private static bool InstrumentsFirstForPlayback(RenderPartRequest[] vocalRequests, InstrumentPartRequest[] instrumentRequests, double playbackMs) {
            if (instrumentRequests.Length == 0) {
                return false;
            }
            if (vocalRequests.Length == 0) {
                return true;
            }
            (int bucket, double distance) vocalKey = (int.MaxValue, double.MaxValue);
            foreach (var request in vocalRequests) {
                for (int i = 0; i < request.phrases.Length; ++i) {
                    var key = PlaybackKey(request.phraseOffsetMs[i], request.phraseOffsetMs[i] + request.phraseEstimatedLengthMs[i], playbackMs);
                    if (key.bucket < vocalKey.bucket || (key.bucket == vocalKey.bucket && key.distance < vocalKey.distance)) {
                        vocalKey = key;
                    }
                }
            }
            var instrumentKey = PlaybackKey(instrumentRequests[0].offsetMs, instrumentRequests[0].offsetMs + instrumentRequests[0].estimatedLengthMs, playbackMs);
            return instrumentKey.bucket < vocalKey.bucket ||
                (instrumentKey.bucket == vocalKey.bucket && instrumentKey.distance <= vocalKey.distance);
        }

        private (RenderPhrase phrase, double offsetMs, double estimatedLengthMs, RenderPartRequest request)[] OrderForPlayback(
            (RenderPhrase phrase, double offsetMs, double estimatedLengthMs, RenderPartRequest request)[] tuples) {
            double playbackStartMs = project.timeAxis.TickPosToMsPos(startTick);
            return tuples
                .Select((tuple, index) => (tuple, index))
                .OrderBy(item => RenderPriority.PlaybackBucket(
                    item.tuple.offsetMs, item.tuple.offsetMs + item.tuple.estimatedLengthMs, playbackStartMs))
                .ThenBy(item => RenderPriority.PlaybackDistance(
                    item.tuple.offsetMs, item.tuple.offsetMs + item.tuple.estimatedLengthMs, playbackStartMs))
                .ThenBy(item => item.index)
                .Select(item => item.tuple)
                .ToArray();
        }

        private (RenderPhrase phrase, double offsetMs, double estimatedLengthMs, RenderPartRequest request)[] OrderForPreRender(
            (RenderPhrase phrase, double offsetMs, double estimatedLengthMs, RenderPartRequest request)[] tuples) {
            return tuples
                .Select((tuple, index) => (tuple, index))
                .OrderBy(item => PreRenderAttentionBucket(item.tuple))
                .ThenBy(item => PreRenderAttentionDistance(item.tuple.phrase))
                .ThenBy(item => item.index)
                .Select(item => item.tuple)
                .ToArray();
        }

        private int PreRenderAttentionBucket(
            (RenderPhrase phrase, double offsetMs, double estimatedLengthMs, RenderPartRequest request) tuple) {
            bool isPriorityPart = focusPart != null && ReferenceEquals(tuple.request.part, focusPart);
            bool overlapsPriority = focusTick >= 0 &&
                tuple.phrase.position <= focusTick &&
                tuple.phrase.end > focusTick;
            bool isAfterPriorityStart = focusTick < 0 || tuple.phrase.end > focusTick;
            return RenderPriority.PreRenderBucket(
                isPriorityPart,
                overlapsPriority,
                isAfterPriorityStart);
        }

        private int PreRenderAttentionDistance(RenderPhrase phrase) {
            return focusTick >= 0
                ? RenderPriority.PreRenderDistance(phrase.position, phrase.end, focusTick)
                : 0;
        }

        public static void ReleaseSourceTemp() {
            VoicebankFiles.Inst.ReleaseSourceTemp();
        }
    }
}
