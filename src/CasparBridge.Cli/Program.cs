using System.Globalization;
using System.Net;
using System.Net.Sockets;
using CasparBridge.Amcp;
using CasparBridge.Core;
using CasparBridge.Core.Config;
using CasparBridge.Dmx;
using CasparBridge.Dmx.ArtNet;
using CasparBridge.Dmx.Sacn;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

// Headless runner for development until the WPF app exists.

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
catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task<int> RunAsync(Dictionary<string, string> options)
{
    var configPath = options.GetValueOrDefault("config") ?? BridgeConfig.DefaultPath;
    var logDir = Path.Combine(Path.GetDirectoryName(BridgeConfig.DefaultPath)!, "logs");
    var verbose = options.ContainsKey("verbose");

    Log.Logger = new LoggerConfiguration()
        .MinimumLevel.Debug()
        .WriteTo.Console(restrictedToMinimumLevel: verbose ? Serilog.Events.LogEventLevel.Debug : Serilog.Events.LogEventLevel.Information,
            outputTemplate: "{Timestamp:HH:mm:ss.fff} {Level:u3} {Message:lj}{NewLine}{Exception}")
        .WriteTo.File(Path.Combine(logDir, "bridge-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
        .CreateLogger();

    try
    {
        var config = BridgeConfig.LoadOrCreate(configPath);
        Log.Information("Config: {Path}", configPath);
        foreach (var l in config.Layers)
            Log.Information("Layer \"{Name}\": {Protocol} universe {Universe} address {Address}–{End} → Caspar {Target}, debounce {Debounce} ms, on signal loss: {Loss}, mixer: {Mixer}",
                l.Name, l.Protocol, l.Universe, l.StartAddress, l.StartAddress + LayerConfig.Footprint - 1, l.Target,
                l.DebounceMs, l.OnSignalLoss, l.ControlMixer ? "yes" : "no");

        using var loggers = new SerilogLoggerFactory(Log.Logger);
        var inputs = new Dictionary<DmxProtocol, IDmxInput>();
        if (config.Layers.Any(l => l.Protocol == DmxProtocol.Sacn))
        {
            inputs[DmxProtocol.Sacn] = new SacnReceiver(new SacnReceiverOptions
            {
                InterfaceAddress = string.IsNullOrWhiteSpace(config.Sacn.InterfaceAddress) ? null : IPAddress.Parse(config.Sacn.InterfaceAddress),
                Port = config.Sacn.Port,
                SourceTimeoutMs = config.Sacn.SourceTimeoutMs,
            }, loggers.CreateLogger<SacnReceiver>());
        }
        if (config.Layers.Any(l => l.Protocol == DmxProtocol.ArtNet))
        {
            inputs[DmxProtocol.ArtNet] = new ArtNetReceiver(new ArtNetReceiverOptions
            {
                Port = config.ArtNet.Port,
                SourceTimeoutMs = config.ArtNet.SourceTimeoutMs,
            }, loggers.CreateLogger<ArtNetReceiver>());
        }

        await using var engine = new BridgeEngine(config, new AmcpClient(), inputs, loggers);
        engine.Start();

        var stop = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
        Log.Information("Running. Press Ctrl+C to stop.");
        await stop.Task;
        Log.Information("Stopping...");
        return 0;
    }
    finally
    {
        await Log.CloseAndFlushAsync();
    }
}

static async Task<int> SendAsync(Dictionary<string, string> options)
{
    var artNet = options.GetValueOrDefault("protocol", "sacn").Equals("artnet", StringComparison.OrdinalIgnoreCase);
    var universe = ushort.Parse(options.GetValueOrDefault("universe", artNet ? "0" : "1"), CultureInfo.InvariantCulture);
    var start = int.Parse(options.GetValueOrDefault("start", "1"), CultureInfo.InvariantCulture);
    var priority = byte.Parse(options.GetValueOrDefault("priority", "100"), CultureInfo.InvariantCulture);
    var seconds = double.Parse(options.GetValueOrDefault("seconds", "3"), CultureInfo.InvariantCulture);
    var port = int.Parse(options.GetValueOrDefault("port", (artNet ? ArtNetPacket.Port : SacnPacket.Port).ToString()), CultureInfo.InvariantCulture);
    var values = ParseValues(options.GetValueOrDefault("values") ?? throw new ArgumentException("Missing --values, e.g. --values 1,2,20"));

    if (start < 1 || start + values.Length - 1 > 512)
        throw new ArgumentException("Values do not fit in the universe.");

    var data = new byte[512];
    values.CopyTo(data, start - 1);

    var target = options.TryGetValue("target", out var t) ? IPAddress.Parse(t)
        : artNet ? IPAddress.Broadcast : SacnPacket.MulticastGroup(universe);
    using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
    if (options.TryGetValue("interface", out var nic))
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Parse(nic).GetAddressBytes());
    var endpoint = new IPEndPoint(target, port);

    var cid = Guid.NewGuid();
    byte sequence = 1;
    byte[] Packet(bool terminate)
    {
        var seq = sequence;
        sequence = (byte)(sequence == 255 ? 1 : sequence + 1);
        return artNet
            ? ArtNetPacket.Write(new ArtDmxPacket(universe, seq, 0, data))
            : SacnPacket.Write(new SacnDataPacket(cid, "CasparBridge test sender", priority, 0, seq,
                terminate ? SacnOptions.StreamTerminated : SacnOptions.None, universe, 0, data));
    }

    Console.WriteLine($"{(artNet ? "Art-Net" : "sACN")} → {endpoint}, universe {universe}, address {start}: [{string.Join(", ", values)}], {seconds} s");
    var until = DateTime.UtcNow.AddSeconds(seconds);
    while (DateTime.UtcNow < until)
    {
        await udp.SendAsync(Packet(false), endpoint);
        await Task.Delay(25); // ~40 Hz
    }
    if (!artNet)
    {
        for (var i = 0; i < 3; i++)
            await udp.SendAsync(Packet(true), endpoint);
    }
    return 0;
}

// "1,2,20" are bytes; "w32768" is a 16-bit value written as two bytes (coarse, fine).
static byte[] ParseValues(string text)
{
    var bytes = new List<byte>();
    foreach (var item in text.Split(',', StringSplitOptions.TrimEntries))
    {
        if (item.StartsWith('w'))
        {
            var word = ushort.Parse(item[1..], CultureInfo.InvariantCulture);
            bytes.Add((byte)(word >> 8));
            bytes.Add((byte)word);
        }
        else
        {
            bytes.Add(byte.Parse(item, CultureInfo.InvariantCulture));
        }
    }
    return bytes.ToArray();
}

static Dictionary<string, string> ParseOptions(string[] args)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--"))
            throw new ArgumentException($"Unexpected argument: {args[i]}");
        var key = args[i][2..];
        result[key] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
    }
    return result;
}

static int Usage()
{
    Console.WriteLine("""
        CasparBridge.Cli [run] [--config <file.json>] [--verbose]
        CasparBridge.Cli send --values 1,2,20,255,255,0,0,w32768 [--protocol sacn|artnet] [--universe N] [--start 1]
                              [--priority 100] [--seconds 3] [--target <ip>] [--interface <ip>]
            values: bytes 0–255; wN = 16-bit value (two channels, coarse + fine)
        """);
    return 1;
}
