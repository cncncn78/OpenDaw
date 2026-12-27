using System;
using System.Collections.ObjectModel;
using Avalonia.Media;
using OpenUtau.Core;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace OpenUtau.App.ViewModels {
    public class NoteParameterSelectionEvent {
        public int Index { get; }
        public NoteParameterSelectionEvent(int index) {
            Index = index;
        }
    }

    /// <summary>
    /// One of the three fixed note parameter slots: velocity, pan and volume.
    /// </summary>
    public class NoteParameterSelectorViewModel : ViewModelBase {
        public static readonly string[] ParameterNames = { "力度", "声像", "音量" };
        public ObservableCollection<string> Descriptors { get; } = new();
        private int index;
        private string descriptor = string.Empty;
        public int Index {
            get => index;
            set {
                value = Math.Clamp(value, 0, ParameterNames.Length - 1);
                if (index == value && Descriptors.Count > 0) {
                    return;
                }
                index = value;
                Descriptors.Clear();
                Descriptors.Add(ParameterNames[index]);
                Descriptor = ParameterNames[index];
                RefreshBrushes();
            }
        }
        public string Descriptor {
            get => descriptor;
            set {
                this.RaiseAndSetIfChanged(ref descriptor, value);
                this.RaisePropertyChanged(nameof(Header));
            }
        }
        public string Header => string.IsNullOrEmpty(Descriptor) ? string.Empty : Descriptor;
        private IBrush tagBrush = ThemeManager.NoteParameterNameBrush;
        public IBrush TagBrush {
            get => tagBrush;
            private set => this.RaiseAndSetIfChanged(ref tagBrush, value);
        }
        private IBrush background = ThemeManager.NoteParameterBrush;
        public IBrush Background {
            get => background;
            private set => this.RaiseAndSetIfChanged(ref background, value);
        }

        public NoteParameterSelectorViewModel() {
            MessageBus.Current.Listen<ThemeChangedEvent>()
                .Subscribe(_ => RefreshBrushes());
            MessageBus.Current.Listen<NoteParameterSelectionEvent>()
                .Subscribe(e => RefreshBrushes(e.Index == Index));
            RefreshBrushes();
        }

        public void OnSelected(bool store) {
            NoteParameterCanvasSelection.SetActive(Index);
        }

        private void RefreshBrushes(bool? activeOverride = null) {
            bool active = activeOverride ?? NoteParameterCanvasSelection.IsActive(Index);
            if (active) {
                TagBrush = ThemeManager.NoteParameterActiveNameBrush;
                Background = ThemeManager.NoteParameterActiveBrush;
            } else {
                TagBrush = ThemeManager.NoteParameterNameBrush;
                Background = ThemeManager.NoteParameterBrush;
            }
        }
    }

    public static class NoteParameterCanvasSelection {
        private static int activeIndex;
        public static int ActiveIndex => activeIndex;
        public static void SetActive(int index) {
            activeIndex = Math.Clamp(index, 0, NoteParameterSelectorViewModel.ParameterNames.Length - 1);
            MessageBus.Current.SendMessage(new NoteParameterSelectionEvent(activeIndex));
        }
        public static bool IsActive(int index) => activeIndex == index;
    }
}
