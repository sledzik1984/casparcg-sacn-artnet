using System.Net;
using System.Net.Sockets;
using CasparBridge.Amcp;
using CasparBridge.Core;
using CasparBridge.Core.Config;
using CasparBridge.Dmx.Sacn;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

// Headless runner for development until the WPF app exists.
//   CasparBridge.Cli [run] [--config <path>]
//   CasparBridge.Cli send --values 1,2,20 [--universe 1] [--start 1] [--priority 100] [--seconds 3] [--target <ip>] [--interface <ip>]

Console.OutputEncoding = System.Text.Encoding.UTF8;

var command = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "run";
var options = ParseOptions(args.SkipWhile(a => !a.StartsWith("--")).ToArray());

try
{
    return command switch
    {
        "run" => await RunAsync(options),
        "send" => await SendAsync(options),
        _ => Usage(),
    };
}
catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task<int> RunAsync(Dictionary<string, string> options)
{
    var configPath = options.GetValueOrDefault("config") ?? BridgeConfig.DefaultPath;
    var logDir = Path.Combine(Path.GetDirectoryName(BridgeConfig.DefaultPath)!, "logs");

    Log.Logger = new LoggerConfiguration()
        .MinimumLevel.Debug()
        .WriteTo.Console(restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Information,
            outputTemplate: "{Timestamp:HH:mm:ss.fff} {Level:u3} {Message:lj}{NewLine}{Exception}")
        .WriteTo.File(Path.Combine(logDir, "bridge-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
        .CreateLogger();

    try
    {
        var config = BridgeConfig.LoadOrCreate(configPath);
        Log.Information("Konfiguracja: {Path}", configPath);
        foreach (var l in config.Layers)
            Log.Information("Warstwa \"{Name}\": universe {Universe} adres {Address} → Caspar {Target}, debounce {Debounce} ms, utrata sygnału: {Loss}",
                l.Name, l.Universe, l.StartAddress, l.Target, l.DebounceMs, l.OnSignalLoss);

        using var loggers = new SerilogLoggerFactory(Log.Logger);
        var receiver = new SacnReceiver(new SacnReceiverOptions
        {
            InterfaceAddress = string.IsNullOrWhiteSpace(config.Sacn.InterfaceAddress) ? null : IPAddress.Parse(config.Sacn.InterfaceAddress),
            Port = config.Sacn.Port,
            SourceTimeoutMs = config.Sacn.SourceTimeoutMs,
        }, loggers.CreateLogger<SacnReceiver>());

        await using var engine = new BridgeEngine(config, new AmcpClient(), receiver, loggers);
        engine.Start();

        var stop = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
        Log.Information("Działa. Ctrl+C kończy.");
        await stop.Task;
        Log.Information("Zatrzymywanie...");
        return 0;
    }
    finally
    {
        await Log.CloseAndFlushAsync();
    }
}

static async Task<int> SendAsync(Dictionary<string, string> options)
{
    var universe = ushort.Parse(options.GetValueOrDefault("universe", "1"));
    var start = int.Parse(options.GetValueOrDefault("start", "1"));
    var priority = byte.Parse(options.GetValueOrDefault("priority", "100"));
    var seconds = double.Parse(options.GetValueOrDefault("seconds", "3"), System.Globalization.CultureInfo.InvariantCulture);
    var port = int.Parse(options.GetValueOrDefault("port", SacnPacket.Port.ToString()));
    var values = (options.GetValueOrDefault("values") ?? throw new ArgumentException("Brak --values, np. --values 1,2,20"))
        .Split(',', StringSplitOptions.TrimEntries).Select(byte.Parse).ToArray();

    if (start < 1 || start + values.Length - 1 > 512)
        throw new ArgumentException("Wartości wychodzą poza universe.");

    var data = new byte[512];
    values.CopyTo(data, start - 1);

    var target = options.TryGetValue("target", out var t) ? IPAddress.Parse(t) : SacnPacket.MulticastGroup(universe);
    using var udp = new UdpClient(AddressFamily.InterNetwork);
    if (options.TryGetValue("interface", out var nic))
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Parse(nic).GetAddressBytes());
    var endpoint = new IPEndPoint(target, port);

    var cid = Guid.NewGuid();
    byte sequence = 0;
    async Task Send(SacnOptions flags)
    {
        var packet = SacnPacket.Write(new SacnDataPacket(cid, "CasparBridge test sender", priority, 0, sequence++, flags, universe, 0, data));
        await udp.SendAsync(packet, endpoint);
    }

    Console.WriteLine($"sACN → {endpoint}, universe {universe}, adres {start}: [{string.Join(", ", values)}], priorytet {priority}, {seconds} s");
    var until = DateTime.UtcNow.AddSeconds(seconds);
    while (DateTime.UtcNow < until)
    {
        await Send(SacnOptions.None);
        await Task.Delay(25); // ~40 Hz
    }
    for (var i = 0; i < 3; i++)
        await Send(SacnOptions.StreamTerminated);
    return 0;
}

static Dictionary<string, string> ParseOptions(string[] args)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--"))
            throw new ArgumentException($"Nieoczekiwany argument: {args[i]}");
        var key = args[i][2..];
        result[key] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
    }
    return result;
}

static int Usage()
{
    Console.WriteLine("""
        CasparBridge.Cli [run] [--config <plik.json>]
        CasparBridge.Cli send --values 1,2,20 [--universe 1] [--start 1] [--priority 100] [--seconds 3] [--target <ip>] [--interface <ip>]
        """);
    return 1;
}
