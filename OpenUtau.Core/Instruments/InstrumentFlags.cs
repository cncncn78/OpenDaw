using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OpenUtau.Core.Instruments {
    public sealed class InstrumentFlagDefinition {
        public string Key { get; }
        public string Name { get; }
        public string Description { get; }
        public float Min { get; }
        public float Max { get; }
        public float Default { get; }
        public string Unit { get; }

        public InstrumentFlagDefinition(string key, string name, string description, float min, float max, float defaultValue, string unit = "") {
            Key = key;
            Name = name;
            Description = description;
            Min = min;
            Max = max;
            Default = defaultValue;
            Unit = unit;
        }
    }

    /// <summary>
    /// The UTAU-style flag grammar used by instrument tracks. The same letters
    /// OpenUtau already maps for vocals (g, B, H, P) keep their meaning; A, D, S,
    /// R and V add the envelope and vibrato controls an instrument needs.
    /// </summary>
    public sealed class InstrumentFlagValues {
        public float Gender { get; set; }
        public float Breath { get; set; }
        public float Lowpass { get; set; }
        public float Attack { get; set; } = 100f;
        public float Decay { get; set; }
        public float Sustain { get; set; } = 100f;
        public float Release { get; set; } = 100f;
        public float Vibrato { get; set; }
        public float Normalize { get; set; } = 86f;
        public List<string> Unknown { get; } = new List<string>();

        public bool IsDefault(InstrumentFlagDefinition definition) {
            return Math.Abs(Get(definition.Key) - definition.Default) < 0.0001f;
        }

        public float Get(string key) {
            return key switch {
                "g" => Gender,
                "B" => Breath,
                "H" => Lowpass,
                "A" => Attack,
                "D" => Decay,
                "S" => Sustain,
                "R" => Release,
                "V" => Vibrato,
                "P" => Normalize,
                _ => 0f,
            };
        }

        public void Set(string key, float value) {
            var def = InstrumentFlags.Find(key);
            if (def != null) {
                value = Math.Clamp(value, def.Min, def.Max);
            }
            switch (key) {
                case "g": Gender = value; break;
                case "B": Breath = value; break;
                case "H": Lowpass = value; break;
                case "A": Attack = value; break;
                case "D": Decay = value; break;
                case "S": Sustain = value; break;
                case "R": Release = value; break;
                case "V": Vibrato = value; break;
                case "P": Normalize = value; break;
            }
        }
    }

    public static class InstrumentFlags {
        public static readonly InstrumentFlagDefinition[] Definitions = {
            new InstrumentFlagDefinition("g", "Timbre", "Timbre / gender. Negative is darker and rounder, positive is brighter and more forward.", -100, 100, 0),
            new InstrumentFlagDefinition("B", "Breath", "Breath and air noise mixed into the tone.", 0, 100, 0),
            new InstrumentFlagDefinition("H", "Low-pass", "Low-pass colour. 0 is open, 100 is dark and muffled.", 0, 100, 0),
            new InstrumentFlagDefinition("A", "Attack", "Attack time as a percentage of the instrument's natural attack.", 0, 200, 100, "%"),
            new InstrumentFlagDefinition("D", "Decay", "How quickly the note settles. 0 lets the instrument ring; 100 damps it quickly.", 0, 100, 0),
            new InstrumentFlagDefinition("S", "Sustain", "Sustain level. 0 is a pluck, 100 holds the full tone.", 0, 100, 100, "%"),
            new InstrumentFlagDefinition("R", "Release", "Release time as a percentage of the instrument's natural release.", 0, 200, 100, "%"),
            new InstrumentFlagDefinition("V", "Vibrato", "Extra vibrato depth in cents, added on top of the note's vibrato envelope.", 0, 200, 0, "ct"),
            new InstrumentFlagDefinition("P", "Normalize", "Output drive and soft-clip amount. Higher is denser and louder.", 0, 100, 86),
        };

        private static readonly Dictionary<string, InstrumentFlagDefinition> ByKey =
            Definitions.ToDictionary(d => d.Key, StringComparer.Ordinal);

        public static InstrumentFlagDefinition? Find(string key) =>
            ByKey.TryGetValue(key, out var definition) ? definition : null;

        public static InstrumentFlagValues Parse(string? flags) {
            var values = new InstrumentFlagValues();
            if (string.IsNullOrWhiteSpace(flags)) {
                return values;
            }
            int i = 0;
            while (i < flags.Length) {
                char c = flags[i];
                if (char.IsWhiteSpace(c) || c == ',' || c == ';' || c == '|') {
                    i++;
                    continue;
                }
                if (!char.IsLetter(c)) {
                    // Skip punctuation or a stray number.
                    int startSkip = i;
                    while (i < flags.Length && !char.IsLetter(flags[i]) && !char.IsWhiteSpace(flags[i]) && flags[i] != ',' && flags[i] != ';' && flags[i] != '|') {
                        i++;
                    }
                    values.Unknown.Add(flags[startSkip..i]);
                    continue;
                }
                char key = c;
                i++;
                int start = i;
                if (i < flags.Length && (flags[i] == '+' || flags[i] == '-')) {
                    i++;
                }
                while (i < flags.Length && (char.IsDigit(flags[i]) || flags[i] == '.')) {
                    i++;
                }
                string number = flags[start..i];
                var definition = Find(key.ToString());
                if (definition == null) {
                    values.Unknown.Add(key + number);
                    continue;
                }
                float value = definition.Default;
                if (number.Length > 0 && number != "+" && number != "-") {
                    float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
                }
                values.Set(key.ToString(), value);
            }
            return values;
        }

        public static string Format(InstrumentFlagValues values) {
            var sb = new StringBuilder();
            foreach (var definition in Definitions) {
                float value = values.Get(definition.Key);
                if (Math.Abs(value - definition.Default) < 0.0001f) {
                    continue;
                }
                if (sb.Length > 0) {
                    sb.Append(' ');
                }
                sb.Append(definition.Key);
                sb.Append(value.ToString("0.##", CultureInfo.InvariantCulture));
            }
            foreach (var unknown in values.Unknown) {
                if (string.IsNullOrWhiteSpace(unknown)) {
                    continue;
                }
                if (sb.Length > 0) {
                    sb.Append(' ');
                }
                sb.Append(unknown);
            }
            return sb.ToString();
        }

        /// <summary>A short header label such as "g-20 B35" or "default".</summary>
        public static string Summary(string? flags) {
            var text = (flags ?? string.Empty).Trim();
            return text.Length == 0 ? "default" : text;
        }
    }
}
