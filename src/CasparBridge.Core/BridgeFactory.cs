using System.Net;
using CasparBridge.Amcp;
using CasparBridge.Core.Config;
using CasparBridge.Dmx;
using CasparBridge.Dmx.ArtNet;
using CasparBridge.Dmx.Sacn;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CasparBridge.Core;

public static class BridgeFactory
{
    /// <summary>
    /// Builds an engine with the DMX inputs the configuration needs (sACN and/or Art-Net) and an AMCP client.
    /// Call <see cref="BridgeEngine.Start"/> on the result.
    /// </summary>
    public static BridgeEngine Create(BridgeConfig config, ILoggerFactory? loggers = null)
    {
        loggers ??= NullLoggerFactory.Instance;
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
        return new BridgeEngine(config, new AmcpClient(), inputs, loggers);
    }
}
