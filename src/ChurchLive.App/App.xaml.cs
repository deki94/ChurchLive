using System.IO;
using System.Windows;
using System.Windows.Threading;
using ChurchLive.Atem;
using ChurchLive.Core.Atem;
using ChurchLive.Core.Engine;
using ChurchLive.Shared;
using ChurchLive.App.ViewModels;
using ChurchLive.App.Views;
using MainWindow = ChurchLive.App.Views.MainWindow;
using Serilog;

namespace ChurchLive.App;

public partial class App : Application
{
    private AtemService? _atem;
    private EngineSupervisor? _engine;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Logging.Init("App");
        Log.Information("ChurchLive UI starting (ATEM SDK in build: {Sdk})", AtemSwitcherFactory.HardwareSupportAvailable);

        // Never let an exception on the UI thread close the window during a service: log it and carry on.
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var config = ConfigStore.Load();
        var useSimulator = config.Atem.UseSimulator || !AtemSwitcherFactory.HardwareSupportAvailable;
        _atem = new AtemService(config.Atem, () => AtemSwitcherFactory.Create(useSimulator));
        _engine = new EngineSupervisor(Path.Combine(AppContext.BaseDirectory, "ChurchLive.Engine.exe"));

        var vm = new MainViewModel(config, _atem, _engine, useSimulator);
        var window = new MainWindow { DataContext = vm };
        MainWindow = window;
        window.Show();

        _atem.Start();
        _engine.Start();
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // The engine process keeps streaming on purpose; only our connections are closed.
        try
        {
            _atem?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
            _engine?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Shutdown cleanup failed");
        }

        Log.Information("ChurchLive UI exiting");
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
