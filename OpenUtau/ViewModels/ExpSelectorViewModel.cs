using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using Avalonia.Media;
using OpenUtau.App.Controls;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;

namespace OpenUtau.App.ViewModels {
    public partial class ExpSelectorViewModel : ViewModelBase, ICmdSubscriber {
        [Reactive] public partial int Index { get; set; }
        [Reactive] public partial int SelectedIndex { get; set; }
        [Reactive] public partial ExpDisMode DisplayMode { get; set; }
        [Reactive] public partial UExpressionDescriptor? Descriptor { get; set; }
        public string Abbr {
            get{
                if (Descriptor == null) {
                    return "";
                }
                return Descriptor.abbr;
            }
        }
        public ObservableCollection<UExpressionDescriptor> Descriptors => descriptors;
        public string Header => header.Value;
        [Reactive] public partial IBrush TagBrush { get; set; }
        [Reactive] public partial IBrush Background { get; set; }

        ObservableCollection<UExpressionDescriptor> descriptors = new ObservableCollection<UExpressionDescriptor>();
        ObservableAsPropertyHelper<string> header;
        private UTrack? track;

        public ExpSelectorViewModel() {
            DocManager.Inst.AddSubscriber(this);
            // A track-type swap keeps the same track object; rebuild the selector
            // list so Instrument tracks hide expressions they cannot use.
            MessageBus.Current.Listen<TracksRefreshEvent>()
                .Subscribe(_ => OnListChange());
            this.WhenAnyValue(x => x.DisplayMode)
                .Subscribe(_ => RefreshBrushes());
            this.WhenAnyValue(x => x.Descriptor)
                .Select(descriptor => descriptor == null ? string.Empty : descriptor.abbr.ToUpperInvariant())
                .ToProperty(this, x => x.Header, out header);
            this.WhenAnyValue(x => x.Descriptor)
                .OfType<UExpressionDescriptor>()
                .Subscribe(SelectionChanged);
            this.WhenAnyValue(x => x.Index, x => x.Descriptors)
                .Subscribe(tuple => {
                    SetExp(DocManager.Inst.Project.expSelectors[tuple.Item1]);
                });
            MessageBus.Current.Listen<ThemeChangedEvent>()
                .Subscribe(_ => RefreshBrushes());
            TagBrush = ThemeManager.ExpNameBrush;
            Background = ThemeManager.ExpBrush;
            OnListChange();
        }

        public void SetTrack(UTrack? track) {
            this.track = track;
            OnListChange();
        }

        public bool SetExp(string abbr) {
            if(Descriptors.Any(d => d.abbr == abbr)) {
                Descriptor = Descriptors.First(d => d.abbr == abbr);
                return true;
            } else {
                if (Descriptors != null && Descriptors.Count > Index) {
                    Descriptor = Descriptors[Index];
                }
                return false;
            }
        }

        public void OnSelected(bool store) {
            if (DisplayMode != ExpDisMode.Visible && Descriptor != null) {
                DocManager.Inst.ExecuteCmd(new SelectExpressionNotification(Descriptor.abbr, Index, true));
            }
            if(store) {
                var project = DocManager.Inst.Project;
                project.expSecondary = project.expPrimary;
                project.expPrimary = Index;
            }
        }

        void SelectionChanged(UExpressionDescriptor? descriptor) {
            if (descriptor != null) {
                DocManager.Inst.ExecuteCmd(new SelectExpressionNotification(descriptor.abbr, Index, DisplayMode != ExpDisMode.Visible));
            }
            if (!string.IsNullOrEmpty(Abbr)) {
                DocManager.Inst.Project.expSelectors[Index] = Abbr;
            }
        }

        public void OnNext(UCommand cmd, bool isUndo) {
            if (cmd is LoadProjectNotification ||
                cmd is LoadPartNotification ||
                cmd is ConfigureExpressionsCommand) {
                OnListChange();
            } else if (cmd is SelectExpressionNotification) {
                OnSelectExp((SelectExpressionNotification)cmd);
            }
        }

        private void OnListChange() {
            var project = DocManager.Inst.Project;
            var selectedIndex = SelectedIndex;
            var currentAbbr = Descriptor?.abbr;
            Descriptors.Clear();
            if (track != null) {
                foreach (var descriptor in track.GetSupportedPianoRollExps(project)) {
                    Descriptors.Add(descriptor);
                }
            } else {
                foreach (var descriptor in project.expressions.Values) {
                    Descriptors.Add(descriptor);
                }
            }
            if (selectedIndex >= descriptors.Count) {
                selectedIndex = Math.Max(0, descriptors.Count - 1);
            }
            SelectedIndex = selectedIndex;
            if (Descriptor != null) {
                // If the current expression was hidden (e.g. PITD on an Instrument
                // track, or a built-in-only curve after switching to a hosted synth),
                // move the selector to a supported expression instead of keeping a
                // stale, unusable item displayed.
                var current = descriptors.FirstOrDefault(d => d.abbr == currentAbbr);
                if (current != null) {
                    Descriptor = current;
                    SelectedIndex = descriptors.IndexOf(current);
                } else if (descriptors.Count > 0) {
                    selectedIndex = Math.Clamp(selectedIndex, 0, descriptors.Count - 1);
                    SelectedIndex = selectedIndex;
                    Descriptor = descriptors[selectedIndex];
                } else {
                    Descriptor = null;
                }
            }
        }

        private void OnSelectExp(SelectExpressionNotification cmd) {
            if (Descriptors.Count == 0) {
                return;
            }
            if (cmd.SelectorIndex == Index) {
                var target = Descriptors.FirstOrDefault(d => d.abbr == cmd.ExpKey);
                if (target != null && Descriptors[SelectedIndex].abbr != cmd.ExpKey) {
                    SelectedIndex = Descriptors.IndexOf(target);
                }
                DisplayMode = ExpDisMode.Visible;
            } else if (cmd.UpdateShadow) {
                DisplayMode = DisplayMode == ExpDisMode.Visible ? ExpDisMode.Shadow : ExpDisMode.Hidden;
            }
        }

        private void RefreshBrushes() {
            TagBrush = DisplayMode == ExpDisMode.Visible
                    ? ThemeManager.ExpActiveNameBrush
                    : DisplayMode == ExpDisMode.Shadow
                    ? ThemeManager.ExpShadowNameBrush
                    : ThemeManager.ExpNameBrush;
            Background = DisplayMode == ExpDisMode.Visible
                    ? ThemeManager.ExpActiveBrush
                    : DisplayMode == ExpDisMode.Shadow
                    ? ThemeManager.ExpShadowBrush
                    : ThemeManager.ExpBrush;
        }
    }
}
