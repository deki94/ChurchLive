using ChurchLive.Core.Ptz;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ChurchLive.App.ViewModels;
using ChurchLive.App.Views;
using ChurchLive.Core.Atem;
using ChurchLive.Core.Engine;
using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.App;

public partial class App : Application
{
    private AtemService? _atem;
    private PtzService? _ptz;
    private MainViewModel? _mainViewModel;
    private EngineSupervisor? _engine;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Logging.Init("App");
        Log.Information("ChurchLive UI starting (ATEM SDK in build: {Sdk})", AtemSupport.HardwareAvailable);

        // Never let an exception on the UI thread close the window during a service: log it and carry on.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "Unhandled UI exception");
            e.Handled = true;
        };

        var config = ConfigStore.Load();
        // Read on every connect, so switching the simulator in Settings takes effect without a restart.
        _atem = new AtemService(config.Atem, () => AtemSupport.Create(config.Atem.UseSimulator || !AtemSupport.HardwareAvailable));
        _engine = new EngineSupervisor(EnginePath());
        _ptz = new PtzService();
        _ptz.Configure(config);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel(config, _atem, _engine, _ptz);
            _mainViewModel = vm;
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) => Shutdown();
        }

        _atem.Start();
        _engine.Start();
        base.OnFrameworkInitializationCompleted();
    }

    private static string EnginePath()
    {
        var name = OperatingSystem.IsWindows() ? "ChurchLive.Engine.exe" : "ChurchLive.Engine";
        return Path.Combine(AppContext.BaseDirectory, name);
    }

    private void Shutdown()
    {
        // The engine process keeps streaming on purpose; only our connections are closed.
        try
        {
            _mainViewModel?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(1));
            _ptz?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            _atem?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
            _engine?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Shutdown cleanup failed");
        }

        Log.Information("ChurchLive UI exiting");
        Log.CloseAndFlush();
    }
}
