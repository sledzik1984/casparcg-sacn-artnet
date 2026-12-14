using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CasparBridge.Core.Gdtf;
using CasparBridge.Core.Layers;

namespace CasparBridge.Tests;

public class GdtfExportTests
{
    private static readonly XDocument Doc = GdtfExport.Description("1.2.3", new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc), true);

    private static IEnumerable<XElement> All(string name) => Doc.Descendants(name);

    private static XElement Channel(string attribute) =>
        All("DMXChannel").Single(c => c.Element("LogicalChannel")!.Attribute("Attribute")!.Value == attribute);

    private static List<(string Name, int From)> Sets(string attribute) =>
        Channel(attribute).Descendants("ChannelSet")
            .Select(s => (s.Attribute("Name")!.Value, int.Parse(s.Attribute("DMXFrom")!.Value.Split('/')[0]))).ToList();

    [Fact]
    public void Archive_holds_description_without_bom_and_thumbnail()
    {
        using var ms = new MemoryStream();
        GdtfExport.Write(ms, "1.2.3", DateTime.UtcNow, [1, 2, 3]);
        ms.Position = 0;
        using var zip = new ZipArchive(ms);
        Assert.Equal(["description.xml", "thumbnail.png"], zip.Entries.Select(e => e.FullName).Order());

        using var s = zip.GetEntry("description.xml")!.Open();
        var head = new byte[5];
        s.ReadExactly(head);
        Assert.Equal("<?xml"u8.ToArray(), head);
    }

    [Fact]
    public void Root_and_sections_in_spec_order()
    {
        Assert.Equal("1.1", Doc.Root!.Attribute("DataVersion")!.Value);
        var ft = Doc.Root.Element("FixtureType")!;
        Assert.Equal(GdtfExport.FixtureTypeId, ft.Attribute("FixtureTypeID")!.Value);
        Assert.Matches("^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$", GdtfExport.FixtureTypeId);
        Assert.Equal(
            ["AttributeDefinitions", "Wheels", "PhysicalDescriptions", "Models", "Geometries", "DMXModes", "Revisions", "FTPresets", "Protocols"],
            ft.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("2026-12-13T10:00:00", All("Revision").Single().Attribute("Date")!.Value);
    }

    [Fact]
    public void Channels_cover_the_footprint_exactly_once()
    {
        var offsets = All("DMXChannel")
            .SelectMany(c => c.Attribute("Offset")!.Value.Split(',').Select(int.Parse))
            .Order().ToList();
        Assert.Equal(Enumerable.Range(1, ChannelMap.Footprint), offsets);
    }

    [Fact]
    public void Every_reference_resolves()
    {
        var attributes = All("Attribute").Where(a => a.Parent!.Name == "Attributes").ToList();
        var names = attributes.Select(a => a.Attribute("Name")!.Value).ToHashSet();
        var features = All("Feature").Select(f => $"{f.Parent!.Attribute("Name")!.Value}.{f.Attribute("Name")!.Value}").ToHashSet();
        var groups = All("ActivationGroup").Select(g => g.Attribute("Name")!.Value).ToHashSet();

        Assert.All(attributes, a => Assert.Contains(a.Attribute("Feature")!.Value, features));
        Assert.All(attributes.Where(a => a.Attribute("ActivationGroup") is not null),
            a => Assert.Contains(a.Attribute("ActivationGroup")!.Value, groups));
        Assert.All(All("LogicalChannel").Concat(All("ChannelFunction")), e => Assert.Contains(e.Attribute("Attribute")!.Value, names));

        // InitialFunction = <geometry>_<attribute>.<attribute>.<function name>
        Assert.All(All("DMXChannel"), c =>
        {
            var lc = c.Element("LogicalChannel")!;
            var cf = lc.Element("ChannelFunction")!;
            var attr = lc.Attribute("Attribute")!.Value;
            Assert.Equal($"{c.Attribute("Geometry")!.Value}_{attr}.{attr}.{cf.Attribute("Name")!.Value}", c.Attribute("InitialFunction")!.Value);
        });

        var geometry = All("Geometry").Single().Attribute("Name")!.Value;
        Assert.Equal(geometry, All("DMXMode").Single().Attribute("Geometry")!.Value);
        Assert.Equal(All("Model").Single().Attribute("Name")!.Value, All("Geometry").Single().Attribute("Model")!.Value);
    }

    [Fact]
    public void Names_use_only_allowed_characters()
    {
        // GDTF Name type: no '.' or ',' (node path and list separators), printable ASCII.
        var bad = new Regex("[.,\\x00-\\x1F]");
        var named = Doc.Descendants().Where(e => e.Name.LocalName is not ("FixtureType" or "Revision"))
            .Select(e => e.Attribute("Name")?.Value).OfType<string>();
        Assert.All(named, n => Assert.DoesNotMatch(bad, n));
    }

    [Fact]
    public void Transport_sets_follow_the_bridge()
    {
        var sets = Sets("Playmode");
        Assert.Equal(["No change", "Play", "Pause", "Stop", "Clear", "Play once", "Reserved"], sets.Select(s => s.Name));
        Assert.Equal(Transport.Play, TransportChannel.FromDmx((byte)sets[1].From));
        Assert.Equal(Transport.PlayOnce, TransportChannel.FromDmx((byte)sets[5].From));
        Assert.Equal(Transport.PlayOnce, TransportChannel.FromDmx((byte)(sets[6].From - 1)));
    }

    [Fact]
    public void Blend_sets_follow_the_bridge()
    {
        var sets = Sets("VideoBlendMode");
        Assert.Equal(BlendModes.Names.Count + 1, sets.Count);
        foreach (var (name, from) in sets.SkipLast(1))
            Assert.Equal(name.ToLowerInvariant().Replace(' ', '_'), BlendModes.FromDmx((byte)from));
        Assert.Equal(("Reserved", 232), sets[^1]);
    }

    [Fact]
    public void Bank_and_slot_list_every_number()
    {
        var bank = Sets("MediaFolder1");
        Assert.Equal(256, bank.Count);
        Assert.Equal(("No change", 0), bank[0]);
        Assert.Equal(("Bank 001", 1), bank[1]);
        Assert.Equal(("Bank 254", 254), bank[254]);
        Assert.Equal(("Reserved", 255), bank[255]);
        Assert.Equal("Slot 042", Sets("MediaContent1")[42].Name);
    }

    [Theory]
    [InlineData("Dimmer", "0/1")]
    [InlineData("VideoSoundVolume1", "255/1")]
    [InlineData("XYZ_X", "32768/2")]
    [InlineData("Scale_XYZ", "16384/2")]
    [InlineData("Rot_Z", "32768/2")]
    [InlineData("VideoSaturation", "128/1")]
    [InlineData("Blade3A", "0/2")]
    public void Defaults_are_the_neutral_values(string attribute, string expected) =>
        Assert.Equal(expected, Channel(attribute).Descendants("ChannelFunction").Single().Attribute("Default")!.Value);

    [Fact]
    public void Selection_channels_snap_and_opacity_is_the_dimmer()
    {
        foreach (var a in new[] { "MediaFolder1", "MediaContent1", "Playmode", "Control1", "VideoBlendMode" })
            Assert.Equal("Yes", Channel(a).Element("LogicalChannel")!.Attribute("Snap")!.Value);

        var dimmer = Channel("Dimmer");
        Assert.Equal("4", dimmer.Attribute("Offset")!.Value);
        Assert.Equal("Grand", dimmer.Element("LogicalChannel")!.Attribute("Master")!.Value);
    }
}
