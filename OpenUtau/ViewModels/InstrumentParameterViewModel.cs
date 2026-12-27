using System;
using System.Reactive.Linq;
using OpenUtau.Core.Instruments;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;

namespace OpenUtau.App.ViewModels {
    /// <summary>
    /// One native instrument parameter row in the instrument properties dialog.
    /// The slider works on the normalized 0..1 value the VST hosts expose.
    /// </summary>
    public partial class InstrumentParameterViewModel : ReactiveObject {
        public InstrumentParameterInfo Parameter { get; }

        public string Name => Parameter.Name;
        public double DefaultValue => Parameter.DefaultValue;
        public string ToolTip {
            get {
                string tip = Parameter.Name;
                if (!string.IsNullOrEmpty(Parameter.Units)) {
                    tip += $" ({Parameter.Units})";
                }
                if (Parameter.StepCount > 0) {
                    tip += $" · {Parameter.StepCount} steps";
                }
                return tip + " · 0..1 normalized; edits are stored with the project and applied on render.";
            }
        }

        [Reactive] public partial double Value { get; set; }

        public string ValueText => Parameter.StepCount > 0
            ? $"{Math.Round(Value * Parameter.StepCount)}/{Parameter.StepCount}"
            : $"{Value * 100:0.#}%";

        public InstrumentParameterViewModel(InstrumentParameterInfo parameter, double value) {
            Parameter = parameter;
            Value = Math.Clamp(value, 0.0, 1.0);
            this.WhenAnyValue(x => x.Value)
                .Subscribe(_ => this.RaisePropertyChanged(nameof(ValueText)));
        }
    }
}
