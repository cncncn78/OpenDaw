using System;
using System.IO;
using OpenUtau.Core.Ustx;
using PluginUI.Host.Vst2;
using PluginUI.Host.Vst3;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Reads/writes VST3/.vstpreset and VST2/.fxp/.fxb preset files for instrument
    /// tracks and converts them to the base64 state stored in UTrack.InstrumentState.
    /// VST3 state is the raw component state (used by Vst3HostSharp SetState); VST2
    /// state is the .fxp/.fxb image accepted by PluginUI.Host's VST2 SetState.
    /// </summary>
    public static class InstrumentPresetService {
        public const string Vst3PresetExtension = ".vstpreset";
        public const string Vst2PresetExtension = ".fxb";

        public static bool SupportsState(UInstrument? instrument) {
            return instrument != null
                && (instrument.SourceType == InstrumentSourceType.VST3 || instrument.SourceType == InstrumentSourceType.VST);
        }

        public static string StateSummary(string? stateBase64) {
            if (string.IsNullOrWhiteSpace(stateBase64)) {
                return "No preset state stored (plug-in defaults).";
            }
            try {
                byte[] bytes = Convert.FromBase64String(stateBase64);
                return $"Preset state stored in project ({bytes.Length:N0} bytes).";
            } catch (Exception) {
                return "Preset state is invalid.";
            }
        }

        public static bool TryLoadPreset(UInstrument instrument, string file, out string stateBase64, out string error) {
            stateBase64 = string.Empty;
            error = string.Empty;
            if (instrument == null) {
                error = "No instrument selected.";
                return false;
            }
            if (!File.Exists(file)) {
                error = "Preset file not found.";
                return false;
            }
            try {
                if (instrument.SourceType == InstrumentSourceType.VST3) {
                    var info = Vst3BundleInspector.Inspect(instrument.Path);
                    if (!string.IsNullOrEmpty(info.Error)) {
                        error = info.Error;
                        return false;
                    }
                    VstPreset.Content content;
                    try {
                        content = VstPreset.Read(File.ReadAllBytes(file));
                    } catch (Exception e) {
                        error = "Not a valid .vstpreset file: " + e.Message;
                        return false;
                    }
                    if (content.ComponentState == null || content.ComponentState.Length == 0) {
                        error = "The .vstpreset file has no component state.";
                        return false;
                    }
                    if (Guid.TryParseExact(info.ClassId, "N", out var expected) && expected != Guid.Empty
                        && content.ClassId != Guid.Empty && content.ClassId != expected) {
                        error = "The preset belongs to a different VST3 plug-in.";
                        return false;
                    }
                    stateBase64 = Convert.ToBase64String(content.ComponentState);
                    return true;
                }
                if (instrument.SourceType == InstrumentSourceType.VST) {
                    byte[] bytes = File.ReadAllBytes(file);
                    try {
                        FxPreset.Read(bytes);
                    } catch (Exception e) {
                        error = "Not a valid .fxp/.fxb file: " + e.Message;
                        return false;
                    }
                    stateBase64 = Convert.ToBase64String(bytes);
                    return true;
                }
                error = "Preset files are only supported for VST3 and VST2 instruments.";
                return false;
            } catch (Exception e) {
                error = e.Message;
                return false;
            }
        }

        public static bool TrySavePreset(UInstrument instrument, string stateBase64, string file, out string error) {
            error = string.Empty;
            if (instrument == null) {
                error = "No instrument selected.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(stateBase64)) {
                error = "No preset state in this project; load a preset first.";
                return false;
            }
            byte[] state;
            try {
                state = Convert.FromBase64String(stateBase64);
            } catch (Exception) {
                error = "Stored preset state is invalid.";
                return false;
            }
            if (state.Length == 0) {
                error = "No preset state in this project; load a preset first.";
                return false;
            }
            try {
                if (instrument.SourceType == InstrumentSourceType.VST3) {
                    var info = Vst3BundleInspector.Inspect(instrument.Path);
                    if (!string.IsNullOrEmpty(info.Error)) {
                        error = info.Error;
                        return false;
                    }
                    if (!Guid.TryParseExact(info.ClassId, "N", out var classId) || classId == Guid.Empty) {
                        error = "Cannot save .vstpreset: the plug-in class id is unknown (missing moduleinfo.json).";
                        return false;
                    }
                    byte[] image = VstPreset.Write(classId, state, ReadOnlySpan<byte>.Empty, string.Empty);
                    File.WriteAllBytes(file, image);
                    return true;
                }
                if (instrument.SourceType == InstrumentSourceType.VST) {
                    try {
                        FxPreset.Read(state);
                    } catch (Exception e) {
                        error = "Stored preset state is not a valid .fxp/.fxb image: " + e.Message;
                        return false;
                    }
                    File.WriteAllBytes(file, state);
                    return true;
                }
                error = "Preset files are only supported for VST3 and VST2 instruments.";
                return false;
            } catch (Exception e) {
                error = e.Message;
                return false;
            }
        }
    }
}
