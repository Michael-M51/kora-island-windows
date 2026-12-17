using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using KoraIsland.App.Services;
using KoraIsland.App.Views;

namespace KoraIsland.App;
public partial class App : Application
{
    private SingleInstance? _instance;
    private AppController? _controller;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (ContainerLaunch.RelaunchOutside(e.Args)) { Shutdown(); return; }
            if (e.Args.Length == 2 && e.Args[0] == "--restart-after" && int.TryParse(e.Args[1], out int previousId) && previousId > 0)
            {
                try
                {
                    using var previous = Process.GetProcessById(previousId);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await previous.WaitForExitAsync(timeout.Token);
                }
                catch (ArgumentException) { /* The previous instance has already exited. */ }
            }
            _instance = new SingleInstance();
            if (!_instance.IsPrimary) { await _instance.SignalAsync(Array.IndexOf(e.Args, "--exit") >= 0 ? (byte)2 : (byte)1); Shutdown(); return; }
            if (Array.IndexOf(e.Args, "--exit") >= 0) { Shutdown(); return; }
            _controller = new AppController(Dispatcher);
            ThemeManager.Apply(_controller.Settings);
            var window = new IslandWindow(_controller);
            MainWindow = window;
            _controller.Attach(window);
            _instance.Listen(() => Dispatcher.InvokeAsync(() => _controller?.Reveal()), () => Dispatcher.InvokeAsync(async () => { if (_controller is not null) await _controller.ExitAsync(); }));
            window.Show();
            await _controller.InitializeAsync();
            if (Array.IndexOf(e.Args, "--companions") >= 0) _controller.Open(KoraIsland.Core.IslandModule.Companions);
            AppLog.Write("Application.Started");
        }
        catch (Exception error)
        {
            AppLog.Write("Application.StartupFailed", error);
            MessageBox.Show("Kora Island could not start. See %LOCALAPPDATA%\\Kora\\Island\\app.log for the error code.",
                "Kora Island", MessageBoxButton.OK, MessageBoxImage.Error);
            _controller?.Dispose(); Shutdown(1);
        }
        TaskScheduler.UnobservedTaskException += (_, args) => { AppLog.Write("Task.Unobserved", args.Exception); args.SetObserved(); };
        // Do not swallow unhandled UI exceptions and continue in an unknown state.
        DispatcherUnhandledException += (_, args) => AppLog.Write("Application.Unhandled", args.Exception);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose(); _instance?.Dispose();
        base.OnExit(e);
    }
}
