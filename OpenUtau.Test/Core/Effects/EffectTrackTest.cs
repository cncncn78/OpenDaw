using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Core;
using OpenUtau.Core.Effects;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Render;
using OpenUtau.Core.SignalChain;
using OpenUtau.Core.Ustx;
using UstxFormat = OpenUtau.Core.Format.Ustx;
using Xunit;

namespace OpenUtau.Test.Core.Effects {
    /// <summary>
    /// Effect tracks: empty new projects, effect model/undo/.odpx persistence,
    /// target scope, built-in serial chain processing and RenderEngine wiring for
    /// playback/export, plus target-required creation helper surface.
    /// </summary>
    public class EffectTrackTest {
        sealed class SineSource : ISignalSource {
            public bool IsReady(int position, int count) => true;
            public int Mix(int position, float[] buffer, int index, int count) {
                for (int i = 0; i < count; ++i) {
                    buffer[index + i] = (float)(Math.Sin((position + i) * 0.06) * 0.3);
                }
                return count;
            }
        }

        static UTrack AddEffectTrack(UProject project, int targetTrackNo, params string[] effectIds) {
            var effect = new UTrack("Effect " + (project.tracks.Count + 1)) {
                TrackNo = project.tracks.Count,
                TrackType = UTrackType.Effects,
                EffectTargetTrackNo = targetTrackNo,
            };
            foreach (var id in effectIds) {
                effect.EffectChain.Add(new UTrackEffect {
                    EffectId = id,
                    Name = EffectManager.Inst.Get(id)?.Name ?? id,
                });
            }
            project.tracks.Add(effect);
            return effect;
        }

        static (UProject project, UVoicePart part) BuildSynthProject() {
            var project = OpenUtau.Test.TestProject.Create();
            var track = project.tracks[2];
            track.InstrumentId = "builtin.nova-saw";
            track.InstrumentFlags = "g0 B10";
            var part = new UVoicePart { trackNo = 2, position = 0, Duration = 1920, name = "Lead" };
            part.notes.Add(project.CreateNote(60, 0, 960));
            project.parts.Add(part);
            project.ValidateFull();
            return (project, part);
        }

        static float[] MixFirst(UProject project, int frames, bool perTrack = false) {
            InstrumentRenderCache.Clear();
            var engine = new RenderEngine(project);
            var planner = new MixPlanner();
            var cts = new CancellationTokenSource();
            ISignalSource source;
            if (perTrack) {
                var tracks = engine.RenderTracks(TaskScheduler.Default, ref cts, planner);
                var target = tracks[2];
                Assert.NotNull(target);
                source = target!;
            } else {
                var result = engine.RenderMixdown(TaskScheduler.Default, ref cts, wait: true, applyMixFx: false, planner);
                source = result.Item1;
            }
            var buffer = new float[frames * 2];
            source.Mix(0, buffer, 0, buffer.Length);
            return buffer;
        }

        [Fact]
        public void EmptyNewProjectHasNoTracksAndEffectTrackPersists() {
            var empty = UstxFormat.Create();
            Assert.Empty(empty.tracks);

            var project = OpenUtau.Test.TestProject.Create();
            var effect = AddEffectTrack(project, 2, EffectManager.BuiltinEqId, EffectManager.BuiltinCompId);
            var dir = Path.Combine(Path.GetTempPath(), "opendaw-fx-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var path = Path.Combine(dir, "effects.odpx");
                Assert.True(UstxFormat.Save(path, project));
                var loaded = UstxFormat.Load(path);
                Assert.Equal(4, loaded.tracks.Count);
                var loadedFx = loaded.tracks[3];
                Assert.Equal(UTrackType.Effects, loadedFx.TrackType);
                Assert.Equal(2, loadedFx.EffectTargetTrackNo);
                Assert.Equal(new[] { EffectManager.BuiltinEqId, EffectManager.BuiltinCompId },
                    loadedFx.EffectChain.Select(e => e.EffectId).ToArray());
                Assert.True(loadedFx.IsEffects);

                var cmd = new TrackChangeEffectSettingsCommand(project, effect, 1, new[] {
                    new UTrackEffect { EffectId = EffectManager.BuiltinReverbId, Name = "Reverb" },
                });
                cmd.Execute();
                Assert.Equal(1, effect.EffectTargetTrackNo);
                Assert.Equal(EffectManager.BuiltinReverbId, effect.EffectChain.Single().EffectId);
                cmd.Unexecute();
                Assert.Equal(2, effect.EffectTargetTrackNo);
                Assert.Equal(2, effect.EffectChain.Count);
            } finally {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void EffectTargetScopeExcludesEffectTracks() {
            var project = UstxFormat.Create();
            var audio = new UTrack("Audio") { TrackNo = 0, TrackType = UTrackType.Audio };
            var vocal = new UTrack("Vocal") { TrackNo = 1, TrackType = UTrackType.Vocal };
            var inst = new UTrack("Inst") { TrackNo = 2, TrackType = UTrackType.Instrument };
            var fx = new UTrack("FX") { TrackNo = 3, TrackType = UTrackType.Effects, EffectTargetTrackNo = 0 };
            fx.EffectChain.Add(new UTrackEffect { EffectId = EffectManager.BuiltinEqId, Name = "EQ" });
            project.tracks.AddRange(new[] { audio, vocal, inst, fx });
            Assert.True(EffectChainBuilder.IsValidTarget(audio));
            Assert.True(EffectChainBuilder.IsValidTarget(vocal));
            Assert.True(EffectChainBuilder.IsValidTarget(inst));
            Assert.False(EffectChainBuilder.IsValidTarget(fx));

            var source = new SineSource();
            // Effect track targeting the effect track is ignored (no chaining onto effect tracks).
            var fx2 = new UTrack("FX2") { TrackNo = 4, TrackType = UTrackType.Effects, EffectTargetTrackNo = 3 };
            fx2.EffectChain.Add(new UTrackEffect { EffectId = EffectManager.BuiltinEqId, Name = "EQ" });
            project.tracks.Add(fx2);
            Assert.Same(source, EffectChainBuilder.Wrap(source, project, 3));

            // Disabled chain / muted effect track / no target are bypassed by identity.
            Assert.Same(source, EffectChainBuilder.Wrap(source, project, 2));
            fx.Muted = true;
            Assert.Same(source, EffectChainBuilder.Wrap(source, project, 0));
            fx.Muted = false;
            fx.EffectChain[0].Enabled = false;
            Assert.Same(source, EffectChainBuilder.Wrap(source, project, 0));
        }

        [Fact]
        public void BuiltinSerialChainChangesAudioAndBypassIsIdentity() {
            var source = new SineSource();
            var project = UstxFormat.Create();
            project.tracks.Add(new UTrack("Audio") { TrackNo = 0, TrackType = UTrackType.Audio });
            var fx = AddEffectTrack(project, 0, EffectManager.BuiltinEqId, EffectManager.BuiltinCompId);
            var wrapped = EffectChainBuilder.Wrap(source, project, 0);
            Assert.NotSame(source, wrapped);
            var raw = new float[4096];
            var processed = new float[4096];
            source.Mix(0, raw, 0, raw.Length);
            wrapped.Mix(0, processed, 0, processed.Length);
            Assert.True(raw.Zip(processed, (a, b) => Math.Abs(a - b)).Max() > 0.01f, "built-in serial chain had no audible effect");

            // A second effect track on the same target runs after the first (in track order).
            AddEffectTrack(project, 0, EffectManager.BuiltinReverbId);
            var wrapped2 = EffectChainBuilder.Wrap(source, project, 0);
            var processed2 = new float[4096];
            wrapped2.Mix(0, processed2, 0, processed2.Length);
            Assert.True(processed.Zip(processed2, (a, b) => Math.Abs(a - b)).Max() > 0.001f, "second effect track was not applied");

            // Bypass when no effect track targets this track.
            Assert.Same(source, EffectChainBuilder.Wrap(source, project, 1));
        }

        [Fact]
        public void BuiltinEffectsAreRegisteredWithoutScanningVst() {
            var effects = EffectManager.Inst.Effects;
            Assert.Contains(effects, e => e.Id == EffectManager.BuiltinEqId);
            Assert.Contains(effects, e => e.Id == EffectManager.BuiltinCompId);
            Assert.Contains(effects, e => e.Id == EffectManager.BuiltinReverbId);
            Assert.All(effects, e => {
                Assert.False(string.IsNullOrWhiteSpace(e.Id));
                Assert.False(string.IsNullOrWhiteSpace(e.Name));
                if (e.Source == EffectSource.Builtin) {
                    Assert.Equal("Built-in Effect", e.Category);
                } else {
                    Assert.False(string.IsNullOrWhiteSpace(e.Path));
                }
            });
        }

        [Fact]
        public void RenderMixdownAndTrackExportApplyEffectChain() {
            // Dry reference.
            var (dryProject, _) = BuildSynthProject();
            var dryMix = MixFirst(dryProject, 22050);
            var dryTrack = MixFirst(dryProject, 22050, perTrack: true);

            // Same project with an effect track targeting the instrument track.
            var (wetProject, _) = BuildSynthProject();
            AddEffectTrack(wetProject, 2, EffectManager.BuiltinEqId);
            wetProject.ValidateFull();
            var wetMix = MixFirst(wetProject, 22050);
            var wetTrack = MixFirst(wetProject, 22050, perTrack: true);

            float Diff(float[] a, float[] b) => a.Zip(b, (x, y) => Math.Abs(x - y)).Max();
            Assert.True(dryMix.Any(x => Math.Abs(x) > 0.001f), "dry mix is silent");
            Assert.True(Diff(dryMix, wetMix) > 0.001f, "RenderMixdown (playback/export) ignored the effect track");
            Assert.True(Diff(dryTrack, wetTrack) > 0.001f, "RenderTracks (per-track export) ignored the effect track");
        }
    }
}
