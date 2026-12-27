using System.Collections.Generic;
using System.Windows.Input;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;

namespace OpenUtau.App.ViewModels {
    public class MenuItemViewModel {
        public string? Header { get; set; }
        public ICommand? Command { get; set; }
        public object? CommandParameter { get; set; }
        public IList<MenuItemViewModel>? Items { get; set; }
        public double Height { get; set; } = 24;
        public bool IsChecked { get; set; } = false;
        public KeyGesture? InputGesture { get; set; }
        public bool IsEnabled { get; set; } = true;
        public object? Icon { get; set; }

        public MenuItemViewModel() { }
        public MenuItemViewModel(bool isChecked) {
            IsChecked = isChecked;
            Dispatcher.UIThread.Post(() => {
                Icon = new Path {
                    IsVisible = isChecked,
                    Classes = { "checkmenu" },
                };
            });
        }
    }

}
