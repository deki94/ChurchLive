using System.Windows;
using ChurchLive.Shared;

namespace ChurchLive.App.Views;

public partial class StreamKeysWindow : Window
{
    private readonly ChurchLiveConfig _config;

    public StreamKeysWindow(ChurchLiveConfig config)
    {
        InitializeComponent();
        _config = config;
        ServerBox.Text = config.Engine.YouTube.ServerUrl;
        KeyHint.Text = config.Engine.YouTube.HasKey
            ? "Kľúč je uložený. Nechaj pole prázdne, ak ho nechceš meniť."
            : "Kľúč zatiaľ nie je uložený.";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var server = ServerBox.Text.Trim();
        if (!server.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) &&
            !server.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Server musí začínať rtmp:// alebo rtmps://", "Kľúče streamu");
            return;
        }

        _config.Engine.YouTube.ServerUrl = server;
        if (KeyBox.Password.Length > 0)
        {
            _config.Engine.YouTube.ProtectedStreamKey = SecretProtector.Protect(KeyBox.Password.Trim());
        }

        DialogResult = true;
    }
}
