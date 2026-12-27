using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ReactiveUI.Primitives;
using OpenUtau.App.ViewModels;

namespace OpenUtau.App.Controls {
    public partial class NoteParameterSelector : UserControl {
        public static readonly DirectProperty<NoteParameterSelector, int> IndexProperty =
            AvaloniaProperty.RegisterDirect<NoteParameterSelector, int>(
                nameof(Index),
                o => o.Index,
                (o, v) => o.Index = v);

        public int Index {
            get => index;
            set => SetAndRaise(IndexProperty, ref index, value);
        }

        private int index;

        public NoteParameterSelector() {
            InitializeComponent();
            var vm = new NoteParameterSelectorViewModel();
            DataContext = vm;
            vm.Index = index;
            AddHandler(PointerPressedEvent, OnPointerPressed, Avalonia.Interactivity.RoutingStrategies.Bubble);
            this.GetObservable(IndexProperty)
                .Subscribe(value => ((NoteParameterSelectorViewModel)DataContext!).Index = value);
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e) {
            ((NoteParameterSelectorViewModel)DataContext!).OnSelected(true);
        }

        public void SelectParameter() {
            ((NoteParameterSelectorViewModel)DataContext!).OnSelected(false);
        }
    }
}
