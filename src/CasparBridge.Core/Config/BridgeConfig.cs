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

    public string Name { get; set; } = "Warstwa 1";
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
            yield return $"{Name}: universe sACN poza zakresem 1–63999";
        if (Protocol == DmxProtocol.ArtNet && Universe > 32767)
            yield return $"{Name}: universe Art-Net poza zakresem 0–32767";
        if (StartAddress < 1 || StartAddress + Footprint - 1 > 512)
            yield return $"{Name}: adres startowy poza zakresem 1–{512 - Footprint + 1}";
        if (CasparChannel < 1)
            yield return $"{Name}: kanał Caspara musi być ≥ 1";
        if (CasparLayer < 0)
            yield return $"{Name}: warstwa Caspara musi być ≥ 0";
        if (DebounceMs < 0)
            yield return $"{Name}: debounce nie może być ujemny";
    }
}

public sealed class BridgeConfig
{
    public CasparConfig Caspar { get; set; } = new();
    public SacnConfig Sacn { get; set; } = new();
    public ArtNetConfig ArtNet { get; set; } = new();
    public List<LayerConfig> Layers { get; set; } = [new()];

    public IEnumerable<string> Validate() => Layers.SelectMany(l => l.Validate());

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
               ?? throw new InvalidDataException($"Pusty plik konfiguracji: {path}");
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
