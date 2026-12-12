using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CasparBridge.App.Services;
using CasparBridge.App.ViewModels;
using CasparBridge.Core.Config;
using Serilog;
using Serilog.Extensions.Logging;

namespace CasparBridge.App;

/// <summary>
/// Starts the bridge with the saved configuration, shows the window and the tray icon.
/// Closing the window hides it; the bridge keeps running until Exit in the tray menu.
/// Arguments: --minimized (start in the tray), --config &lt;file&gt; (default %AppData%\CasparBridge\config.json).
/// </summary>
public partial class App : Application
{
    private const string InstanceName = @"Local\CasparBridge.App";

    private Mutex? _instance;
    private EventWaitHandle? _showRequest;
    private SerilogLoggerFactory? _loggers;
    private BridgeService? _service;
    private MainViewModel? _vm;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single instance: a second start brings the running window to the front instead.
        _instance = new Mutex(true, InstanceName, out var first);
        if (!first)
        {
            if (EventWaitHandle.TryOpenExisting(InstanceName + ".Show", out var request))
                request.Set();
            Shutdown();
            return;
        }
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, -1, false);

        var configPath = ArgValue(e.Args, "--config") ?? BridgeConfig.DefaultPath;
        var logDir = Path.Combine(Path.GetDirectoryName(BridgeConfig.DefaultPath)!, "logs");
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(Path.Combine(logDir, "app-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14,
                restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Information)
            .CreateLogger();
        _loggers = new SerilogLoggerFactory(Log.Logger);
        DispatcherUnhandledException += OnUnhandledException;

        _service = new BridgeService(configPath, _loggers);
        _vm = new MainViewModel(_service);
        _window = new MainWindow { DataContext = _vm, Icon = AppIcons.GetImageSource(Health.Off) };
        _window.Closing += OnWindowClosing;
        _vm.PropertyChanged += OnHealthChanged;
        _tray = new TrayIcon(_vm, ShowWindow, () => _ = _service.RestartAsync(), () => _ = ExitAsync());

        if (!e.Args.Contains("--minimized"))
            _window.Show();

        await _service.StartAsync();
        _vm.Settings.Load();
    }

    private static string? ArgValue(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private void OnHealthChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Overall) && _window is not null && _vm is not null)
            _window.Icon = AppIcons.GetImageSource(_vm.Overall);
    }

    private void ShowWindow()
    {
        if (_window is null || _exiting)
            return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting)
            return;
        e.Cancel = true;
        _window?.Hide();
        _tray?.ShowStillRunningHint();
    }

    private async Task ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        _tray?.Dispose();
        _window?.Close();
        if (_service is not null)
            await _service.DisposeAsync();
        Log.Information("Exit");
        await Log.CloseAndFlushAsync();
        _loggers?.Dispose();
        _showRequest?.Dispose();
        _instance?.ReleaseMutex();
        _instance?.Dispose();
        Shutdown();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled exception");
        MessageBox.Show(e.Exception.Message, "CasparCG DMX Bridge", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
