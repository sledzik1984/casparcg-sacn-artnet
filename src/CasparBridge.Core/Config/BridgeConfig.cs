using System.Text.Json;
using System.Text.Json.Serialization;

namespace CasparBridge.Core.Config;

public enum SignalLossBehavior
{
    /// <summary>Keep the layer as it is.</summary>
    Hold,
    /// <summary>CLEAR the layer.</summary>
    Clear,
}

public enum DmxProtocol
{
    Sacn,
    ArtNet,
}

public sealed class CasparConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5250;
    /// <summary>Used for fade times when the channel's video mode cannot be read with INFO.</summary>
    public double FallbackFps { get; set; } = 25;
}

public sealed class SacnConfig
{
    /// <summary>Local IPv4 address of the NIC for multicast. Empty = all NICs.</summary>
    public string? InterfaceAddress { get; set; }
    public int Port { get; set; } = 5568;
    public int SourceTimeoutMs { get; set; } = 2500;
}

public sealed class ArtNetConfig
{
    public int Port { get; set; } = 6454;
    /// <summary>Art-Net repeats unchanged data only every ~4 s; keep this well above that.</summary>
    public int SourceTimeoutMs { get; set; } = 10000;
}

/// <summary>One fixture on the desk = one Caspar layer.</summary>
public sealed class LayerConfig
{
    public static int Footprint => Layers.ChannelMap.Footprint;

    public string Name { get; set; } = "Layer 1";
    public DmxProtocol Protocol { get; set; } = DmxProtocol.Sacn;
    /// <summary>sACN universe 1–63999, or Art-Net port-address 0–32767 (Net·256 + SubNet·16 + Universe).</summary>
    public ushort Universe { get; set; } = 1;
    /// <summary>DMX start address, 1-based.</summary>
    public int StartAddress { get; set; } = 1;
    public int CasparChannel { get; set; } = 1;
    public int CasparLayer { get; set; } = 10;
    /// <summary>How long bank/slot/transport must be stable before they are acted on.</summary>
    public int DebounceMs { get; set; } = 100;
    public SignalLossBehavior OnSignalLoss { get; set; } = SignalLossBehavior.Hold;
    /// <summary>Send MIXER commands (opacity, volume, position, scale, rotation). Off = clip control only.</summary>
    public bool ControlMixer { get; set; } = true;

    [JsonIgnore]
    public string Target => $"{CasparChannel}-{CasparLayer}";

    public IEnumerable<string> Validate()
    {
        if (Protocol == DmxProtocol.Sacn && Universe is < 1 or > 63999)
            yield return $"{Name}: sACN universe out of range 1–63999";
        if (Protocol == DmxProtocol.ArtNet && Universe > 32767)
            yield return $"{Name}: Art-Net universe out of range 0–32767";
        if (StartAddress < 1 || StartAddress + Footprint - 1 > 512)
            yield return $"{Name}: start address out of range 1–{512 - Footprint + 1}";
        if (CasparChannel < 1)
            yield return $"{Name}: Caspar channel must be ≥ 1";
        if (CasparLayer < 0)
            yield return $"{Name}: Caspar layer must be ≥ 0";
        if (DebounceMs < 0)
            yield return $"{Name}: debounce must not be negative";
    }
}

public sealed class BridgeConfig
{
    public CasparConfig Caspar { get; set; } = new();
    public SacnConfig Sacn { get; set; } = new();
    public ArtNetConfig ArtNet { get; set; } = new();
    public List<LayerConfig> Layers { get; set; } = [new()];

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Caspar.Host))
            yield return "Caspar host is empty";
        if (Caspar.Port is < 1 or > 65535)
            yield return "Caspar port out of range 1–65535";
        if (Caspar.FallbackFps <= 0)
            yield return "Fallback fps must be > 0";
        if (!string.IsNullOrWhiteSpace(Sacn.InterfaceAddress)
            && !(System.Net.IPAddress.TryParse(Sacn.InterfaceAddress, out var nic) && nic.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
            yield return $"sACN interface is not an IPv4 address: {Sacn.InterfaceAddress}";
        if (Sacn.Port is < 1 or > 65535 || ArtNet.Port is < 1 or > 65535)
            yield return "DMX port out of range 1–65535";
        if (Sacn.SourceTimeoutMs <= 0 || ArtNet.SourceTimeoutMs <= 0)
            yield return "Source timeout must be > 0";
        if (Layers.Count == 0)
            yield return "No layers configured";

        foreach (var error in Layers.SelectMany(l => l.Validate()))
            yield return error;

        foreach (var group in Layers.GroupBy(l => l.Target).Where(g => g.Count() > 1))
            yield return $"Caspar layer {group.Key} is used by more than one layer: {string.Join(", ", group.Select(l => l.Name))}";
    }

    /// <summary>Deep copy (through JSON), for editing without touching the running configuration.</summary>
    public BridgeConfig Clone() =>
        JsonSerializer.Deserialize<BridgeConfig>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CasparBridge", "config.json");

    /// <summary>Loads the config, writing a default one first when the file does not exist.</summary>
    public static BridgeConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var config = new BridgeConfig();
            config.Save(path);
            return config;
        }
        return JsonSerializer.Deserialize<BridgeConfig>(File.ReadAllText(path), JsonOptions)
               ?? throw new InvalidDataException($"Empty config file: {path}");
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
