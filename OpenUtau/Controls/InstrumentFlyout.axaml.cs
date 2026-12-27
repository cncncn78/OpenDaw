using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OpenUtau.App.ViewModels;
using OpenUtau.Core.Instruments;

namespace OpenUtau.App.Controls {
    /// <summary>
    /// Instrument picker. Mirrors SingerFlyout's search-and-select flow, with the
    /// sound source type (Built-in / VST3 / VST / SF2) shown on every tile.
    /// </summary>
    public partial class InstrumentFlyout : UserControl {
        public InstrumentFlyout() {
            InitializeComponent();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
            base.OnAttachedToVisualTree(e);
            Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Input);
        }

        /// <summary>
        /// Keeps the picker inside the screen on high-DPI displays: narrows it a
        /// little when the working area is small and shortens the tile scroller so
        /// search, filter and footer stay visible.
        /// </summary>
        public void FitToScreen(Visual anchor) {
            var topLevel = TopLevel.GetTopLevel(anchor);
            var screen = topLevel?.Screens?.ScreenFromVisual(anchor);
            if (screen == null) {
                return;
            }
            double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
            double workingWidth = screen.WorkingArea.Width / scaling;
            double workingHeight = screen.WorkingArea.Height / scaling;
            Width = Math.Clamp(workingWidth - 48, 420, 650);
            var scroller = this.FindControl<ScrollViewer>("TileScroller");
            if (scroller != null) {
                scroller.MaxHeight = Math.Clamp(workingHeight - 220, 120, 310);
            }
        }

        void TileClicked(object? sender, RoutedEventArgs e) {
            if (sender is Button { DataContext: InstrumentTileViewModel tile } &&
                DataContext is InstrumentFlyoutViewModel viewModel) {
                viewModel.Select(tile);
                e.Handled = true;
            }
        }

        void SearchBoxKeyDown(object? sender, KeyEventArgs e) {
            if (DataContext is not InstrumentFlyoutViewModel viewModel) {
                return;
            }
            if (e.Key == Key.Enter) {
                viewModel.SelectFirst();
                e.Handled = true;
            } else if (e.Key == Key.Escape && !string.IsNullOrEmpty(viewModel.SearchText)) {
                viewModel.SearchText = string.Empty;
                e.Handled = true;
            }
        }

        void RescanClicked(object? sender, RoutedEventArgs e) {
            (DataContext as InstrumentFlyoutViewModel)?.Rescan();
            e.Handled = true;
        }

        void OpenFolderClicked(object? sender, RoutedEventArgs e) {
            (DataContext as InstrumentFlyoutViewModel)?.OpenInstrumentsFolder();
            e.Handled = true;
        }

        async void InstallClicked(object? sender, RoutedEventArgs e) {
            e.Handled = true;
            if (DataContext is not InstrumentFlyoutViewModel viewModel) {
                return;
            }
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider == null || !topLevel.StorageProvider.CanPickFolder) {
                viewModel.Notice = "当前环境无法打开文件夹选择器；请手动把 .vst3 插件复制到 OpenDaw/Instruments/VST3 后点击 Rescan。";
                return;
            }
            try {
                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
                    Title = "选择乐器文件夹（可含 .vst3 包、64 位 VST2 .dll、.sf2 音色库）",
                    AllowMultiple = false,
                });
                var path = folders.FirstOrDefault()?.TryGetLocalPath();
                if (string.IsNullOrEmpty(path)) {
                    return;
                }
                var result = InstrumentManager.Inst.InstallInstruments(path);
                viewModel.Rebuild(rescan: false);
                var parts = new List<string>();
                if (result.Vst3.Count > 0) {
                    parts.Add("VST3：" + string.Join("、", result.Vst3));
                }
                if (result.Vst2.Count > 0) {
                    parts.Add("VST2：" + string.Join("、", result.Vst2));
                }
                if (result.SoundFonts.Count > 0) {
                    parts.Add("SF2：" + string.Join("、", result.SoundFonts));
                }
                var skipped = result.Skipped.Count > 0
                    ? $" 跳过 {result.Skipped.Count} 个文件：" + string.Join("；", result.Skipped)
                    : string.Empty;
                viewModel.Notice = result.Total == 0
                    ? "所选文件夹里没有可安装的 .vst3 / 64 位 VST2 .dll / .sf2 文件。" + skipped
                    : $"已安装到 Instruments（{string.Join("；", parts)}）。选择对应乐器即可演奏。" + skipped;
            } catch (Exception ex) {
                viewModel.Notice = "安装 VST3 失败：" + ex.Message;
            }
        }
    }
}
