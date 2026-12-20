using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using ChurchLive.App.ViewModels;

namespace ChurchLive.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.ShowSettingsDialog = settings => new SettingsWindow { DataContext = settings }.ShowDialog<bool>(this);
            }
        };
    }
}
