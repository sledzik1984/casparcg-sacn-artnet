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

public sealed class CasparConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5250;
}

public sealed class SacnConfig
{
    /// <summary>Local IPv4 address of the NIC for multicast. Empty = all NICs.</summary>
    public string? InterfaceAddress { get; set; }
    public int Port { get; set; } = 5568;
    public int SourceTimeoutMs { get; set; } = 2500;
}

/// <summary>One fixture on the desk = one Caspar layer.</summary>
public sealed class LayerConfig
{
    /// <summary>Channels used by the fixture (v1 map: bank, slot, transport).</summary>
    public const int Footprint = 3;

    public string Name { get; set; } = "Warstwa 1";
    public ushort Universe { get; set; } = 1;
    /// <summary>DMX start address, 1-based.</summary>
    public int StartAddress { get; set; } = 1;
    public int CasparChannel { get; set; } = 1;
    public int CasparLayer { get; set; } = 10;
    /// <summary>How long bank/slot/transport must be stable before they are acted on.</summary>
    public int DebounceMs { get; set; } = 100;
    public SignalLossBehavior OnSignalLoss { get; set; } = SignalLossBehavior.Hold;

    [JsonIgnore]
    public string Target => $"{CasparChannel}-{CasparLayer}";

    public IEnumerable<string> Validate()
    {
        if (Universe is < 1 or > 63999)
            yield return $"{Name}: universe poza zakresem 1–63999";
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
