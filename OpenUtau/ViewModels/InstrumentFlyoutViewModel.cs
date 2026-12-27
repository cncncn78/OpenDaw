using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Avalonia.Threading;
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
                if (!Instrument.IsPlayable) {
                    lines.Add(Instrument.SourceType switch {
                        InstrumentSourceType.VST3 => "This VST3 plug-in cannot be used as an instrument (it is an effect or could not be loaded).",
                        InstrumentSourceType.VST => "This VST2 plug-in cannot be used as an instrument (it is an effect, a 32-bit module, or could not be loaded).",
                        InstrumentSourceType.SoundFont => "This SoundFont bank could not be loaded.",
                        _ => "Labelled only; this source type is not hosted in this version.",
                    });
                } else if (Instrument.SourceType == InstrumentSourceType.VST3) {
                    lines.Add("Installed in OpenDaw/Instruments/VST3 and hosted in-process. Notes, velocity and initial tuning are sent to the plug-in; DYN shapes the output.");
                } else if (Instrument.SourceType == InstrumentSourceType.VST) {
                    lines.Add("Installed in OpenDaw/Instruments/VST (64-bit VST2) and hosted in-process. Notes and velocity are sent as MIDI; DYN shapes the output.");
                } else if (Instrument.SourceType == InstrumentSourceType.SoundFont) {
                    lines.Add("Installed in OpenDaw/Instruments/SoundFonts and synthesized in-process (bank 0 / program 0).");
                }
                return string.Join("\n", lines);
            }
        }
        public string IconData => Instrument.SourceType switch {
            InstrumentSourceType.Builtin =>
                "M4,6H20A2,2 0 0,1 22,8V16A2,2 0 0,1 20,18H4A2,2 0 0,1 2,16V8A2,2 0 0,1 4,6M4,8V14H20V8H4M6,15H8V17H6V15M10,15H12V17H10V15M14,15H16V17H14V15M18,15H20V17H18V15M6,8H8V13H6V8M10,8H12V13H10V8M14,8H16V13H14V8M18,8H20V13H18V8Z",
            InstrumentSourceType.VST3 or InstrumentSourceType.VST =>
                "M7,7V4H9V7H15V4H17V7H19A2,2 0 0,1 21,9V15A2,2 0 0,1 19,17H17V20H15V17H9V20H7V17H5A2,2 0 0,1 3,15V9A2,2 0 0,1 5,7H7M5,9V15H19V9H5Z",
            _ =>
                "M12,3V13.55C11.42,13.21 10.75,13 10,13A4,4 0 0,0 6,17A4,4 0 0,0 10,21A4,4 0 0,0 14,17V7H18V3H12Z",
        };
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

    /// <summary>
    /// Mirrors the singer flyout: search, source-type filters, tiles and a rescan.
    /// Built-in instruments are playable immediately; detected VST3 / VST plug-ins
    /// are listed with their source type so the track's type labels work the same
    /// way the vocal track labels its phonemizer and resampler.
    /// </summary>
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
            int sample = all.Count(i => i.SourceType == InstrumentSourceType.Sample);
            var filters = new List<InstrumentFilterItem> {
                new InstrumentFilterItem("all", $"All ({all.Count})"),
                new InstrumentFilterItem("builtin", $"Built-in ({builtin})"),
                new InstrumentFilterItem("vst3", $"VST3 ({vst3})"),
                new InstrumentFilterItem("vst", $"VST ({vst})"),
                new InstrumentFilterItem("sf2", $"SF2 ({sf2})"),
            };
            if (sample > 0) {
                filters.Add(new InstrumentFilterItem("sample", $"Sample ({sample})"));
            }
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
                "sample" => instrument.SourceType == InstrumentSourceType.Sample,
                _ => true,
            };
        }

        public void Select(InstrumentTileViewModel? tile) {
            if (tile == null) {
                return;
            }
            if (!tile.IsPlayable) {
                Notice = tile.Instrument.SourceType switch {
                    InstrumentSourceType.VST3 =>
                        $"{tile.Name} 是 VST3 效果器或无法加载的 VST3 插件，不能作为乐器轨音源；请安装 VST3 乐器插件。",
                    InstrumentSourceType.VST =>
                        $"{tile.Name} 无法作为 VST2 乐器使用（效果器、32 位模块或加载失败）；请安装 64 位 VST2 乐器 .dll。",
                    InstrumentSourceType.SoundFont =>
                        $"{tile.Name} 这个 SoundFont 音色库无法加载；请检查 .sf2 文件是否完整。",
                    _ => $"{tile.Name} 不能作为乐器轨音源。",
                };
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
                Notice = "当前筛选下没有可演奏的乐器。";
            }
        }

        public void Rescan() {
            Rebuild(rescan: true);
            Notice = $"已重新扫描 Instruments 文件夹与本机标准音源目录：{InstrumentManager.Inst.BuiltinInstruments.Count} 个内置乐器，{InstrumentManager.Inst.PluginInstruments.Count} 个第三方乐器/音源（其中 {InstrumentManager.Inst.SystemInstruments.Count} 个为本机自动识别）。";
        }

        public void OpenInstrumentsFolder() {
            var folder = PathManager.Inst.InstrumentsPath;
            Directory.CreateDirectory(folder);
            OS.OpenFolder(folder);
        }
    }
}
