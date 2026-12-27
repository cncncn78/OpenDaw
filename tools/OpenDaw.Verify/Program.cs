using System.Text;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Format;
using OpenUtau.Core.Util;

namespace OpenDaw.Verify;

/// <summary>
/// Headless verification and demo-asset generator for OpenDaw. It exercises the
/// same InstrumentRenderer / USTx save-load path the app uses, so the checks are
/// meaningful without opening the UI.
/// </summary>
internal static class Program {
    const int Sr = InstrumentRenderer.SampleRate;
    static int failures = 0;
    static string Root = string.Empty;

    static int Main(string[] args) {
        Root = args.Length > 0 ? Path.GetFullPath(args[0]) : Directory.GetCurrentDirectory();
        Directory.CreateDirectory(Path.Combine(Root, "tooling", "verify"));
        Console.WriteLine($"OpenDaw verify root: {Root}");
        VerifyLibrary();
        VerifyBuiltinsRender();
        VerifyPitchControls();
        VerifyFlagAndExpressionControls();
        VerifyRoundTrip();
        VerifyVst3Host();
        VerifyVst2AndSf2();
        CreateDemo();
        Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }

    static void Check(string name, bool condition, string? detail = null) {
        Console.WriteLine($"  [{(condition ? "PASS" : "FAIL")}] {name}{(detail != null ? " 閳?" + detail : "")}");
        if (!condition) {
            failures++;
        }
    }

    // ------------------------------------------------------------------ checks

    static void VerifyLibrary() {
        Console.WriteLine("Instrument library");
        var manager = InstrumentManager.Inst;
        var builtins = manager.BuiltinInstruments;
        Check("at least 10 built-in instruments", builtins.Count >= 10, $"count={builtins.Count}");
        Check("all built-ins are playable", builtins.All(i => i.IsPlayable));
        Check("default instrument resolves", manager.Default.Id == InstrumentManager.DefaultInstrumentId, manager.Default.Name);
        Check("source type labels", builtins.Any(i => i.SourceTypeLabel == "BUILT-IN"));
        var plugins = manager.PluginInstruments;
        Console.WriteLine($"  detected plug-ins: {plugins.Count} (VST3 {plugins.Count(i => i.SourceType == InstrumentSourceType.VST3)}, VST {plugins.Count(i => i.SourceType == InstrumentSourceType.VST)}); source types are exposed as VST3 / VST.");
        Check("plugin entries carry a source type label", plugins.All(i => i.SourceTypeLabel is "VST3" or "VST" or "SF2" or "SAMPLE"));
    }

    static void VerifyBuiltinsRender() {
        Console.WriteLine("Built-in synth renders");
        var outDir = Path.Combine(Root, "tooling", "verify", "renders");
        Directory.CreateDirectory(outDir);
        foreach (var instrument in InstrumentManager.Inst.BuiltinInstruments) {
            var (project, track, part, note) = MakeProject(instrument.Id, "");
            bool ok = InstrumentRenderer.TryRenderPart(project, track, part, out var audio);
            float peak = 0;
            double sum = 0;
            int nonZero = 0;
            foreach (var s in audio.Pcm) {
                if (!float.IsFinite(s)) {
                    peak = float.NaN;
                    break;
                }
                peak = Math.Max(peak, Math.Abs(s));
                sum += s * s;
                if (Math.Abs(s) > 1e-4f) nonZero++;
            }
            double rms = audio.Pcm.Length > 0 ? Math.Sqrt(sum / audio.Pcm.Length) : 0;
            bool valid = ok && audio.Pcm.Length > Sr * 0.5 && nonZero > Sr / 10 && peak > 0.03f && peak <= 0.98f && float.IsFinite(peak);
            Check($"{instrument.Name} renders", valid, $"dur={audio.DurationMs:0}ms peak={peak:0.000} rms={rms:0.000} offset={audio.OffsetMs:0.0}ms");
            if (audio.Pcm.Length > 0) {
                WriteWav(Path.Combine(outDir, instrument.Id.Replace('.', '_') + ".wav"), audio.Pcm);
            }
        }
    }

    static void VerifyPitchControls() {
        Console.WriteLine("Pitch controls");
        // Base C4 on a tonal electric piano.
        var (p0, t0, part0, note0) = MakeProject("builtin.velvet-ep", "P86");
        InstrumentRenderer.TryRenderPart(p0, t0, part0, out var baseAudio);
        double f0 = EstimateFrequency(baseAudio.Pcm, 0.20, 0.55);
        Check("C4 rendered pitch is near 261.6 Hz", Math.Abs(f0 - 261.63) / 261.63 < 0.04, $"measured={f0:0.0} Hz");

        // Drawn PITD curve: +1200 cents should raise the pitch an octave.
        var (p1, t1, part1, note1) = MakeProject("builtin.velvet-ep", "P86");
        var pitd = new UCurve(p1.expressions[Ustx.PITD]) {
            xs = new List<int> { 0, 4000 },
            ys = new List<int> { 1200, 1200 },
        };
        part1.curves.Add(pitd);
        p1.ValidateFull();
        InstrumentRenderer.TryRenderPart(p1, t1, part1, out var pitdAudio);
        double fPitd = EstimateFrequency(pitdAudio.Pcm, 0.20, 0.55);
        Check("drawn PITD (+1200 ct) raises the pitch one octave", Math.Abs(fPitd / f0 - 2.0) < 0.10, $"base={f0:0.0} Hz, +pitd={fPitd:0.0} Hz, ratio={fPitd / f0:0.000}");

        // Direct note-block pitch points: +12 (0.1 semitone units) = +120 cents.
        var (p2, t2, part2, note2) = MakeProject("builtin.velvet-ep", "P86");
        note2.pitch.snapFirst = false;
        note2.pitch.data.Clear();
        note2.pitch.AddPoint(new PitchPoint(0, 12, PitchPointShape.l));
        note2.pitch.AddPoint(new PitchPoint(500, 12, PitchPointShape.l));
        p2.ValidateFull();
        InstrumentRenderer.TryRenderPart(p2, t2, part2, out var pitchPointAudio);
        double fPoint = EstimateFrequency(pitchPointAudio.Pcm, 0.20, 0.55);
        double expected = Math.Pow(2, 1.2 / 12.0);
        Check("note-block pitch points (+120 ct) bend the pitch", Math.Abs(fPoint / f0 - expected) < 0.08, $"base={f0:0.0} Hz, +points={fPoint:0.0} Hz, ratio={fPoint / f0:0.000} expected={expected:0.000}");

        // Tuning field (+50 cents) should also feed the synth.
        var (p3, t3, part3, note3) = MakeProject("builtin.velvet-ep", "P86");
        note3.tuning = 50;
        p3.ValidateFull();
        InstrumentRenderer.TryRenderPart(p3, t3, part3, out var tuningAudio);
        double fTune = EstimateFrequency(tuningAudio.Pcm, 0.20, 0.55);
        Check("note tuning (+50 ct) shifts the pitch", Math.Abs(fTune / f0 - Math.Pow(2, 0.5 / 12.0)) < 0.05, $"ratio={fTune / f0:0.000} expected={Math.Pow(2, 0.5 / 12.0):0.000}");
    }

    static void VerifyFlagAndExpressionControls() {
        Console.WriteLine("Flags and note expressions");
        // S0 cuts sustain; S100 keeps the natural sustain.
        var (p0, t0, part0, _) = MakeProject("builtin.velvet-ep", "S0");
        InstrumentRenderer.TryRenderPart(p0, t0, part0, out var noSustain);
        var (p1, t1, part1, _) = MakeProject("builtin.velvet-ep", "S100");
        InstrumentRenderer.TryRenderPart(p1, t1, part1, out var withSustain);
        double late0 = Rms(noSustain.Pcm, 650, 950);
        double late1 = Rms(withSustain.Pcm, 650, 950);
        Check("S flag controls sustain", late0 < late1 * 0.7, $"S0 late RMS={late0:0.0000}, S100 late RMS={late1:0.0000}");

        // g timbre should change the tone colour (and therefore the waveform).
        var (pg0, tg0, partg0, _) = MakeProject("builtin.nova-saw", "g-80");
        InstrumentRenderer.TryRenderPart(pg0, tg0, partg0, out var dark);
        var (pg1, tg1, partg1, _) = MakeProject("builtin.nova-saw", "g80");
        InstrumentRenderer.TryRenderPart(pg1, tg1, partg1, out var bright);
        Check("g flag changes the rendered waveform", !SameSamples(dark.Pcm, bright.Pcm));
        double high0 = HighBandEnergy(dark.Pcm, 200, 500);
        double high1 = HighBandEnergy(bright.Pcm, 200, 500);
        Check("g flag brightens the tone", high1 > high0 * 1.1, $"dark HF={high0:0.000}, bright HF={high1:0.000}");

        // Per-note VEL expression.
        var (pv0, tv0, partv0, noteV0) = MakeProject("builtin.nova-saw", "P86");
        noteV0.SetExpression(pv0, tv0, "vel", new float?[] { 40 });
        pv0.ValidateFull();
        InstrumentRenderer.TryRenderPart(pv0, tv0, partv0, out var quiet);
        var (pv1, tv1, partv1, noteV1) = MakeProject("builtin.nova-saw", "P86");
        noteV1.SetExpression(pv1, tv1, "vel", new float?[] { 160 });
        pv1.ValidateFull();
        InstrumentRenderer.TryRenderPart(pv1, tv1, partv1, out var loud);
        double rq = Rms(quiet.Pcm, 100, 500);
        double rl = Rms(loud.Pcm, 100, 500);
        Check("note VEL expression changes loudness", rl > rq * 1.5, $"vel40 RMS={rq:0.000}, vel160 RMS={rl:0.000}");

        // DYN curve is a dB-style gain curve.
        var (pd0, td0, partd0, _) = MakeProject("builtin.nova-saw", "P86");
        var dyn = new UCurve(pd0.expressions[Ustx.DYN]) {
            xs = new List<int> { 0, 4000 },
            ys = new List<int> { -120, -120 },
        };
        partd0.curves.Add(dyn);
        pd0.ValidateFull();
        InstrumentRenderer.TryRenderPart(pd0, td0, partd0, out var dynAudio);
        double rDyn = Rms(dynAudio.Pcm, 100, 500);
        var (pn0, tn0, partn0, _) = MakeProject("builtin.nova-saw", "P86");
        InstrumentRenderer.TryRenderPart(pn0, tn0, partn0, out var normalAudio);
        double rNormal = Rms(normalAudio.Pcm, 100, 500);
        Check("DYN curve lowers level", rDyn < rNormal * 0.75, $"DYN -12dB RMS={rDyn:0.000}, normal RMS={rNormal:0.000}");
    }

    static void VerifyVst3Host() {
        Console.WriteLine("VST3 instrument hosting");
        string fixture = Path.Combine(Root, "tools", "vsttest", "dexed");
        string bundle = Path.Combine(fixture, "Dexed.vst3");
        if (!File.Exists(Path.Combine(bundle, "Contents", "x86_64-win", "Dexed.vst3"))) {
            Console.WriteLine("  [SKIP] optional Dexed test fixture not present (tools/vsttest/dexed); no third-party plug-in is shipped.");
            return;
        }
        var manager = InstrumentManager.Inst;
        manager.InstallVst3(fixture);
        var instrument = manager.Instruments.FirstOrDefault(i =>
            i.SourceType == InstrumentSourceType.VST3 && i.Name == "Dexed");
        Check("Dexed installed into dedicated Instruments/VST3", instrument != null &&
            Directory.Exists(Path.Combine(PathManager.Inst.InstrumentsVst3Path, "Dexed.vst3")), instrument?.Id);
        Check("VST3 metadata parsed from moduleinfo", instrument != null && instrument.Author.Contains("Digital Suburban") &&
            instrument.HeaderSourceLabel.Contains("hosted"), instrument?.HeaderSourceLabel);
        Check("VST3 source label stays VST3", instrument != null && instrument.SourceTypeLabel == "VST3");

        var project = Ustx.Create();
        var track = project.tracks[2];
        track.InstrumentId = instrument!.Id;
        track.InstrumentFlags = "";
        var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Dexed Chords" };
        part.notes.Add(project.CreateNote(60, 0, 960));
        part.notes.Add(project.CreateNote(64, 0, 960));
        part.notes.Add(project.CreateNote(67, 480, 960));
        project.parts.Add(part);
        project.ValidateFull();
        Check("overlapping VST3 instrument notes are not errors", part.notes.All(n => !n.Error && !n.OverlapError));
        bool rendered = InstrumentRenderer.TryRenderPart(project, track, part, out var audio);
        float peak = 0;
        int nonFinite = 0, nonZero = 0;
        foreach (float sample in audio.Pcm) {
            if (!float.IsFinite(sample)) {
                nonFinite++;
                continue;
            }
            peak = Math.Max(peak, Math.Abs(sample));
            if (Math.Abs(sample) > 1e-4f) {
                nonZero++;
            }
        }
        Check("VST3 instrument renders audible stereo PCM", rendered && nonFinite == 0 && audio.Channels == 2 &&
            peak > 0.01f && nonZero > 4410, $"channels={audio.Channels} peak={peak:0.000} dur={audio.DurationMs:0}ms nonzero={nonZero}");

        // DYN is the curve that applies to the already mixed plug-in output.
        var dynProject = Ustx.Create();
        var dynTrack = dynProject.tracks[2];
        dynTrack.InstrumentId = instrument.Id;
        dynTrack.InstrumentFlags = "";
        var dynPart = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Dexed Dyn" };
        dynPart.notes.Add(dynProject.CreateNote(60, 0, 960));
        dynPart.curves.Add(new UCurve(dynProject.expressions[Ustx.DYN]) {
            xs = new List<int> { 0, 4000 },
            ys = new List<int> { -120, -120 },
        });
        dynProject.parts.Add(dynPart);
        dynProject.ValidateFull();
        InstrumentRenderer.TryRenderPart(dynProject, dynTrack, dynPart, out var dynAudio);
        var flatProject = Ustx.Create();
        var flatTrack = flatProject.tracks[2];
        flatTrack.InstrumentId = instrument.Id;
        var flatPart = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Dexed Flat" };
        flatPart.notes.Add(flatProject.CreateNote(60, 0, 960));
        flatProject.parts.Add(flatPart);
        flatProject.ValidateFull();
        InstrumentRenderer.TryRenderPart(flatProject, flatTrack, flatPart, out var flatAudio);
        double rDyn = StereoRms(dynAudio.Pcm, 100, 500);
        double rFlat = StereoRms(flatAudio.Pcm, 100, 500);
        Check("DYN curve lowers hosted VST3 output", rDyn < rFlat * 0.75 && rFlat > 0.001, $"DYN -12dB RMS={rDyn:0.000}, flat RMS={rFlat:0.000}");
        // Optional smoke project for an installed Dexed (not copied into dist).
        Ustx.Save(Path.Combine(Root, "tooling", "verify", "vst3-test.ustx"), project);
    }

    static (UProject project, UTrack track, UVoicePart part) MakeChordProject(string instrumentId) {
        var project = Ustx.Create();
        var track = project.tracks[2];
        track.InstrumentId = instrumentId;
        track.InstrumentFlags = "";
        var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Hosted Chords" };
        part.notes.Add(project.CreateNote(60, 0, 960));
        part.notes.Add(project.CreateNote(64, 0, 960));
        part.notes.Add(project.CreateNote(67, 480, 960));
        project.parts.Add(part);
        project.ValidateFull();
        return (project, track, part);
    }

    static (bool ok, float peak, int nonzero, int channels, double dur) MeasureStereo(InstrumentPartAudio audio) {
        float peak = 0;
        int nonZero = 0, nonFinite = 0;
        foreach (float sample in audio.Pcm) {
            if (!float.IsFinite(sample)) {
                nonFinite++;
                continue;
            }
            peak = Math.Max(peak, Math.Abs(sample));
            if (Math.Abs(sample) > 1e-4f) {
                nonZero++;
            }
        }
        return (nonFinite == 0 && peak > 0.005f && nonZero > 4410, peak, nonZero, audio.Channels, audio.DurationMs);
    }

    static void VerifyVst2AndSf2() {
        Console.WriteLine("VST2 and SoundFont hosting");
        var manager = InstrumentManager.Inst;
        string vst2Dir = Path.Combine(Root, "tools", "vsttest", "dexed-vst2");
        if (File.Exists(Path.Combine(vst2Dir, "Dexed.dll"))) {
            var install = manager.InstallInstruments(vst2Dir);
            var vst2 = manager.Instruments.FirstOrDefault(i =>
                i.SourceType == InstrumentSourceType.VST && i.Name == "Dexed");
            Check("VST2 Dexed installed into Instruments/VST", vst2 != null && install.Vst2.Count > 0 &&
                File.Exists(Path.Combine(PathManager.Inst.InstrumentsVst2Path, "Dexed.dll")), vst2?.Id);
            Check("VST2 metadata reads as hosted instrument", vst2 != null && vst2.IsPlayable &&
                vst2.HeaderSourceLabel.Contains("VST") && vst2.HeaderSourceLabel.Contains("hosted"),
                vst2?.HeaderSourceLabel);
            var (project, track, part) = MakeChordProject(vst2!.Id);
            InstrumentRenderer.TryRenderPart(project, track, part, out var audio);
            var m = MeasureStereo(audio);
            Check("VST2 instrument renders audible stereo PCM", m.ok && m.channels == 2,
                $"channels={m.channels} peak={m.peak:0.000} dur={m.dur:0}ms nonzero={m.nonzero}");
            Ustx.Save(Path.Combine(Root, "tooling", "verify", "vst2-test.ustx"), project);
        } else {
            Console.WriteLine("  [SKIP] optional Dexed VST2 fixture not present (tools/vsttest/dexed-vst2).");
        }
        string sf2Dir = Path.Combine(Root, "tools", "vsttest", "sf2");
        if (File.Exists(Path.Combine(sf2Dir, "TimGM6mb.sf2"))) {
            var install = manager.InstallInstruments(sf2Dir);
            var sf2 = manager.Instruments.FirstOrDefault(i =>
                i.SourceType == InstrumentSourceType.SoundFont && i.Name == "TimGM6mb");
            Check("SF2 TimGM6mb installed into Instruments/SoundFonts", sf2 != null && install.SoundFonts.Count > 0 &&
                File.Exists(Path.Combine(PathManager.Inst.InstrumentsSoundFontsPath, "TimGM6mb.sf2")), sf2?.Id);
            Check("SF2 metadata reads as hosted bank", sf2 != null && sf2.IsPlayable &&
                sf2.HeaderSourceLabel.Contains("SF2") && sf2.HeaderSourceLabel.Contains("hosted"),
                sf2?.HeaderSourceLabel);
            var (project, track, part) = MakeChordProject(sf2!.Id);
            InstrumentRenderer.TryRenderPart(project, track, part, out var audio);
            var m = MeasureStereo(audio);
            Check("SF2 bank renders audible stereo PCM", m.ok && m.channels == 2,
                $"channels={m.channels} peak={m.peak:0.000} dur={m.dur:0}ms nonzero={m.nonzero}");
            Ustx.Save(Path.Combine(Root, "tooling", "verify", "sf2-test.ustx"), project);
        } else {
            Console.WriteLine("  [SKIP] optional TimGM6mb SoundFont fixture not present (tools/vsttest/sf2).");
        }
    }

    static double StereoRms(float[] interleaved, double startMs, double endMs) {
        int start = Math.Max(0, (int)(startMs * Sr / 1000.0) * 2);
        int end = Math.Min(interleaved.Length, (int)(endMs * Sr / 1000.0) * 2);
        if (end <= start) {
            return 0;
        }
        double sum = 0;
        for (int i = start; i < end; ++i) {
            sum += interleaved[i] * interleaved[i];
        }
        return Math.Sqrt(sum / (end - start));
    }

    static void VerifyRoundTrip() {
        Console.WriteLine("USTx round trip");
        var (project, track, part, note) = MakeProject("builtin.crystal-bell", "g12 B20 H8 A110 P88");
        var pitd = new UCurve(project.expressions[Ustx.PITD]) {
            xs = new List<int> { 0, 240, 480, 4000 },
            ys = new List<int> { 0, 70, 0, 0 },
        };
        part.curves.Add(pitd);
        note.SetExpression(project, track, "vel", new float?[] { 118 });
        project.ValidateFull();
        var path = Path.Combine(Root, "tooling", "verify", "roundtrip.ustx");
        Ustx.Save(path, project);
        var loaded = Ustx.Load(path);
        Check("track type saved and restored", loaded.tracks[2].TrackType == UTrackType.Instrument, loaded.tracks[2].TrackType.ToString());
        Check("instrument id saved and restored", loaded.tracks[2].InstrumentId == "builtin.crystal-bell", loaded.tracks[2].InstrumentId);
        Check("instrument flags saved and restored", loaded.tracks[2].InstrumentFlags == "g12 B20 H8 A110 P88", loaded.tracks[2].InstrumentFlags);
        Check("audio track type survives", loaded.tracks[0].TrackType == UTrackType.Audio);
        Check("vocal track type survives", loaded.tracks[1].TrackType == UTrackType.Vocal);
        var loadedPart = loaded.parts.OfType<UVoicePart>().FirstOrDefault(p => p.trackNo == 2);
        var loadedNote = loadedPart?.notes.FirstOrDefault();
        Check("note and pitch points survive", loadedNote != null && loadedNote.pitch.data.Count >= 2);
        Check("drawn pitch curve survives", loadedPart != null && loadedPart.curves.Any(c => c.abbr == Ustx.PITD && c.xs.Count > 0));
        Check("note expression survives", loadedNote != null && loadedNote.phonemeExpressions.Any(e => e.abbr == "vel" && Math.Abs(e.value - 118) < 0.01f));
        loadedNote?.SetExpression(loaded, loaded.tracks[2], "vel", new float?[] { 118 });
        InstrumentRenderer.TryRenderPart(loaded, loaded.tracks[2], loadedPart!, out var loadedAudio);
        InstrumentRenderer.TryRenderPart(project, track, part, out var originalAudio);
        Check("round-tripped instrument renders identically", SameSamples(loadedAudio.Pcm, originalAudio.Pcm), $"{loadedAudio.Pcm.Length} samples");
    }

    // ------------------------------------------------------------------- demo

    static void CreateDemo() {
        Console.WriteLine("Demo project");
        var demoDir = Path.Combine(Root, "demo");
        var audioDir = Path.Combine(demoDir, "audio");
        Directory.CreateDirectory(audioDir);
        var backing = Path.Combine(audioDir, "opendaw-demo-backing.wav");
        WriteBackingTrack(backing);

        var project = Ustx.Create();
        project.name = "OpenDaw Demo";
        project.comment = "Three track kinds 閳?Audio, Vocal, Instrument 閳?with a synth arrangement, note-block pitch points, drawn PITD/DYN curves and flags. Select a singer on Vocal 1 to add vocals.";
        project.outputDir = "Render";
        project.tracks[0].TrackName = "Backing Loop";
        project.tracks[1].TrackName = "Vocal 1";
        project.tracks[2].TrackName = "Velvet EP Chords";
        project.tracks[2].InstrumentId = "builtin.velvet-ep";
        project.tracks[2].InstrumentFlags = "g6 B10 P88";

        var bassTrack = new UTrack(project) {
            TrackName = "Sub Bass",
            TrackNo = 3,
            TrackType = UTrackType.Instrument,
            TrackColor = "Purple",
            InstrumentId = "builtin.sub-bass",
            InstrumentFlags = "g-8 H15 P90",
        };
        project.tracks.Add(bassTrack);
        var bellTrack = new UTrack(project) {
            TrackName = "Crystal Bell",
            TrackNo = 4,
            TrackType = UTrackType.Instrument,
            TrackColor = "Red",
            InstrumentId = "builtin.crystal-bell",
            InstrumentFlags = "B18 P86",
        };
        project.tracks.Add(bellTrack);

        // Audio part on the Audio track.
        var wave = new UWavePart { FilePath = backing, trackNo = 0, position = 0 };
        wave.Load(project);
        project.parts.Add(wave);

        // Velvet EP chords + melody on the first Instrument track.
        var ep = new UVoicePart { trackNo = 2, position = 0, Duration = 7680, name = "EP Chords" };
        project.parts.Add(ep);
        int[][] chords = {
            new[] { 60, 64, 67, 71 }, // Cmaj7
            new[] { 57, 60, 64, 67 }, // Am7
            new[] { 53, 57, 60, 64 }, // Fmaj7
            new[] { 55, 59, 62, 65 }, // G7
        };
        for (int bar = 0; bar < 4; ++bar) {
            foreach (int tone in chords[bar]) {
                AddNote(project, ep, tone, bar * 1920, 1780, 72, pad: true);
            }
        }
        // A simple melody with a direct pitch-point bend on its first note.
        var melody = new (int tone, int pos, int dur)[] {
            (76, 0, 480), (79, 480, 480), (76, 960, 480), (72, 1440, 480),
            (74, 1920, 720), (76, 2640, 480), (72, 3120, 480), (69, 3600, 480),
            (72, 4080, 720), (76, 4800, 480), (79, 5280, 480), (81, 5760, 720),
            (79, 6720, 480), (76, 7200, 480),
        };
        foreach (var (tone, pos, dur) in melody) {
            var note = AddNote(project, ep, tone, pos, dur, 106, pad: false);
            if (pos == 0) {
                // Direct on-block pitch points: hold, bend up about 1.2 semitones, settle.
                note.pitch.snapFirst = false;
                note.pitch.data.Clear();
                note.pitch.AddPoint(new PitchPoint(0, 0, PitchPointShape.io));
                note.pitch.AddPoint(new PitchPoint(240, 0, PitchPointShape.io));
                note.pitch.AddPoint(new PitchPoint(390, 12, PitchPointShape.io));
                note.pitch.AddPoint(new PitchPoint(500, 0, PitchPointShape.io));
            }
        }
        // Drawn PITD curve on the EP part: a gentle scoop at the start of bar 1.
        var epPitd = new UCurve(project.expressions[Ustx.PITD]) {
            xs = new List<int> { 0, 120, 240, 480, 7680 },
            ys = new List<int> { -60, 0, 20, 0, 0 },
        };
        ep.curves.Add(epPitd);
        // Drawn DYN curve: dip in the middle of the phrase, swell at the end.
        var epDyn = new UCurve(project.expressions[Ustx.DYN]) {
            xs = new List<int> { 0, 1920, 3840, 5760, 7680 },
            ys = new List<int> { -10, -30, -20, 0, -60 },
        };
        ep.curves.Add(epDyn);

        // Sub Bass: one root per bar plus a pickup on beat 3.
        var bass = new UVoicePart { trackNo = 3, position = 0, Duration = 7680, name = "Bass" };
        project.parts.Add(bass);
        int[] roots = { 36, 33, 29, 31 };
        for (int bar = 0; bar < 4; ++bar) {
            AddNote(project, bass, roots[bar], bar * 1920, 900, 112, pad: false);
            AddNote(project, bass, roots[bar], bar * 1920 + 960, 780, 100, pad: false);
            AddNote(project, bass, roots[bar] + 12, bar * 1920 + 1680, 220, 86, pad: false);
        }
        bass.curves.Add(new UCurve(project.expressions[Ustx.PITD]) {
            xs = new List<int> { 0, 4000 },
            ys = new List<int> { 0, 0 },
        });

        // Crystal Bell arpeggio.
        var bell = new UVoicePart { trackNo = 4, position = 0, Duration = 7680, name = "Bell Arp" };
        project.parts.Add(bell);
        for (int bar = 0; bar < 4; ++bar) {
            int[] arp = { chords[bar][0] + 24, chords[bar][2] + 24, chords[bar][1] + 24, chords[bar][3] + 24 };
            for (int step = 0; step < 8; ++step) {
                int tone = arp[step % arp.Length] + (step >= 4 ? 12 : 0);
                AddNote(project, bell, tone, bar * 1920 + step * 240, 230, 82, pad: false);
            }
        }

        // Make sure one note carries a note-level expression too.
        var firstEp = ep.notes.FirstOrDefault(n => n.tone == 60);
        if (firstEp != null) {
            firstEp.SetExpression(project, project.tracks[2], "vel", new float?[] { 66 });
        }

        project.ValidateFull();
        var ustxPath = Path.Combine(demoDir, "OpenDaw-Demo.ustx");
        Ustx.Save(ustxPath, project);

        // Reload and verify the demo is structurally sound and playable.
        var loaded = Ustx.Load(ustxPath);
        Check("demo has 5 tracks (audio, vocal, 3 instruments)",
            loaded.tracks.Count == 5
            && loaded.tracks[0].TrackType == UTrackType.Audio
            && loaded.tracks[1].TrackType == UTrackType.Vocal
            && loaded.tracks.Skip(2).All(t => t.TrackType == UTrackType.Instrument));
        Check("demo audio part loads", loaded.parts.OfType<UWavePart>().Any(p => p.LoadedFile()));
        Check("demo has EP / bass / bell parts", loaded.parts.OfType<UVoicePart>().Count(p => p.notes.Count > 0) == 3);
        foreach (var t in loaded.tracks.Where(t => t.TrackType == UTrackType.Instrument)) {
            var part = loaded.parts.OfType<UVoicePart>().FirstOrDefault(p => p.trackNo == t.TrackNo);
            var audio = new InstrumentPartAudio();
            bool ok = part != null && InstrumentRenderer.TryRenderPart(loaded, t, part, out audio);
            Check($"demo instrument '{t.TrackName}' renders", ok, part != null ? $"{part.notes.Count} notes" : "missing part");
            if (ok) {
                WriteWav(Path.Combine(Root, "tooling", "verify", $"demo_{t.TrackNo}.wav"), audio.Pcm);
            }
        }
        Console.WriteLine($"  demo project: {ustxPath}");
        Console.WriteLine($"  demo audio:   {backing}");
    }

    // ---------------------------------------------------------------- helpers

    static (UProject project, UTrack track, UVoicePart part, UNote note) MakeProject(string instrumentId, string flags) {
        var project = Ustx.Create();
        var track = project.tracks[2];
        track.TrackType = UTrackType.Instrument;
        track.InstrumentId = instrumentId;
        track.InstrumentFlags = flags;
        var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Test" };
        var note = project.CreateNote(60, 0, 960);
        note.lyric = "a";
        part.notes.Add(note);
        project.parts.Add(part);
        project.ValidateFull();
        return (project, track, part, note);
    }

    static UNote AddNote(UProject project, UVoicePart part, int tone, int pos, int dur, float velocity, bool pad) {
        var note = project.CreateNote(tone, pos, dur);
        note.lyric = MusicMath.GetToneName(tone);
        note.pitch.snapFirst = false;
        if (pad) {
            note.pitch.data.Clear();
            note.pitch.AddPoint(new PitchPoint(0, 0, PitchPointShape.io));
            note.pitch.AddPoint(new PitchPoint(20, 0, PitchPointShape.io));
            note.pitch.AddPoint(new PitchPoint(40, 0, PitchPointShape.io));
        }
        part.notes.Add(note);
        if (velocity > 0) {
            note.SetExpression(project, project.tracks[part.trackNo], "vel", new float?[] { velocity });
        }
        return note;
    }

    static double Rms(float[] pcm, double startMs, double endMs) {
        int start = Math.Clamp((int)(startMs * Sr / 1000.0), 0, pcm.Length);
        int end = Math.Clamp((int)(endMs * Sr / 1000.0), start, pcm.Length);
        if (end <= start) {
            return 0;
        }
        double sum = 0;
        for (int i = start; i < end; ++i) {
            sum += pcm[i] * pcm[i];
        }
        return Math.Sqrt(sum / (end - start));
    }

    static bool SameSamples(float[] a, float[] b) {
        if (a.Length != b.Length) {
            return false;
        }
        for (int i = 0; i < a.Length; ++i) {
            if (a[i] != b[i]) {
                return false;
            }
        }
        return true;
    }

    /// <summary>Autocorrelation fundamental estimate over a window.</summary>
    static double EstimateFrequency(float[] pcm, double startSec, double endSec) {
        int start = Math.Clamp((int)(startSec * Sr), 0, pcm.Length);
        int end = Math.Clamp((int)(endSec * Sr), start, pcm.Length);
        int n = end - start;
        if (n < 2048) {
            return 0;
        }
        int minLag = Sr / 1200;
        int maxLag = Math.Min(n / 2, Sr / 60);
        double best = double.NegativeInfinity;
        int bestLag = minLag;
        double energy0 = 0;
        for (int i = 0; i < n - maxLag; ++i) {
            energy0 += pcm[start + i] * pcm[start + i];
        }
        for (int lag = minLag; lag <= maxLag; ++lag) {
            double corr = 0;
            double energy = 0;
            for (int i = 0; i < n - maxLag; ++i) {
                double x = pcm[start + i];
                double y = pcm[start + i + lag];
                corr += x * y;
                energy += y * y;
            }
            double normalized = corr / Math.Sqrt(Math.Max(1e-12, energy0 * energy));
            // Prefer the first strong peak, which is the fundamental, not a multiple.
            if (normalized > 0.92 && lag > minLag + 2) {
                return (double)Sr / lag;
            }
            if (normalized > best) {
                best = normalized;
                bestLag = lag;
            }
        }
        return (double)Sr / bestLag;
    }

    /// <summary>Crude high-band energy via first difference.</summary>
    static double HighBandEnergy(float[] pcm, double startMs, double endMs) {
        int start = Math.Clamp((int)(startMs * Sr / 1000.0), 1, pcm.Length);
        int end = Math.Clamp((int)(endMs * Sr / 1000.0), start, pcm.Length);
        double sum = 0;
        for (int i = start; i < end; ++i) {
            double d = pcm[i] - pcm[i - 1];
            sum += d * d;
        }
        return Math.Sqrt(sum / Math.Max(1, end - start));
    }

    static void WriteWav(string path, float[] mono) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        int dataBytes = mono.Length * 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataBytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Sr);
        writer.Write(Sr * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataBytes);
        foreach (var sample in mono) {
            short s = (short)Math.Clamp((int)Math.Round(sample * 32767f), short.MinValue, short.MaxValue);
            writer.Write(s);
        }
    }

    /// <summary>A short drum + pad backing loop for the audio track of the demo.</summary>
    static void WriteBackingTrack(string path) {
        int total = Sr * 8;
        var buffer = new float[total];
        double bpm = 120;
        double beatSec = 60 / bpm;
        uint rng = 0x1234567u;
        float Noise() {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng / (float)uint.MaxValue) * 2 - 1;
        }
        // Soft pad chord (C - Am - F - G), low level so the instruments sit on top.
        int[][] chords = { new[] { 60, 64, 67 }, new[] { 57, 60, 64 }, new[] { 53, 57, 60 }, new[] { 55, 59, 62 } };
        for (int bar = 0; bar < 4; ++bar) {
            int barStart = (int)(bar * 4 * beatSec * Sr);
            int barEnd = Math.Min(total, (int)((bar + 1) * 4 * beatSec * Sr));
            for (int i = barStart; i < barEnd; ++i) {
                double t = (i - barStart) / (double)Sr;
                double env = Math.Min(1, t / 0.35) * Math.Min(1, (barEnd - i) / (double)Sr / 0.35);
                double v = 0;
                foreach (int tone in chords[bar]) {
                    double f = 440 * Math.Pow(2, (tone - 69) / 12.0);
                    v += Math.Sin(2 * Math.PI * f * t) * 0.05 + Math.Sin(2 * Math.PI * f * 2 * t) * 0.012;
                }
                buffer[i] += (float)(v * env * 0.8);
            }
        }
        // Kick on every beat, snare on 2 and 4, closed hat on the off-beats.
        for (int beat = 0; beat < 16; ++beat) {
            int start = (int)(beat * beatSec * Sr);
            int beatInBar = beat % 4;
            // Kick
            for (int i = 0; i < Sr / 4 && start + i < total; ++i) {
                double t = i / (double)Sr;
                double f = 62 * Math.Exp(-t * 34) + 42;
                double env = Math.Exp(-t * 16);
                buffer[start + i] += (float)(Math.Sin(2 * Math.PI * f * t) * env * 0.32);
            }
            // Snare
            if (beatInBar == 1 || beatInBar == 3) {
                for (int i = 0; i < Sr / 5 && start + i < total; ++i) {
                    double t = i / (double)Sr;
                    double env = Math.Exp(-t * 28);
                    buffer[start + i] += (float)((Noise() * 0.7 + Math.Sin(2 * Math.PI * 180 * t) * 0.4) * env * 0.2);
                }
            }
            // Hat
            int hatStart = start + (int)(beatSec * 0.5f * Sr);
            for (int i = 0; i < Sr / 30 && hatStart + i < total; ++i) {
                double t = i / (double)Sr;
                buffer[hatStart + i] += (float)(Noise() * Math.Exp(-t * 90) * 0.07);
            }
        }
        // Normalize to a comfortable level.
        float peak = 0;
        foreach (var s in buffer) peak = Math.Max(peak, Math.Abs(s));
        if (peak > 0.9f) {
            for (int i = 0; i < buffer.Length; ++i) buffer[i] *= 0.9f / peak;
        }
        WriteWav(path, buffer);
    }
}

internal static class UWavePartExtensions {
    public static bool LoadedFile(this UWavePart part) {
        return !string.IsNullOrEmpty(part.FilePath) && File.Exists(part.FilePath);
    }
}
