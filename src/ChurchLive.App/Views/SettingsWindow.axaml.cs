using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using ChurchLive.App.ViewModels;

namespace ChurchLive.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() => AvaloniaXamlLoader.Load(this);

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        (DataContext as SettingsViewModel)?.Detach();
        Close(false);
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var error = vm.Validate();
        vm.Error = error ?? "";
        if (error is null) Close(true);
    }
}
