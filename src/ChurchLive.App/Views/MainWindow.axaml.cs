using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using ChurchLive.App.ViewModels;

namespace ChurchLive.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);

        // While the operator drags the zoom slider, camera position reports must not move it back.
        var zoom = this.FindControl<Slider>("ZoomSlider");
        if (zoom is not null)
        {
            zoom.AddHandler(PointerPressedEvent, (_, _) => (DataContext as MainViewModel)?.Ptz.SetZoomDragging(true), RoutingStrategies.Tunnel, handledEventsToo: true);
            zoom.AddHandler(PointerReleasedEvent, (_, _) => (DataContext as MainViewModel)?.Ptz.SetZoomDragging(false), RoutingStrategies.Tunnel, handledEventsToo: true);
            zoom.AddHandler(PointerCaptureLostEvent, (_, _) => (DataContext as MainViewModel)?.Ptz.SetZoomDragging(false), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        }
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.ShowSettingsDialog = settings => new SettingsWindow { DataContext = settings }.ShowDialog<bool>(this);
                vm.Ptz.AskPresetName = current =>
                    new TextPromptWindow("Preset name", "Name shown on the preset button (empty = no name)", current).ShowDialog<string?>(this);
            }
        };
    }
}
