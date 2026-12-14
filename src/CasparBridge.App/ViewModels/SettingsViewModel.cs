using System.IO;
using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Input;
using CasparBridge.App.Services;
using CasparBridge.Core.Config;

namespace CasparBridge.App.ViewModels;

public sealed record NicOption(string Address, string Label);

/// <summary>
/// Edits a copy of the configuration. Nothing changes in the running bridge until Apply, which validates,
/// saves the file and restarts the bridge.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly BridgeService _service;
    private BridgeConfig _config = new();
    private LayerConfig? _selectedLayer;
    private string _message = "";
    private bool _messageIsError;

    public SettingsViewModel(BridgeService service)
    {
        _service = service;
        AddLayerCommand = new RelayCommand(AddLayer);
        RemoveLayerCommand = new RelayCommand(RemoveLayer, () => SelectedLayer is not null);
        ApplyCommand = new AsyncCommand(ApplyAsync);
        RevertCommand = new RelayCommand(() => { Load(); Message = ""; });
        ExportGdtfCommand = new RelayCommand(ExportGdtf);
        Load();
    }

    public static DmxProtocol[] Protocols { get; } = Enum.GetValues<DmxProtocol>();
    public static SignalLossBehavior[] SignalLossOptions { get; } = Enum.GetValues<SignalLossBehavior>();

    public string ConfigPath => _service.ConfigPath;

    public CasparConfig Caspar => _config.Caspar;
    public SacnConfig Sacn => _config.Sacn;
    public ArtNetConfig ArtNet => _config.ArtNet;

    public ObservableCollection<LayerConfig> Layers { get; } = [];
    public ObservableCollection<NicOption> Interfaces { get; } = [];

    /// <summary>"0.0.0.0" stands for all interfaces (null in the file): ComboBox does not match an empty string.</summary>
    private const string AllInterfaces = "0.0.0.0";

    public string SacnInterface
    {
        get => string.IsNullOrWhiteSpace(_config.Sacn.InterfaceAddress) ? AllInterfaces : _config.Sacn.InterfaceAddress;
        set => _config.Sacn.InterfaceAddress = string.IsNullOrWhiteSpace(value) || value == AllInterfaces ? null : value;
    }

    /// <summary>The <see cref="Interfaces"/> entry for <see cref="SacnInterface"/>.</summary>
    public NicOption? SelectedInterface
    {
        get => Interfaces.FirstOrDefault(i => i.Address == SacnInterface);
        set
        {
            if (value is not null)
                SacnInterface = value.Address;
            OnPropertyChanged();
        }
    }

    public LayerConfig? SelectedLayer { get => _selectedLayer; set => Set(ref _selectedLayer, value); }

    /// <summary>Validation errors or the result of the last Apply.</summary>
    public string Message { get => _message; private set => Set(ref _message, value); }
    public bool MessageIsError { get => _messageIsError; private set => Set(ref _messageIsError, value); }

    public ICommand AddLayerCommand { get; }
    public ICommand RemoveLayerCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand RevertCommand { get; }
    public ICommand ExportGdtfCommand { get; }

    /// <summary>Saves the GDTF fixture type of one layer, for patching on the desk.</summary>
    private void ExportGdtf()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = Core.Gdtf.GdtfExport.FileName,
            DefaultExt = ".gdtf",
            Filter = "GDTF fixture type (*.gdtf)|*.gdtf",
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            Core.Gdtf.GdtfExport.Save(dialog.FileName, Core.Gdtf.GdtfExport.CurrentVersion);
            MessageIsError = false;
            Message = $"GDTF saved: {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageIsError = true;
            Message = $"Cannot save {dialog.FileName}: {ex.Message}";
        }
    }

    /// <summary>Discards edits and reloads the configuration in use.</summary>
    public void Load()
    {
        _config = _service.Config.Clone();
        Layers.Clear();
        foreach (var layer in _config.Layers)
            Layers.Add(layer);
        SelectedLayer = null;
        LoadInterfaces();
        OnPropertyChanged(string.Empty); // refresh every binding into the new copy
    }

    private void LoadInterfaces()
    {
        Interfaces.Clear();
        Interfaces.Add(new NicOption(AllInterfaces, "All interfaces"));
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            foreach (var address in nic.GetIPProperties().UnicastAddresses
                         .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a.Address)))
            {
                Interfaces.Add(new NicOption(address.Address.ToString(), $"{address.Address} – {nic.Name}"));
            }
        }
        if (_config.Sacn.InterfaceAddress is { } configured && Interfaces.All(i => i.Address != configured))
            Interfaces.Add(new NicOption(configured, $"{configured} – not found"));
    }

    private void AddLayer()
    {
        var last = Layers.LastOrDefault();
        var layer = new LayerConfig { Name = $"Layer {Layers.Count + 1}" };
        if (last is not null)
        {
            layer.Protocol = last.Protocol;
            layer.CasparChannel = last.CasparChannel;
            layer.CasparLayer = last.CasparLayer + 10;
            layer.DebounceMs = last.DebounceMs;
            layer.OnSignalLoss = last.OnSignalLoss;
            layer.ControlMixer = last.ControlMixer;
            // Next fixture right after the previous one, or the start of the next universe when it does not fit.
            var next = last.StartAddress + LayerConfig.Footprint;
            if (next + LayerConfig.Footprint - 1 <= 512)
            {
                layer.Universe = last.Universe;
                layer.StartAddress = next;
            }
            else
            {
                layer.Universe = (ushort)(last.Universe + 1);
                layer.StartAddress = 1;
            }
        }
        Layers.Add(layer);
        SelectedLayer = layer;
    }

    private void RemoveLayer()
    {
        if (SelectedLayer is { } layer)
            Layers.Remove(layer);
    }

    private async Task ApplyAsync()
    {
        _config.Layers = Layers.ToList();
        var errors = _config.Validate().ToList();
        if (errors.Count > 0)
        {
            MessageIsError = true;
            Message = string.Join("\n", errors);
            return;
        }

        try
        {
            await _service.ApplyAsync(_config.Clone());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageIsError = true;
            Message = $"Cannot save {ConfigPath}: {ex.Message}";
            return;
        }

        Load();
        MessageIsError = _service.Error is not null;
        Message = _service.Error ?? $"Saved. Bridge restarted at {DateTime.Now:HH:mm:ss}.";
    }
}
