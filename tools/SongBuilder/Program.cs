using System.Collections.Concurrent;
using System.Text;
using NAudio.Wave;
using OpenUtau.Api;
using OpenUtau.Classic;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Render;
using OpenUtau.Core.SignalChain;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using OpenUtau.Plugin.Builtin;

// Builds "Dawn Guitar", a short OpenDaw song:
//   Audio      Drums (rendered loop)
//   Vocal      whisper (Japanese CVVC, Worldline-R)
//   Instrument SONFORM Facet VST3 (electric guitar)
//   Instrument TimGM6mb SF2 (piano)
//   Instrument Dexed VST3 (pad)
//   Instrument Sub Bass + Crystal Bell (built-in)
// It saves demo/OpenDaw-Song.ustx, writes the stems and the full mixdown.

sealed class PumpContext : SynchronizationContext {
    readonly BlockingCollection<(SendOrPostCallback cb, object? state)> queue = new();
    public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));
    public override void Send(SendOrPostCallback d, object? state) => Post(d, state);
    public int Pump(Func<bool> until, int timeoutMs) {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int runs = 0;
        while (!until() && sw.ElapsedMilliseconds < timeoutMs) {
            if (queue.TryTake(out var item, 30)) { item.cb(item.state); runs++; }
        }
        return runs;
    }
}

static class SongBuilder {
    const int Sr = 44100;
    const int SongBars = 16;
    const int BarTicks = 1920;
    const int EighthTicks = 240;
    const int SongTicks = SongBars * BarTicks;
    const string Root = @"D:\ec\OpenDaw";
    const string SingerRoot = @"D:\ec\AAAAAutau\OpenUtau\Singers";
    static readonly string DemoDir = Path.Combine(Root, "demo");
    static readonly string AudioDir = Path.Combine(DemoDir, "audio");
    static readonly string DrumsWav = Path.Combine(AudioDir, "opendaw-song-drums.wav");
    static readonly string ProjectPath = Path.Combine(DemoDir, "OpenDaw-Song.ustx");
    static readonly string MixWav = Path.Combine(DemoDir, "OpenDaw-Song.wav");
    static readonly string StemsDir = Path.Combine(DemoDir, "stems");

    static readonly int[][] GuitarChords = {
        new[] { 48, 52, 55, 60, 64, 67 },
        new[] { 45, 52, 57, 60, 64, 69 },
        new[] { 41, 48, 53, 57, 60, 65 },
        new[] { 43, 50, 55, 59, 62, 67 },
    };
    static readonly int[] GuitarPattern = { 0, 2, 1, 3, 2, 4, 3, 5 };
    static readonly int[][] PianoChords = {
        new[] { 60, 64, 67, 72 },
        new[] { 57, 60, 64, 69 },
        new[] { 53, 57, 60, 65 },
        new[] { 55, 59, 62, 67 },
    };
    static readonly int[] PianoArp = { 0, 1, 2, 3, 2, 1, 2, 3 };
    static readonly int[][] DexedChords = {
        new[] { 48, 52, 55, 60 },
        new[] { 45, 52, 57, 60 },
        new[] { 41, 48, 53, 57 },
        new[] { 43, 50, 55, 59 },
    };
    static readonly int[] BassRoots = { 36, 33, 29, 31 };

    static readonly int[] VocalLineStart = { 4 * BarTicks, 6 * BarTicks, 8 * BarTicks, 10 * BarTicks };
    // Japanese lyrics, kana only. Whisper is a Japanese CVVC bank: no "wo", "long vowel" or "small tsu" aliases, so those are avoided.
    static readonly string[] VocalLyrics = {
        "\u3088\u3042\u3051\u306e\u305d\u3089\u306b\u3046\u305f\u304c\u3072\u3073\u304f", // yoake no sora ni uta ga hibiku
        "\u304d\u307f\u306e\u3053\u3048\u304c\u3053\u3053\u306b\u3068\u3069\u304f",         // kimi no koe ga koko ni todoku
        "\u307b\u3057\u304c\u304d\u3048\u308b\u307e\u3067\u3046\u305f\u3046\u3088",         // hoshi ga kieru made utau yo
        "\u308f\u3059\u308c\u306a\u3044\u3067\u3053\u306e\u3053\u3048",                   // wasurenaide kono koe
    };
    static readonly int[][] VocalMelody = {
        new[] { 67, 67, 69, 71, 69, 67, 64, 64, 67, 69, 71, 69, 67 },
        new[] { 69, 69, 71, 72, 71, 69, 67, 67, 69, 71, 69, 67 },
        new[] { 69, 69, 71, 72, 71, 69, 67, 64, 64, 67, 69, 67 },
        new[] { 69, 69, 67, 64, 67, 69, 67, 64, 67, 64 },
    };
    static readonly int[][] VocalRhythm = {
        new[] { 1, 1, 1, 1, 1, 1, 2, 1, 1, 1, 1, 1, 2 },
        new[] { 1, 1, 1, 1, 1, 2, 1, 1, 1, 1, 1, 2 },
        new[] { 1, 1, 1, 1, 1, 1, 1, 2, 1, 1, 1, 2 },
        new[] { 1, 1, 1, 1, 1, 2, 1, 1, 1, 2 },
    };

    public static int Main(string[] args) {
        Console.OutputEncoding = new UTF8Encoding(false);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var ctx = new PumpContext();
        SynchronizationContext.SetSynchronizationContext(ctx);
        Preferences.Default.AdditionalSingerPath = SingerRoot;
        ToolsManager.Inst.Initialize();
        DocManager.Inst.Initialize(Thread.CurrentThread, TaskScheduler.FromCurrentSynchronizationContext());
        DocManager.Inst.PostOnUIThread = action => ctx.Post(_ => action(), null);
        SingerManager.Inst.Initialize();
        InstrumentManager.Inst.Refresh();
        // The builder keeps its own data directory next to its binaries. Copy the
        // three demo instruments from the source tree when they are not there yet,
        // so the documented `dotnet run` command works after a clean build.
        EnsureInstruments();
        var singer = SingerManager.Inst.GetSinger("whisper");
        if (singer == null || !singer.Found) {
            Console.Error.WriteLine("whisper singer not found under " + SingerRoot);
            return 1;
        }
        string sonformId = "vst3:vst3/sonform facet.vst3";
        string dexedId = "vst3:vst3/dexed.vst3";
        string sf2Id = "sf2:soundfonts/timgm6mb.sf2";
        foreach (var id in new[] { sonformId, dexedId, sf2Id }) {
            if (!InstrumentManager.Inst.Instruments.Any(i => i.Id == id && i.IsPlayable)) {
                Console.Error.WriteLine("instrument missing or not playable: " + id);
                return 1;
            }
        }
        Directory.CreateDirectory(AudioDir);
        Directory.CreateDirectory(StemsDir);
        WriteDrumsWav(DrumsWav);
        var project = BuildProject(singer);
        Ustx.Save(ProjectPath, project);
        Console.WriteLine("saved " + ProjectPath);
        Console.WriteLine("drums " + DrumsWav);
        return RenderAndReport(ctx);
    }

    static void EnsureInstruments() {
        var manager = InstrumentManager.Inst;
        void Ensure(string id, params string[] sourceFolders) {
            if (manager.Instruments.Any(i => i.Id == id && i.IsPlayable)) {
                return;
            }
            foreach (var folder in sourceFolders) {
                var path = Path.Combine(Root, folder);
                if (Directory.Exists(path)) {
                    try {
                        manager.InstallInstruments(path);
                    } catch (Exception e) {
                        Console.Error.WriteLine($"instrument install from {folder} failed: {e.Message}");
                    }
                }
            }
        }
        Ensure("vst3:vst3/sonform facet.vst3", "tools/sonform-0.4.0");
        Ensure("vst3:vst3/dexed.vst3", "tools/vsttest/dexed");
        Ensure("sf2:soundfonts/timgm6mb.sf2", "tools/vsttest/sf2");
        manager.Refresh();
    }

    // ------------------------------------------------------------------ song

    static UProject BuildProject(USinger singer) {
        var project = Ustx.Create();
        project.name = "\u591c\u660e\u3051\u306e\u30ae\u30bf\u30fc / Dawn Guitar";
        project.comment = "OpenDaw short song: drums audio loop, whisper (Japanese CVVC, Worldline-R) vocal, SONFORM Facet VST3 electric guitar, TimGM6mb SF2 piano, Dexed VST3 pad, Sub Bass and Crystal Bell. 120 BPM, 16 bars, C - Am - F - G.";
        project.outputDir = "Render";

        var audioTrack = project.tracks[0];
        audioTrack.TrackName = "Drums (Audio)";
        audioTrack.TrackColor = "Green";
        audioTrack.TrackType = UTrackType.Audio;
        audioTrack.Volume = -3;
        audioTrack.Pan = 0;

        var vocalTrack = project.tracks[1];
        vocalTrack.TrackName = "Vocal \u00b7 whisper (\u65e5\u672c\u8a9e)";
        vocalTrack.TrackColor = "Blue";
        vocalTrack.TrackType = UTrackType.Vocal;
        vocalTrack.Singer = singer;
        vocalTrack.Phonemizer = new JapaneseCVVCPhonemizer();
        vocalTrack.RendererSettings.renderer = Renderers.WORLDLINE_R;
        vocalTrack.Volume = 3;
        vocalTrack.Pan = 0;

        var guitarTrack = project.tracks[2];
        guitarTrack.TrackName = "Guitar \u00b7 SONFORM Facet";
        guitarTrack.TrackColor = "Orange";
        guitarTrack.TrackType = UTrackType.Instrument;
        guitarTrack.InstrumentId = "vst3:vst3/sonform facet.vst3";
        guitarTrack.InstrumentFlags = "";
        guitarTrack.Volume = 0;
        guitarTrack.Pan = -18;

        AddTrack(project, 3, "Piano \u00b7 TimGM6mb (SF2)", "Light Blue", "sf2:soundfonts/timgm6mb.sf2", "", 0, 16);
        AddTrack(project, 4, "Pad \u00b7 Dexed (VST3)", "Pink", "vst3:vst3/dexed.vst3", "", -8, 30);
        AddTrack(project, 5, "Bass \u00b7 Sub Bass", "Purple", "builtin.sub-bass", "g-8 H10 P92", -9, 0);
        AddTrack(project, 6, "Bell \u00b7 Crystal Bell", "Red", "builtin.crystal-bell", "B18 P86", -4, -28);

        // Audio: rendered drums loop.
        var wave = new UWavePart { FilePath = DrumsWav, trackNo = 0, position = 0 };
        wave.Load(project);
        project.parts.Add(wave);

        // Vocal: whisper sings four Japanese lines over bars 5-12.
        var vocalPart = new UVoicePart { trackNo = 1, position = 0, Duration = SongTicks, name = "Vocal \u00b7 \u3088\u3042\u3051\u306e\u30ae\u30bf\u30fc" };
        for (int line = 0; line < VocalLyrics.Length; ++line) {
            string text = VocalLyrics[line];
            int[] melody = VocalMelody[line];
            int[] rhythm = VocalRhythm[line];
            if (text.Length != melody.Length || text.Length != rhythm.Length) {
                throw new InvalidOperationException($"vocal line {line}: text={text.Length} melody={melody.Length} rhythm={rhythm.Length}");
            }
            int tick = 0;
            for (int i = 0; i < text.Length; ++i) {
                int dur = rhythm[i] * EighthTicks;
                var note = project.CreateNote(melody[i], VocalLineStart[line] + tick, dur);
                note.lyric = text[i].ToString();
                vocalPart.notes.Add(note);
                tick += dur;
            }
        }
        project.parts.Add(vocalPart);

        // Guitar: Sonform Facet, eighth-note arpeggios, C - Am - F - G.
        var guitarPart = new UVoicePart { trackNo = 2, position = 0, Duration = SongTicks, name = "Guitar Arp" };
        for (int bar = 0; bar < SongBars; ++bar) {
            int[] tones = GuitarChords[bar % 4];
            for (int step = 0; step < 8; ++step) {
                int tone = tones[GuitarPattern[step]];
                int pos = bar * BarTicks + step * EighthTicks;
                int dur = step == 0 ? 880 : 280;
                float vel = step == 0 ? 112 : (step % 4 == 2 ? 100 : 94);
                AddNote(project, guitarPart, tone, pos, dur, vel);
            }
        }
        project.parts.Add(guitarPart);

        // Piano (SF2, bank 0 / program 0): intro/outro arpeggios, verse chords.
        var pianoPart = new UVoicePart { trackNo = 3, position = 0, Duration = SongTicks, name = "Piano" };
        for (int bar = 0; bar < SongBars; ++bar) {
            int[] chord = PianoChords[bar % 4];
            if (bar >= 4 && bar <= 11) {
                foreach (int tone in chord) {
                    AddNote(project, pianoPart, tone, bar * BarTicks, 860, 82);
                    AddNote(project, pianoPart, tone + 12, bar * BarTicks + 960, 860, 68);
                }
            } else {
                for (int step = 0; step < 8; ++step) {
                    int tone = chord[PianoArp[step]];
                    int pos = bar * BarTicks + step * EighthTicks;
                    AddNote(project, pianoPart, tone + 12, pos, 420, step % 4 == 0 ? 78 : 66);
                }
            }
        }
        project.parts.Add(pianoPart);

        // Dexed (VST3): sustained pad chords, one bar each.
        var padPart = new UVoicePart { trackNo = 4, position = 0, Duration = SongTicks, name = "Dexed Pad" };
        for (int bar = 0; bar < SongBars; ++bar) {
            foreach (int tone in DexedChords[bar % 4]) {
                AddNote(project, padPart, tone, bar * BarTicks, 1840, 58);
            }
        }
        project.parts.Add(padPart);

        // Sub Bass (built-in): whole roots in intro/outro, root-octave groove in verse.
        var bassPart = new UVoicePart { trackNo = 5, position = 0, Duration = SongTicks, name = "Bass" };
        for (int bar = 0; bar < SongBars; ++bar) {
            int root = BassRoots[bar % 4];
            int b = bar * BarTicks;
            if (bar < 4 || bar >= 12) {
                AddNote(project, bassPart, root, b, 1760, 108);
                AddNote(project, bassPart, root, b + 1440, 240, 88);
            } else {
                AddNote(project, bassPart, root, b, 900, 112);
                AddNote(project, bassPart, root, b + 960, 420, 104);
                AddNote(project, bassPart, root + 12, b + 1440, 200, 96);
                AddNote(project, bassPart, root, b + 1680, 220, 92);
            }
        }
        project.parts.Add(bassPart);

        // Crystal Bell (built-in): intro and outro hook.
        var bellPart = new UVoicePart { trackNo = 6, position = 0, Duration = SongTicks, name = "Bell Hook" };
        for (int bar = 0; bar < SongBars; ++bar) {
            if (bar >= 4 && bar <= 11) {
                continue;
            }
            int[] chord = PianoChords[bar % 4];
            for (int step = 0; step < 8; ++step) {
                int tone = chord[PianoArp[step]] + 24;
                int pos = bar * BarTicks + step * EighthTicks;
                AddNote(project, bellPart, tone, pos, 230, step % 4 == 0 ? 84 : 72);
            }
        }
        project.parts.Add(bellPart);

        project.ValidateFull();
        return project;
    }

    static UTrack AddTrack(UProject project, int no, string name, string color, string instrumentId, string flags, double volume, double pan) {
        var track = new UTrack(project) {
            TrackNo = no,
            TrackName = name,
            TrackColor = color,
            TrackType = UTrackType.Instrument,
            InstrumentId = instrumentId,
            InstrumentFlags = flags,
            Volume = volume,
            Pan = pan,
        };
        project.tracks.Add(track);
        return track;
    }

    static UNote AddNote(UProject project, UVoicePart part, int tone, int pos, int dur, float velocity) {
        var note = project.CreateNote(tone, pos, dur);
        note.lyric = MusicMath.GetToneName(tone);
        note.pitch.snapFirst = false;
        part.notes.Add(note);
        if (velocity > 0) {
            note.SetExpression(project, project.tracks[part.trackNo], "vel", new float?[] { velocity });
        }
        return note;
    }

    // ------------------------------------------------------------- rendering

    static int RenderAndReport(PumpContext ctx) {
        var loaded = Ustx.Load(ProjectPath);
        DocManager.Inst.ExecuteCmd(new LoadProjectNotification(loaded));
        loaded.ValidateFull();
        var vocalPart = loaded.parts.OfType<UVoicePart>().First(p => p.trackNo == 1);
        var vocalTrack = loaded.tracks[1];
        Console.WriteLine($"loaded: tracks={loaded.tracks.Count} parts={loaded.parts.Count} singer=[{vocalTrack.Singer?.Name}] found={vocalTrack.Singer?.Found} phonemizer=[{vocalTrack.Phonemizer?.GetType().Name}] renderer=[{vocalTrack.RendererSettings.renderer}]");
        int runs = ctx.Pump(() => vocalPart.phonemes.Count > 0 && vocalPart.renderPhrases.Count > 0, 30000);
        loaded.ValidateFull();
        runs += ctx.Pump(() => vocalPart.phonemes.Count > 0 && vocalPart.renderPhrases.Count > 0, 5000);
        Console.WriteLine($"vocal: notes={vocalPart.notes.Count} phonemes={vocalPart.phonemes.Count} phrases={vocalPart.renderPhrases.Count} pumped={runs}");
        var badPhonemes = vocalPart.phonemes.Where(p => p.ErrorException != null).ToList();
        var badNotes = vocalPart.notes.Where(n => n.Error || n.OverlapError).ToList();
        Console.WriteLine($"vocal errors: phonemes={badPhonemes.Count} notes={badNotes.Count}");
        foreach (var p in badPhonemes.Take(8)) {
            Console.WriteLine($"  phoneme error: {p.rawPhoneme} parent={p.Parent?.lyric} : {p.ErrorException?.Message}");
        }
        foreach (var n in badNotes.Take(8)) {
            Console.WriteLine($"  note error: {n.lyric} pos={n.position} overlap={n.OverlapError}");
        }
        if (vocalPart.phonemes.Count == 0 || vocalPart.renderPhrases.Count == 0 || badPhonemes.Count > 0 || badNotes.Count > 0) {
            Console.Error.WriteLine("vocal validation failed");
            return 2;
        }

        // Stems (pre-fader raw track sources, one per track, including the audio track).
        var engine = new RenderEngine(loaded);
        var planner = new MixPlanner();
        CancellationTokenSource cts = new();
        var trackMixes = engine.RenderTracks(TaskScheduler.Default, ref cts, planner);
        Console.WriteLine($"tracks rendered for stems: {trackMixes.Count}");
        for (int i = 0; i < trackMixes.Count; ++i) {
            if (trackMixes[i] == null) {
                Console.WriteLine($"  stem {i + 1}: null");
                continue;
            }
            var pcm = ReadSource(trackMixes[i]);
            string file = Path.Combine(StemsDir, $"{i + 1:00}-{Slug(loaded.tracks[i].TrackName)}.wav");
            WriteStereoWav(file, pcm);
            var (peak, rms, nonzero) = Stats(pcm);
            Console.WriteLine($"  stem {i + 1} {loaded.tracks[i].TrackName}: peak={peak:0.0000} rms={rms:0.0000} nonzero={nonzero} dur={pcm.Length / 2 / (double)Sr:0.00}s");
        }

        // Full mixdown with faders, pan and track volume.
        var engine2 = new RenderEngine(loaded);
        var planner2 = new MixPlanner();
        CancellationTokenSource cts2 = new();
        var result = engine2.RenderMixdown(TaskScheduler.Default, ref cts2, wait: true, applyMixFx: true, planner: planner2);
        var mixPcm = ReadSource(result.Item1);
        var (mixPeak, mixRms, mixNonzero) = Stats(mixPcm);
        Console.WriteLine($"MIX: samples={mixPcm.Length} dur={mixPcm.Length / 2 / (double)Sr:0.00}s peak={mixPeak:0.0000} rms={mixRms:0.0000} nonzero={mixNonzero}");
        if (mixNonzero == 0) {
            Console.Error.WriteLine("mix is silent");
            return 3;
        }
        if (mixPeak > 0.999) {
            Console.Error.WriteLine("mix clips; lower track volumes");
            return 4;
        }
        WriteStereoWav(MixWav, mixPcm);
        Console.WriteLine("wrote " + MixWav);
        return 0;
    }

    static string Slug(string s) {
        var sb = new StringBuilder();
        foreach (char c in s) {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-');
    }

    static float[] ReadSource(ISignalSource src, int maxSeconds = 45) {
        var list = new List<float>();
        var buf = new float[8192];
        int pos = 0;
        int max = Sr * maxSeconds * 2;
        int idle = 0;
        while (pos < max) {
            if (!src.IsReady(pos, buf.Length)) {
                if (++idle > 2000) break;
                Thread.Sleep(5);
                continue;
            }
            idle = 0;
            Array.Clear(buf);
            int n = src.Mix(pos, buf, 0, buf.Length);
            if (n <= pos) break;
            int m = Math.Min(n - pos, max - pos);
            for (int i = 0; i < m; ++i) list.Add(buf[i]);
            pos = n;
        }
        return list.ToArray();
    }

    static (float peak, double rms, int nonzero) Stats(float[] pcm) {
        float peak = 0;
        double sum = 0;
        int nonzero = 0;
        foreach (var v in pcm) {
            float a = Math.Abs(v);
            if (a > peak) peak = a;
            if (a > 1e-4f) nonzero++;
            sum += v * (double)v;
        }
        return (peak, pcm.Length == 0 ? 0 : Math.Sqrt(sum / pcm.Length), nonzero);
    }

    // ------------------------------------------------------------------ wav

    static void WriteStereoWav(string path, float[] interleaved) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        int dataBytes = interleaved.Length * 2;
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataBytes);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(Sr);
        w.Write(Sr * 2 * 2);
        w.Write((short)4);
        w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(dataBytes);
        foreach (var v in interleaved) {
            w.Write((short)Math.Clamp((int)Math.Round(v * 32767f), -32768, 32767));
        }
    }

    // ---------------------------------------------------------------- drums

    static void WriteDrumsWav(string path) {
        int total = (int)(Sr * 32.0);
        var left = new float[total];
        var right = new float[total];
        var rng = new Random(20261227);
        double beatSec = 0.5; // 120 BPM

        void AddKick(double startSec, float amp) {
            int start = (int)(startSec * Sr);
            double phase = 0;
            for (int i = 0; i < (int)(0.32 * Sr) && start + i < total; ++i) {
                double t = i / (double)Sr;
                double env = Math.Exp(-t / 0.085);
                double freq = 47 + 95 * Math.Exp(-t / 0.028);
                phase += 2 * Math.PI * freq / Sr;
                float s = (float)(Math.Sin(phase) * env * amp);
                left[start + i] += s;
                right[start + i] += s;
            }
        }
        void AddSnare(double startSec, float amp) {
            int start = (int)(startSec * Sr);
            double prev = 0;
            for (int i = 0; i < (int)(0.22 * Sr) && start + i < total; ++i) {
                double t = i / (double)Sr;
                double env = Math.Exp(-t / 0.075);
                double noise = rng.NextDouble() * 2 - 1;
                double hp = noise - prev;
                prev = noise;
                float s = (float)((hp * 0.7 + Math.Sin(2 * Math.PI * 185 * t) * 0.3) * env * amp);
                left[start + i] += s;
                right[start + i] += s;
            }
        }
        void AddHat(double startSec, float amp, double decay = 0.022) {
            int start = (int)(startSec * Sr);
            double prev = 0;
            double prev2 = 0;
            for (int i = 0; i < (int)(0.09 * Sr) && start + i < total; ++i) {
                double t = i / (double)Sr;
                double env = Math.Exp(-t / decay);
                double noise = rng.NextDouble() * 2 - 1;
                double hp = noise - 2 * prev + prev2;
                prev2 = prev;
                prev = noise;
                float s = (float)(hp * 0.35 * env * amp);
                left[start + i] += s * 0.85f;
                right[start + i] += s * 1.0f;
            }
        }
        void AddCrash(double startSec, float amp) {
            int start = (int)(startSec * Sr);
            double prev = 0;
            for (int i = 0; i < (int)(0.9 * Sr) && start + i < total; ++i) {
                double t = i / (double)Sr;
                double env = Math.Exp(-t / 0.28);
                double noise = rng.NextDouble() * 2 - 1;
                double hp = noise - prev;
                prev = noise;
                float s = (float)(hp * 0.32 * env * amp);
                left[start + i] += s * 0.8f;
                right[start + i] += s;
            }
        }

        for (int bar = 0; bar < SongBars; ++bar) {
            double t0 = bar * 4 * beatSec;
            // Hats on eighths, accents on beats.
            for (int eighth = 0; eighth < 8; ++eighth) {
                AddHat(t0 + eighth * beatSec * 0.5, eighth % 2 == 0 ? 0.55f : 0.36f);
            }
            // Kick: beats 1 and 3, with a syncopated pickup in the verse.
            AddKick(t0, 0.9f);
            AddKick(t0 + 2 * beatSec, 0.78f);
            if (bar >= 4) {
                AddKick(t0 + 2.5 * beatSec, 0.5f);
            }
            // Snare starts with the verse (bar 5).
            if (bar >= 4) {
                AddSnare(t0 + 1 * beatSec, 0.62f);
                AddSnare(t0 + 3 * beatSec, 0.68f);
                if (bar == 7 || bar == 11 || bar == 15) {
                    AddSnare(t0 + 3.5 * beatSec, 0.42f);
                    AddSnare(t0 + 3.75 * beatSec, 0.5f);
                }
            }
            if (bar == 0 || bar == 12) {
                AddCrash(t0, 0.75f);
            }
        }
        // Normalize and fade edges.
        float peak = 0;
        for (int i = 0; i < total; ++i) peak = Math.Max(peak, Math.Max(Math.Abs(left[i]), Math.Abs(right[i])));
        float gain = peak > 0 ? 0.66f / peak : 1;
        int fade = (int)(0.02 * Sr);
        for (int i = 0; i < total; ++i) {
            float g = gain;
            if (i < fade) g *= i / (float)fade;
            if (i > total - fade) g *= (total - i) / (float)fade;
            left[i] *= g;
            right[i] *= g;
        }
        var interleaved = new float[total * 2];
        for (int i = 0; i < total; ++i) {
            interleaved[i * 2] = left[i];
            interleaved[i * 2 + 1] = right[i];
        }
        WriteStereoWav(path, interleaved);
    }
}
