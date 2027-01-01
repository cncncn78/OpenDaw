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

        async void LoadPresetClicked(object? sender, RoutedEventArgs e) {
            var instrument = viewModel.Instrument;
            var type = instrument != null && instrument.SourceType == OpenUtau.Core.Instruments.InstrumentSourceType.VST3
                ? FilePicker.Vst3Preset : FilePicker.Vst2Preset;
            var file = await FilePicker.OpenFile(this, "dialogs.instrument.loadpreset", type);
            if (file == null) {
                return;
            }
            if (!viewModel.LoadPresetFile(file, out var error)) {
                await MessageBox.ShowError(this, null, error);
            }
        }

        async void SavePresetClicked(object? sender, RoutedEventArgs e) {
            var instrument = viewModel.Instrument;
            bool vst3 = instrument != null && instrument.SourceType == OpenUtau.Core.Instruments.InstrumentSourceType.VST3;
            var type = vst3 ? FilePicker.Vst3Preset : FilePicker.Vst2Preset;
            string name = (viewModel.TrackName ?? "preset").Trim();
            if (name.Length == 0) {
                name = "preset";
            }
            var file = await FilePicker.SaveFile(this, "dialogs.instrument.savepreset", null, name, type);
            if (file == null) {
                return;
            }
            if (!viewModel.SavePresetFile(file, out var error)) {
                await MessageBox.ShowError(this, null, error);
            }
        }

        void ClearStateClicked(object? sender, RoutedEventArgs e) {
            viewModel.ClearPresetState();
        }
    }
}
