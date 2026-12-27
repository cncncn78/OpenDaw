using System;
using System.Collections.Generic;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Where an instrument's sound comes from. The label is what the track header
    /// shows in the same place a vocal track shows its phonemizer / resampler.
    /// </summary>
    public enum InstrumentSourceType {
        /// <summary>An OpenDaw native synthesis engine. Always playable.</summary>
        Builtin = 0,
        /// <summary>A VST3 instrument installed in the OpenDaw Instruments folder; hosted in-process.</summary>
        VST3 = 1,
        /// <summary>A VST2 (.dll) instrument installed in the OpenDaw Instruments folder; hosted in-process.</summary>
        VST = 2,
        /// <summary>A SoundFont (.sf2) bank installed in the OpenDaw Instruments folder; synthesized in-process.</summary>
        SoundFont = 3,
        /// <summary>A sample based instrument.</summary>
        Sample = 4,
    }

    /// <summary>The synthesis engine used by a built-in OpenDaw instrument.</summary>
    public enum InstrumentEngine {
        Subtractive = 0,
        FM = 1,
        ElectricPiano = 2,
        Additive = 3,
        Pluck = 4,
        Pad = 5,
        Bass = 6,
        Bell = 7,
    }

    public enum InstrumentWave {
        Sine = 0,
        Triangle = 1,
        Saw = 2,
        Square = 3,
    }

    /// <summary>
    /// An instrument definition. Built-in instruments are pure data + the native
    /// synthesis engine. VST3 instruments installed in the dedicated Instruments
    /// folder are hosted in-process by OpenDaw; VST2 and SoundFont entries are
    /// labelled only and report that they are not hosted.
    /// </summary>
    public class UInstrument {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Category { get; set; } = "Synth";
        public InstrumentSourceType SourceType { get; set; } = InstrumentSourceType.Builtin;
        public bool IsPlayable { get; set; } = true;
        /// <summary>Short reason shown in the header/flyout when the source cannot be played.</summary>
        public string StatusDetail { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Author { get; set; } = "OpenDaw";
        public string Path { get; set; } = string.Empty;
        /// <summary>
        /// True when the instrument was auto-detected in a standard system VST3 /
        /// VST2 / SoundFont folder. It is used in place, not copied into OpenDaw's
        /// Instruments folder; the user can still install a copy explicitly.
        /// </summary>
        public bool IsSystemDetected { get; set; }
        public string DefaultFlags { get; set; } = string.Empty;
        public string[] Tags { get; set; } = Array.Empty<string>();

        // Synthesis engine parameters. Unused fields are ignored by other engines.
        public InstrumentEngine Engine { get; set; } = InstrumentEngine.Subtractive;
        public InstrumentWave Wave { get; set; } = InstrumentWave.Saw;
        public float Gain { get; set; } = 0.72f;
        public float AttackMs { get; set; } = 8f;
        public float DecayMs { get; set; } = 320f;
        public float SustainLevel { get; set; } = 0.75f;
        public float ReleaseMs { get; set; } = 220f;
        public float CutoffHz { get; set; } = 3600f;
        public float FilterEnvAmount { get; set; } = 0.55f;
        public float FilterDecayMs { get; set; } = 260f;
        public float DetuneCents { get; set; } = 8f;
        public float SubLevel { get; set; } = 0.22f;
        public float NoiseLevel { get; set; } = 0.02f;
        public float FmRatio { get; set; } = 2f;
        public float FmIndex { get; set; } = 3f;
        public float FmDecayMs { get; set; } = 380f;
        public float FmSecondRatio { get; set; } = 1f;
        public float FmSecondIndex { get; set; } = 0f;
        /// <summary>Relative levels of partials 1..N for Additive / Organ / Bell engines.</summary>
        public float[] Harmonics { get; set; } = Array.Empty<float>();
        /// <summary>How quickly partials die away, in milliseconds. 0 = no decay.</summary>
        public float PartialDecayMs { get; set; } = 0f;
        /// <summary>Brightness in 0..1 used by plucks and additive tones.</summary>
        public float Brightness { get; set; } = 0.5f;
        /// <summary>Stereo width is done through slight detune/pan later; mono is mixed to the track fader.</summary>
        public float Chorus { get; set; } = 0f;

        public string SourceTypeLabel => SourceType switch {
            InstrumentSourceType.Builtin => "BUILT-IN",
            InstrumentSourceType.VST3 => "VST3",
            InstrumentSourceType.VST => "VST",
            InstrumentSourceType.SoundFont => "SF2",
            InstrumentSourceType.Sample => "SAMPLE",
            _ => "UNKNOWN",
        };

        public string SourceTypeDisplay => SourceType switch {
            InstrumentSourceType.Builtin => "Built-in synth",
            InstrumentSourceType.VST3 => "VST3 instrument",
            InstrumentSourceType.VST => "VST2 instrument",
            InstrumentSourceType.SoundFont => "SoundFont bank",
            InstrumentSourceType.Sample => "Sample library",
            _ => "Unknown",
        };

        /// <summary>Row shown under the instrument name, e.g. "BUILT-IN · Keys" or "VST3 · hosted".</summary>
        public string HeaderSourceLabel => SourceType == InstrumentSourceType.Builtin
            ? $"{SourceTypeLabel} · {Category}"
            : string.IsNullOrEmpty(StatusLabel)
                ? $"{SourceTypeLabel} · {Category}"
                : $"{SourceTypeLabel} · {StatusLabel}";

        public string StatusLabel => SourceType switch {
            InstrumentSourceType.Builtin => string.Empty,
            InstrumentSourceType.VST3 or InstrumentSourceType.VST or InstrumentSourceType.SoundFont => IsPlayable
                ? (IsSystemDetected ? "system · hosted" : "hosted")
                : (string.IsNullOrEmpty(StatusDetail) ? "not hosted" : StatusDetail),
            InstrumentSourceType.Sample => string.IsNullOrEmpty(StatusDetail) ? "not hosted" : StatusDetail,
            _ => string.Empty,
        };

        public override string ToString() => $"{Name} ({SourceTypeLabel})";
    }
}
