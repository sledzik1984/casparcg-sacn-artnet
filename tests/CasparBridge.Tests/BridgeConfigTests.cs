using CasparBridge.Core.Config;

namespace CasparBridge.Tests;

public class BridgeConfigTests
{
    [Fact]
    public void Default_config_is_valid()
    {
        Assert.Empty(new BridgeConfig().Validate());
    }

    [Fact]
    public void Two_layers_on_the_same_caspar_layer_are_rejected()
    {
        var config = new BridgeConfig
        {
            Layers =
            [
                new LayerConfig { Name = "A", CasparChannel = 1, CasparLayer = 10 },
                new LayerConfig { Name = "B", CasparChannel = 1, CasparLayer = 10, StartAddress = 26 },
            ],
        };
        Assert.Contains(config.Validate(), e => e.Contains("1-10") && e.Contains("A, B"));
    }

    [Theory]
    [InlineData("192.168.1.10", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("not-an-ip", false)]
    [InlineData("::1", false)]
    public void Sacn_interface_must_be_ipv4(string? address, bool valid)
    {
        var config = new BridgeConfig { Sacn = { InterfaceAddress = address } };
        Assert.Equal(valid, !config.Validate().Any());
    }

    [Fact]
    public void Empty_host_and_no_layers_are_rejected()
    {
        var config = new BridgeConfig { Caspar = { Host = " " }, Layers = [] };
        var errors = config.Validate().ToList();
        Assert.Contains("Caspar host is empty", errors);
        Assert.Contains("No layers configured", errors);
    }

    [Fact]
    public void Clone_is_independent()
    {
        var config = new BridgeConfig();
        var copy = config.Clone();
        copy.Layers[0].Name = "Changed";
        copy.Caspar.Host = "10.0.0.1";
        Assert.Equal("Layer 1", config.Layers[0].Name);
        Assert.Equal("127.0.0.1", config.Caspar.Host);
    }

    [Fact]
    public void Save_and_load_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"casparbridge-{Guid.NewGuid():N}.json");
        try
        {
            var config = new BridgeConfig { Layers = [new LayerConfig { Name = "Art", Protocol = DmxProtocol.ArtNet, Universe = 0 }] };
            config.Save(path);
            var loaded = BridgeConfig.LoadOrCreate(path);
            Assert.Equal(DmxProtocol.ArtNet, loaded.Layers.Single().Protocol);
            Assert.Contains("\"ArtNet\"", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
