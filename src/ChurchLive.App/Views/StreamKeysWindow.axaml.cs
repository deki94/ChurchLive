using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using ChurchLive.Shared;

namespace ChurchLive.App.Views;

public partial class StreamKeysWindow : Window
{
    private readonly ChurchLiveConfig? _config;

    // Required by the Avalonia XAML loader / designer.
    public StreamKeysWindow() => AvaloniaXamlLoader.Load(this);

    public StreamKeysWindow(ChurchLiveConfig config) : this()
    {
        _config = config;
        this.FindControl<TextBox>("ServerBox")!.Text = config.Engine.YouTube.ServerUrl;
        this.FindControl<TextBlock>("KeyHint")!.Text = config.Engine.YouTube.HasKey
            ? "A key is saved. Leave the field empty to keep it."
            : "No key saved yet.";
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_config is null) return;
        var server = (this.FindControl<TextBox>("ServerBox")!.Text ?? "").Trim();
        var key = (this.FindControl<TextBox>("KeyBox")!.Text ?? "").Trim();
        var error = this.FindControl<TextBlock>("ErrorText")!;

        if (!server.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) &&
            !server.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase))
        {
            error.Text = "The server must start with rtmp:// or rtmps://";
            error.IsVisible = true;
            return;
        }

        if (key.Length > 0 && !OperatingSystem.IsWindows())
        {
            error.Text = "Encrypted key storage is only available on Windows for now.";
            error.IsVisible = true;
            return;
        }

        _config.Engine.YouTube.ServerUrl = server;
        if (key.Length > 0 && OperatingSystem.IsWindows())
        {
            _config.Engine.YouTube.ProtectedStreamKey = SecretProtector.Protect(key);
        }

        Close(true);
    }
}
