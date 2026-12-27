using System;
using System.Reflection;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.SignalChain.Effects;
using PluginUI.Host;
using PluginUI.Host.Vst2;
using Serilog;
using Vst3HostSharp;

namespace OpenUtau.Core.Effects {
    /// <summary>Processes interleaved stereo float32 audio in place.</summary>
    public interface IEffectProcessor : IDisposable {
        /// <summary>Processes <paramref name="frames"/> stereo frames starting at <paramref name="offset"/> (interleaved floats).</summary>
        void Process(float[] buffer, int offset, int frames);
        void Reset();
    }

    public sealed class BuiltinEffectProcessor : IEffectProcessor {
        private readonly string id;
        private readonly BiquadEQ eq;
        private readonly SimpleCompressor comp;
        private readonly Freeverb reverb;

        public BuiltinEffectProcessor(string id) {
            this.id = id;
            switch (id) {
                case EffectManager.BuiltinEqId:
                    eq = new BiquadEQ();
                    var ep = FxPresets.Eq["vocal_air"];
                    eq.Configure(ep.LowDb, ep.MidFreq, ep.MidQ, ep.MidDb, ep.HighDb);
                    break;
                case EffectManager.BuiltinCompId:
                    comp = new SimpleCompressor();
                    var cp = FxPresets.Comp["gentle"];
                    comp.Configure(cp.ThresholdDb, cp.Ratio, cp.AttackMs, cp.ReleaseMs, cp.MakeupDb);
                    break;
                case EffectManager.BuiltinReverbId:
                    reverb = new Freeverb();
                    var rp = FxPresets.Reverb["small_room"];
                    reverb.Configure(rp.RoomSize, rp.Damp, rp.Width, rp.Wet, rp.Dry, rp.PreDelayMs);
                    break;
                default:
                    throw new ArgumentException($"Unknown built-in effect {id}");
            }
        }

        public void Process(float[] buffer, int offset, int frames) {
            int count = frames * 2;
            if (count <= 0) {
                return;
            }
            if (eq != null) {
                eq.Process(buffer, offset, count);
            } else if (comp != null) {
                comp.Process(buffer, offset, count);
            } else if (reverb != null) {
                reverb.Process(buffer, offset, count);
            }
        }

        public void Reset() {
            eq?.Reset();
            comp?.Reset();
            reverb?.Reset();
        }

        public void Dispose() {
        }
    }

    /// <summary>Hosts a VST3 audio effect in-process and processes interleaved stereo blocks.</summary>
    public sealed class Vst3EffectProcessor : IEffectProcessor {
        private readonly Vst3Plugin plugin;
        private readonly ManagedAudioProcessor ap;
        private readonly ManagedProcessData mpd;
        private readonly int pluginId;
        private const int BlockFrames = 256;

        public Vst3EffectProcessor(string path) {
            plugin = new Vst3Plugin(path) {
                PluginType = StructsAndEnums.VstType.VstEffect,
            };
            try {
                plugin.InitializePlugin(BlockFrames, 44100, IntPtr.Zero);
                ap = plugin.AudioProcessor ?? throw new InvalidOperationException("VST3 effect has no audio processor");
                mpd = ap.managedProcessData;
                pluginId = (int)(typeof(Vst3Plugin)
                    .GetField("myPluginId", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?.GetValue(plugin) ?? -1);
                int inputBuses = plugin.InputBussesCount;
                for (int bus = 0; bus < inputBuses; ++bus) {
                    try {
                        plugin.ActivateBus(MediaType.kAudio, BusDirection.kInput, bus, true);
                    } catch (Exception e) {
                        Log.Warning(e, "VST3 effect activate input bus {Bus} failed", bus);
                    }
                }
                for (int bus = 0; bus < plugin.OutputBussesCount; ++bus) {
                    try {
                        plugin.ActivateBus(MediaType.kAudio, BusDirection.kOutput, bus, true);
                    } catch (Exception e) {
                        Log.Warning(e, "VST3 effect activate output bus {Bus} failed", bus);
                    }
                }
                int r = ap.SetProcessing(true);
                if (r != 0) {
                    Log.Warning("VST3 effect SetProcessing(true) returned {Result}", r);
                }
            } catch {
                try {
                    plugin.Dispose();
                } catch {
                }
                throw;
            }
        }

        public void Process(float[] buffer, int offset, int frames) {
            for (int pos = 0; pos < frames; pos += BlockFrames) {
                int n = Math.Min(BlockFrames, frames - pos);
                var inBus = mpd.Inputs.Length > 0 ? mpd.Inputs[0] : null;
                var inChannels = inBus?.ChannelBuffers32;
                if (inChannels != null && inChannels.Length > 0) {
                    for (int ch = 0; ch < inChannels.Length; ++ch) {
                        var dst = inChannels[ch];
                        int srcCh = Math.Min(ch, 1);
                        for (int i = 0; i < BlockFrames; ++i) {
                            dst[i] = i < n ? buffer[offset + (pos + i) * 2 + srcCh] : 0f;
                        }
                    }
                }
                var outBus = mpd.Outputs.Length > 0 ? mpd.Outputs[0] : null;
                var outChannels = outBus?.ChannelBuffers32;
                if (outChannels != null) {
                    foreach (var ch in outChannels) {
                        Array.Clear(ch, 0, Math.Min(ch.Length, BlockFrames));
                    }
                }
                ap.PerformProcessData();
                if (outChannels == null || outChannels.Length == 0) {
                    for (int i = 0; i < n; ++i) {
                        buffer[offset + (pos + i) * 2] = 0f;
                        buffer[offset + (pos + i) * 2 + 1] = 0f;
                    }
                    continue;
                }
                var left = outChannels[0];
                var right = outChannels.Length > 1 ? outChannels[1] : outChannels[0];
                for (int i = 0; i < n; ++i) {
                    buffer[offset + (pos + i) * 2] = left[i];
                    buffer[offset + (pos + i) * 2 + 1] = right[i];
                }
            }
        }

        public void Reset() => ap?.SetProcessing(false);

        public void Dispose() {
            try {
                plugin.Dispose();
            } catch {
            }
        }
    }

    /// <summary>Hosts a VST2 audio effect in-process and processes interleaved stereo blocks.</summary>
    public sealed class Vst2EffectProcessor : IEffectProcessor {
        private readonly Vst2Plugin plugin;
        private readonly int inputChannels;
        private readonly int outputChannels;
        private const int BlockFrames = 256;

        public Vst2EffectProcessor(string path) {
            Vst2BundleInspector.EnsureRegistered();
            plugin = Vst2Hosting.Load(path, "", "OpenDaw");
            try {
                if (plugin.IsInstrument) {
                    throw new InvalidOperationException("VST2 plug-in is an instrument, not an effect");
                }
                if (plugin.OutputChannelCount < 1) {
                    throw new InvalidOperationException("VST2 effect has no audio output channel");
                }
                inputChannels = Math.Max(1, plugin.InputChannelCount);
                outputChannels = plugin.OutputChannelCount;
                plugin.Prepare(44100, BlockFrames, false);
            } catch {
                try {
                    plugin.Dispose();
                } catch {
                }
                throw;
            }
        }

        public void Process(float[] buffer, int offset, int frames) {
            for (int pos = 0; pos < frames; pos += BlockFrames) {
                int n = Math.Min(BlockFrames, frames - pos);
                for (int ch = 0; ch < inputChannels; ++ch) {
                    var input = plugin.GetInput(ch);
                    input.Clear();
                    int srcCh = Math.Min(ch, 1);
                    for (int i = 0; i < n; ++i) {
                        input[i] = buffer[offset + (pos + i) * 2 + srcCh];
                    }
                }
                plugin.Process(n);
                var left = plugin.GetOutput(0);
                var right = outputChannels > 1 ? plugin.GetOutput(1) : left;
                for (int i = 0; i < n; ++i) {
                    buffer[offset + (pos + i) * 2] = left[i];
                    buffer[offset + (pos + i) * 2 + 1] = right[i];
                }
            }
        }

        public void Reset() {
        }

        public void Dispose() {
            try {
                plugin.Dispose();
            } catch {
            }
        }
    }

    public static class EffectProcessorFactory {
        public static IEffectProcessor? TryCreate(EffectInfo effect) {
            try {
                switch (effect.Source) {
                    case EffectSource.Builtin:
                        return new BuiltinEffectProcessor(effect.Id);
                    case EffectSource.Vst3:
                        return new Vst3EffectProcessor(effect.Path);
                    case EffectSource.Vst2:
                        return new Vst2EffectProcessor(effect.Path);
                    default:
                        return null;
                }
            } catch (Exception e) {
                Log.Warning(e, "Failed to create effect processor {Effect}", effect.Name);
                return null;
            }
        }
    }
}
