using CasparBridge.Core.Config;
using CasparBridge.Core.Layers;
using CasparBridge.Dmx;

namespace CasparBridge.Core;

/// <summary>Snapshot of one layer for status display.</summary>
/// <param name="Sources">DMX sources currently sending to the layer's universe.</param>
/// <param name="Clip">Clip the bridge believes is in the foreground (it may have ended in Caspar).</param>
/// <param name="Unresolved">Bank/slot that is selected but not in the media index.</param>
/// <param name="LastCommand">Last transport command (MIXER commands are not recorded).</param>
/// <param name="LastResult">Caspar's status line, or why the command was not answered.</param>
public sealed record LayerStatus(
    string Name,
    DmxProtocol Protocol,
    ushort Universe,
    int StartAddress,
    string Target,
    bool HasSignal,
    IReadOnlyList<DmxSourceInfo> Sources,
    int? Bank,
    int? Slot,
    Transport Transport,
    string? Clip,
    LayerPlayState PlayState,
    bool Looping,
    bool FadeOutArmed,
    bool Held,
    string? BackgroundClip,
    (int Bank, int Slot)? Unresolved,
    string? LastCommand,
    string? LastResult,
    bool LastCommandFailed,
    DateTime? LastCommandAt);

/// <summary>Snapshot of the whole bridge for status display.</summary>
/// <param name="ConnectionError">Why the last connection attempt failed, null while connected.</param>
/// <param name="ChannelFps">Frame rate per Caspar channel, read with INFO on connect.</param>
/// <param name="InputPorts">UDP port per DMX protocol in use.</param>
/// <param name="MediaError">Why the last media index refresh (CLS) failed, null after a successful one.</param>
public sealed record BridgeStatus(
    bool Connected,
    string Host,
    int Port,
    string? ConnectionError,
    IReadOnlyDictionary<int, double> ChannelFps,
    IReadOnlyDictionary<DmxProtocol, int> InputPorts,
    string? MediaError,
    IReadOnlyList<LayerStatus> Layers);
