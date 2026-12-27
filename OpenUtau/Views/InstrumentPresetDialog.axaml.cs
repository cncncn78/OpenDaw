using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenUtau.Core.Instruments;

namespace OpenUtau.App.Views {
    public partial class InstrumentPresetDialog : Window {
        public Action<string>? onFinish;
        private readonly IReadOnlyList<SoundFontPresetInfo> allPresets;
        private (int Bank, int Patch) currentSelection = (0, 0);
        private bool initialSelectionDone;

        public InstrumentPresetDialog() {
            InitializeComponent();
            allPresets = Array.Empty<SoundFontPresetInfo>();
        }

        public InstrumentPresetDialog(string instrumentName, IReadOnlyList<SoundFontPresetInfo> presets, string? currentPreset) {
            InitializeComponent();
            allPresets = presets;
            TitleText.Text = instrumentName;
            Title = instrumentName;
            currentSelection = SoundFontBundleInspector.ParsePreset(currentPreset);
            ApplyFilter(string.Empty);
            SearchBox.TextChanged += (_, _) => ApplyFilter(SearchBox.Text ?? string.Empty);
            PresetList.AttachedToVisualTree += (_, _) => SearchBox.Focus();
        }

        private void ApplyFilter(string query) {
            int? selectBank = null, selectPatch = null;
            if (!initialSelectionDone) {
                selectBank = currentSelection.Bank;
                selectPatch = currentSelection.Patch;
                initialSelectionDone = true;
            }
            var filtered = string.IsNullOrWhiteSpace(query)
                ? allPresets
                : allPresets.Where(p =>
                    p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Patch.ToString().Contains(query) ||
                    p.Bank.ToString().Contains(query)).ToList();
            PresetList.ItemsSource = filtered;
            if (selectBank.HasValue && selectPatch.HasValue) {
                var match = filtered.FirstOrDefault(p => p.Bank == selectBank && p.Patch == selectPatch);
                if (match != null) {
                    PresetList.SelectedItem = match;
                    PresetList.ScrollIntoView(match);
                }
            }
        }

        void SearchBoxKeyDown(object? sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) {
                Finish();
                e.Handled = true;
            } else if (e.Key == Key.Escape) {
                Close();
                e.Handled = true;
            }
        }

        void PresetListSelectionChanged(object? sender, SelectionChangedEventArgs e) {
            if (PresetList.SelectedItem is SoundFontPresetInfo preset) {
                currentSelection = (preset.Bank, preset.Patch);
            }
        }

        void PresetListDoubleTapped(object? sender, TappedEventArgs e) {
            Finish();
        }

        void OkClicked(object? sender, RoutedEventArgs e) {
            Finish();
        }

        void CancelClicked(object? sender, RoutedEventArgs e) {
            Close();
        }

        private void Finish() {
            if (PresetList.SelectedItem is SoundFontPresetInfo preset) {
                onFinish?.Invoke(preset.Id);
                Close();
            }
        }
    }
}
