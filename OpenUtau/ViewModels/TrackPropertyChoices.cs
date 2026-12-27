using System;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;

namespace OpenUtau.App.ViewModels {
    /// <summary>
    /// A convertible track kind in the properties dialogs. Only Vocal and
    /// Instrument are offered; Audio tracks keep their own data and are not
    /// converted through this chooser.
    /// </summary>
    public sealed class TrackTypeChoice {
        public readonly UTrackType Type;
        readonly string label;
        public TrackTypeChoice(UTrackType type, string label) {
            Type = type;
            this.label = label;
        }
        public override string ToString() => label;
    }

    /// <summary>
    /// A track color as a combo-box item. TrackColor itself has no readable
    /// ToString, so the properties dialogs wrap it with a label.
    /// </summary>
    public sealed class ColorChoice {
        public TrackColor Color { get; }
        public string Name => Color.Name;

        public ColorChoice(TrackColor color) {
            Color = color;
        }

        public override string ToString() => Name;
    }
}
