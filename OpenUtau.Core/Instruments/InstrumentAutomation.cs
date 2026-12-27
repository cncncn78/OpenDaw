using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Evaluation helpers for native instrument parameter automation envelopes.
    /// Envelopes are piecewise linear in project ticks and hold the first/last
    /// value outside their point range; values are normalized 0..1.
    /// </summary>
    public static class InstrumentAutomation {
        public sealed class AutomationLane {
            public uint Id { get; init; }
            public List<UAutomationPoint> Points { get; init; } = new List<UAutomationPoint>();
            public double LastValue { get; set; } = double.NaN;
        }

        public static Dictionary<string, List<UAutomationPoint>> Clone(
                IReadOnlyDictionary<string, List<UAutomationPoint>>? source) {
            var result = new Dictionary<string, List<UAutomationPoint>>();
            if (source == null) {
                return result;
            }
            foreach (var kv in source) {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null || kv.Value.Count == 0) {
                    continue;
                }
                result[kv.Key] = kv.Value
                    .Where(p => p != null)
                    .Select(p => new UAutomationPoint { position = Math.Max(0, p.position), value = Math.Clamp(p.value, 0.0, 1.0) })
                    .OrderBy(p => p.position)
                    .ToList();
            }
            return result;
        }

        /// <summary>Evaluates one lane at an absolute project tick.</summary>
        public static double Evaluate(IReadOnlyList<UAutomationPoint>? points, int tick, double fallback = 0.0) {
            if (points == null || points.Count == 0) {
                return Math.Clamp(fallback, 0.0, 1.0);
            }
            double first = Math.Clamp(points[0].value, 0.0, 1.0);
            if (tick <= points[0].position) {
                return first;
            }
            for (int i = 1; i < points.Count; ++i) {
                var a = points[i - 1];
                var b = points[i];
                if (tick <= b.position) {
                    if (b.position <= a.position) {
                        return Math.Clamp(b.value, 0.0, 1.0);
                    }
                    double t = (tick - a.position) / (double)(b.position - a.position);
                    return Math.Clamp(a.value + (b.value - a.value) * t, 0.0, 1.0);
                }
            }
            return Math.Clamp(points[points.Count - 1].value, 0.0, 1.0);
        }

        /// <summary>
        /// Builds numeric lanes the VST hosts can apply. Non-numeric keys (if any)
        /// are ignored because plug-in parameter ids are numeric.
        /// </summary>
        public static List<AutomationLane> BuildLanes(IReadOnlyDictionary<string, List<UAutomationPoint>>? automation) {
            var lanes = new List<AutomationLane>();
            if (automation == null) {
                return lanes;
            }
            foreach (var kv in automation.OrderBy(k => k.Key, StringComparer.Ordinal)) {
                if (kv.Value == null || kv.Value.Count == 0) {
                    continue;
                }
                if (!uint.TryParse(kv.Key, NumberStyles.None, CultureInfo.InvariantCulture, out uint id)) {
                    continue;
                }
                lanes.Add(new AutomationLane {
                    Id = id,
                    Points = kv.Value
                        .Where(p => p != null)
                        .Select(p => new UAutomationPoint { position = Math.Max(0, p.position), value = Math.Clamp(p.value, 0.0, 1.0) })
                        .OrderBy(p => p.position)
                        .ToList(),
                });
            }
            return lanes;
        }

        /// <summary>
        /// Applies the envelope value at <paramref name="tick"/> to every lane whose
        /// value changed since the previous block. Hosts call this before processing
        /// each block, which gives automation block-boundary resolution (~5.8 ms at
        /// the default 256-sample blocks).
        /// </summary>
        public static void ApplyAt(List<AutomationLane> lanes, int tick, Action<uint, double> setParameter) {
            foreach (var lane in lanes) {
                double value = Evaluate(lane.Points, tick);
                if (double.IsNaN(lane.LastValue) || Math.Abs(value - lane.LastValue) > 1e-6) {
                    setParameter(lane.Id, value);
                    lane.LastValue = value;
                }
            }
        }
    }
}
