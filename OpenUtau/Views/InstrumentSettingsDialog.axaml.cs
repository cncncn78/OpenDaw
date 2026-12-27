using Avalonia.Controls;
using Avalonia.Interactivity;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;

namespace OpenUtau.App.Views {
    public partial class InstrumentSettingsDialog : Window {
        InstrumentSettingsViewModel viewModel;

        public InstrumentSettingsDialog() : this(new UTrack(DocManager.Inst.Project)) { }

        public InstrumentSettingsDialog(UTrack track) {
            InitializeComponent();
            DataContext = viewModel = new InstrumentSettingsViewModel(track);
        }

        void OkClicked(object? sender, RoutedEventArgs e) {
            viewModel.Apply();
            Close();
        }

        void CancelClicked(object? sender, RoutedEventArgs e) {
            Close();
        }

        void ResetClicked(object? sender, RoutedEventArgs e) {
            viewModel.ResetFlags();
        }

        void ResetParamsClicked(object? sender, RoutedEventArgs e) {
            viewModel.ResetParameters();
        }

        async void EditAutomationClicked(object? sender, RoutedEventArgs e) {
            var dialog = new InstrumentAutomationDialog(viewModel.Track);
            await dialog.ShowDialog(this);
        }

        void OpenFolderClicked(object? sender, RoutedEventArgs e) {
            viewModel.OpenInstrumentsFolder();
        }
    }
}
