using CasparBridge.Core;
using CasparBridge.Core.Config;
using Microsoft.Extensions.Logging;

namespace CasparBridge.App.Services;

/// <summary>
/// Owns the running <see cref="BridgeEngine"/>: loads the configuration, starts the engine and restarts it
/// when the configuration changes. Call from the UI thread.
/// </summary>
public sealed class BridgeService(string configPath, ILoggerFactory loggers) : IAsyncDisposable
{
    private readonly ILogger _log = loggers.CreateLogger<BridgeService>();

    public string ConfigPath { get; } = configPath;

    /// <summary>The configuration in use (or the default one when the file could not be read).</summary>
    public BridgeConfig Config { get; private set; } = new();

    /// <summary>Null while stopped.</summary>
    public BridgeEngine? Engine { get; private set; }

    /// <summary>Why the configuration could not be loaded or the engine could not start; null when running.</summary>
    public string? Error { get; private set; }

    /// <summary>Raised after the engine was started, restarted or stopped.</summary>
    public event Action? EngineChanged;

    public async Task StartAsync()
    {
        try
        {
            Config = BridgeConfig.LoadOrCreate(ConfigPath);
        }
        catch (Exception ex)
        {
            _log.LogError("Cannot read {Path}: {Error}", ConfigPath, ex.Message);
            Config = new BridgeConfig();
            Error = $"Cannot read {ConfigPath}: {ex.Message}";
            EngineChanged?.Invoke();
            return;
        }
        await RestartAsync();
    }

    /// <summary>Saves the configuration and restarts the engine with it.</summary>
    public async Task ApplyAsync(BridgeConfig config)
    {
        config.Save(ConfigPath);
        _log.LogInformation("Config saved: {Path}", ConfigPath);
        Config = config;
        await RestartAsync();
    }

    public async Task RestartAsync()
    {
        await StopEngineAsync();

        var errors = Config.Validate().ToList();
        if (errors.Count > 0)
        {
            Error = "Invalid configuration: " + string.Join("; ", errors);
            _log.LogError("{Error}", Error);
            EngineChanged?.Invoke();
            return;
        }

        BridgeEngine? engine = null;
        try
        {
            // The engine keeps its own copy, so later edits in the UI cannot change it while it runs.
            engine = BridgeFactory.Create(Config.Clone(), loggers);
            engine.Start();
            Engine = engine;
            Error = null;
            _log.LogInformation("Bridge started: {Layers} layer(s), Caspar {Host}:{Port}",
                Config.Layers.Count, Config.Caspar.Host, Config.Caspar.Port);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Bridge failed to start");
            Error = "Bridge failed to start: " + ex.Message;
            if (engine is not null)
                await engine.DisposeAsync();
        }
        EngineChanged?.Invoke();
    }

    private async Task StopEngineAsync()
    {
        if (Engine is not { } engine)
            return;
        Engine = null;
        await engine.DisposeAsync();
        _log.LogInformation("Bridge stopped");
    }

    public async ValueTask DisposeAsync()
    {
        await StopEngineAsync();
    }
}
