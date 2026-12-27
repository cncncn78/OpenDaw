using System;

namespace OpenUtau.Core.Ustx {
    /// <summary>
    /// One point of a native instrument parameter automation envelope. Positions
    /// are absolute project ticks; values are normalized 0..1 like the parameter
    /// itself. Points are stored sorted by position; the envelope holds the first
    /// value before the first point and the last value after the last point.
    /// </summary>
    public class UAutomationPoint {
        public int position { get; set; }
        public double value { get; set; }
    }
}
