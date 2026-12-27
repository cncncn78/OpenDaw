using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Input;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;

namespace OpenUtau.App.ViewModels {
    /// <summary>One instrument in the selection flyout.</summary>
    public sealed class InstrumentTileViewModel {
        public UInstrument Instrument { get; }
        public string Name => Instrument.Name;
        public string SourceLabel => Instrument.SourceTypeLabel;
        public string SourceBadge => Instrument.SourceType switch {
            InstrumentSourceType.Builtin => "BUILT",
            InstrumentSourceType.VST3 => "VST3",
            InstrumentSourceType.VST => "VST",
            InstrumentSourceType.SoundFont => "SF2",
            InstrumentSourceType.Sample => "SMPL",
            _ => "SRC",
        };
        public string Category => Instrument.Category;
        public string Subtitle => Instrument.IsPlayable
            ? $"{Instrument.Category} · {Instrument.Author}"
            : $"{Instrument.Category} · {Instrument.StatusLabel}";
        public bool IsCurrent { get; }
        public bool IsPlayable => Instrument.IsPlayable;
        public bool IsPlugin => Instrument.SourceType != InstrumentSourceType.Builtin;
        public string ToolTipText {
            get {
                var lines = new List<string> { $"{Instrument.Name} — {Instrument.SourceTypeDisplay}" };
                if (!string.IsNullOrWhiteSpace(Instrument.Description)) {
                    lines.Add(Instrument.Description);
                }
                return string.Join("\n", lines);
            }
        }
        public IReadOnlyList<string> SearchTerms { get; }

        public InstrumentTileViewModel(UInstrument instrument, bool isCurrent) {
            Instrument = instrument;
            IsCurrent = isCurrent;
            var terms = new List<string> {
                instrument.Name,
                instrument.Category,
                instrument.SourceTypeLabel,
                instrument.SourceTypeDisplay,
                instrument.Description,
                instrument.Author,
                instrument.Id,
            };
            terms.AddRange(instrument.Tags ?? Array.Empty<string>());
            SearchTerms = terms.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct().ToArray();
        }

        public bool Matches(string query) {
            if (string.IsNullOrWhiteSpace(query)) {
                return true;
            }
            return SearchTerms.Any(term => CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                term, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth) >= 0);
        }
    }

    public sealed class InstrumentFilterItem {
        public string Key { get; }
        public string Label { get; }
        public InstrumentFilterItem(string key, string label) {
            Key = key;
            Label = label;
        }
        public override string ToString() => Label;
    }

    public partial class InstrumentFlyoutViewModel : ViewModelBase {
        [Reactive] public partial string SearchText { get; set; } = string.Empty;
        [Reactive] public partial InstrumentFilterItem? SelectedFilter { get; set; }
        [Reactive] public partial IReadOnlyList<InstrumentTileViewModel> Tiles { get; set; } = Array.Empty<InstrumentTileViewModel>();
        [Reactive] public partial bool IsEmpty { get; set; }
        [Reactive] public partial bool NoMatch { get; set; }
        [Reactive] public partial string Notice { get; set; } = string.Empty;
        public ObservableCollection<InstrumentFilterItem> Filters { get; } = new ObservableCollection<InstrumentFilterItem>();

        public event Action? CloseRequested;

        private readonly Func<UInstrument?> getCurrentInstrument;
        private readonly ICommand selectInstrumentCommand;

        public InstrumentFlyoutViewModel(Func<UInstrument?> getCurrentInstrument, ICommand selectInstrumentCommand) {
            this.getCurrentInstrument = getCurrentInstrument;
            this.selectInstrumentCommand = selectInstrumentCommand;
            Rebuild(rescan: false);
            this.WhenAnyValue(x => x.SearchText).Subscribe(_ => ApplyFilter());
            this.WhenAnyValue(x => x.SelectedFilter).Subscribe(_ => ApplyFilter());
        }

        public void Rebuild(bool rescan) {
            if (rescan) {
                InstrumentManager.Inst.Refresh();
            }
            var previousKey = SelectedFilter?.Key ?? "all";
            var all = InstrumentManager.Inst.Instruments;
            int builtin = all.Count(i => i.SourceType == InstrumentSourceType.Builtin);
            int vst3 = all.Count(i => i.SourceType == InstrumentSourceType.VST3);
            int vst = all.Count(i => i.SourceType == InstrumentSourceType.VST);
            int sf2 = all.Count(i => i.SourceType == InstrumentSourceType.SoundFont);
            var filters = new List<InstrumentFilterItem> {
                new InstrumentFilterItem("all", $"All ({all.Count})"),
                new InstrumentFilterItem("builtin", $"Built-in ({builtin})"),
                new InstrumentFilterItem("vst3", $"VST3 ({vst3})"),
                new InstrumentFilterItem("vst", $"VST ({vst})"),
                new InstrumentFilterItem("sf2", $"SF2 ({sf2})"),
            };
            Filters.Clear();
            foreach (var filter in filters) {
                Filters.Add(filter);
            }
            var selected = Filters.FirstOrDefault(f => f.Key == previousKey) ?? Filters[0];
            if (!ReferenceEquals(SelectedFilter, selected)) {
                SelectedFilter = selected;
            }
            ApplyFilter();
        }

        private void ApplyFilter() {
            var current = getCurrentInstrument();
            var key = SelectedFilter?.Key ?? "all";
            var query = SearchText.Trim();
            var tiles = InstrumentManager.Inst.Instruments
                .Where(instrument => MatchesFilter(instrument, key))
                .Select(instrument => new InstrumentTileViewModel(instrument, current != null && current.Id == instrument.Id))
                .Where(tile => tile.Matches(query))
                .ToArray();
            Tiles = tiles;
            IsEmpty = InstrumentManager.Inst.Instruments.Count == 0;
            NoMatch = !IsEmpty && tiles.Length == 0;
        }

        private static bool MatchesFilter(UInstrument instrument, string key) {
            return key switch {
                "builtin" => instrument.SourceType == InstrumentSourceType.Builtin,
                "vst3" => instrument.SourceType == InstrumentSourceType.VST3,
                "vst" => instrument.SourceType == InstrumentSourceType.VST,
                "sf2" => instrument.SourceType == InstrumentSourceType.SoundFont,
                _ => true,
            };
        }

        public void Select(InstrumentTileViewModel? tile) {
            if (tile == null) {
                return;
            }
            if (!tile.IsPlayable) {
                Notice = $"{tile.Name} cannot be used as an instrument (effect, 32-bit module, or failed to load).";
                return;
            }
            Notice = string.Empty;
            selectInstrumentCommand.Execute(tile.Instrument);
            CloseRequested?.Invoke();
        }

        public void SelectFirst() {
            var tile = Tiles.FirstOrDefault(t => t.IsPlayable);
            if (tile != null) {
                Select(tile);
            } else if (Tiles.Count > 0) {
                Notice = "No playable instrument in this filter.";
            }
        }

        public void Rescan() {
            Rebuild(rescan: true);
            Notice = $"Rescanned Instruments: {InstrumentManager.Inst.BuiltinInstruments.Count} built-in, {InstrumentManager.Inst.PluginInstruments.Count} third-party.";
        }

        public void OpenInstrumentsFolder() {
            var folder = PathManager.Inst.InstrumentsPath;
            Directory.CreateDirectory(folder);
            OS.OpenFolder(folder);
        }
    }
}
