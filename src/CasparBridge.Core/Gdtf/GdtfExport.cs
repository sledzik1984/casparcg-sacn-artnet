using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using CasparBridge.Core.Layers;

namespace CasparBridge.Core.Gdtf;

/// <summary>
/// Builds the GDTF fixture type of one bridge layer (25 channels, see <see cref="ChannelMap"/>), so a desk can
/// patch it without a hand-made profile. GDTF DataVersion 1.1, standard attribute names where they exist:
/// Dimmer, MediaFolder1, MediaContent1, Playmode, VideoSoundVolume1, XYZ_X/Y, Scale_XYZ, Rot_Z, VideoSaturation,
/// VideoBlendMode, Blade1A–4A (crop). Loop and fade time have no standard attribute: Control1 and Control2.
/// Channel ranges come from the same code the bridge uses (transport, blend modes), so they cannot drift.
/// </summary>
public static class GdtfExport
{
    /// <summary>Never change: desks use it to recognise a newer revision of the same fixture type.</summary>
    public const string FixtureTypeId = "6B1E2F0A-5C3D-4E8B-9A71-2D4C8E5F7B19";

    public const string Manufacturer = "CasparCG DMX Bridge";
    public const string FixtureName = "Layer";
    public const string ModeName = "25ch";

    /// <summary>Archive name in the GDTF convention Manufacturer@FixtureType.</summary>
    public const string FileName = "CasparCG_DMX_Bridge@Layer.gdtf";

    private const string Geometry = "Body";

    private sealed record Attr(string Name, string Pretty, string Feature, string? ActivationGroup = null, string Unit = "None");

    private static readonly Attr[] Attributes =
    [
        new("Dimmer", "Dim", "Dimmer.Dimmer"),
        new("MediaFolder1", "Bank", "Gobo.Media"),
        new("MediaContent1", "Slot", "Gobo.Media"),
        new("Playmode", "Transport", "Gobo.Media"),
        new("VideoSoundVolume1", "Volume", "Video.Video", Unit: "Percent"),
        new("Control1", "Loop", "Control.Control"),
        new("Control2", "Fade time", "Control.Control"),
        new("XYZ_X", "X", "Position.XYZ", "XYZ", "Length"),
        new("XYZ_Y", "Y", "Position.XYZ", "XYZ", "Length"),
        new("Scale_XYZ", "Scale", "Position.Scale", "Scale_XYZ", "Percent"),
        new("Rot_Z", "Rot Z", "Position.Rotation", "Rot_XYZ", "Angle"),
        new("VideoSaturation", "Saturation", "Color.HSBC_Shift", Unit: "Percent"),
        new("VideoBlendMode", "Blend mode", "Video.Video"),
        new("Blade1A", "Crop left", "Shapers.Shapers", "Shaper"),
        new("Blade2A", "Crop top", "Shapers.Shapers", "Shaper"),
        new("Blade3A", "Crop right", "Shapers.Shapers", "Shaper"),
        new("Blade4A", "Crop bottom", "Shapers.Shapers", "Shaper"),
    ];

    private sealed record Set(string Name, int From);

    /// <summary>One DMX channel (8 or 16 bit) with a single channel function.</summary>
    private sealed record Channel(
        int Offset, bool Wide, string Attribute, string Function, int Default, double PhysicalFrom, double PhysicalTo,
        bool Snap = false, string Master = "None", int? Highlight = null, IReadOnlyList<Set>? Sets = null);

    /// <summary>Writes the .gdtf file with the built-in thumbnail.</summary>
    public static void Save(string path, string version)
    {
        using var thumb = typeof(GdtfExport).Assembly.GetManifestResourceStream("CasparBridge.Core.Gdtf.thumbnail.png");
        using var buffer = new MemoryStream();
        thumb?.CopyTo(buffer);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        using var file = File.Create(path);
        Write(file, version, DateTime.UtcNow, thumb is null ? null : buffer.ToArray());
    }

    /// <summary>Bridge version from the assembly (as set by -p:Version), without build metadata.</summary>
    public static string CurrentVersion
    {
        get
        {
            var v = typeof(GdtfExport).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0.0.0";
            var plus = v.IndexOf('+');
            return plus < 0 ? v : v[..plus];
        }
    }

    /// <param name="version">Bridge version, written into the revision text.</param>
    /// <param name="thumbnail">PNG thumbnail (optional).</param>
    public static void Write(Stream output, string version, DateTime utcNow, byte[]? thumbnail = null)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var entry = zip.CreateEntry("description.xml", CompressionLevel.Optimal);
        // UTF-8 without a byte order mark: some GDTF readers do not expect one.
        using (var stream = entry.Open())
        using (var writer = System.Xml.XmlWriter.Create(stream,
                   new System.Xml.XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true }))
            Description(version, utcNow, thumbnail is not null).Save(writer);

        if (thumbnail is not null)
        {
            using var stream = zip.CreateEntry("thumbnail.png", CompressionLevel.NoCompression).Open();
            stream.Write(thumbnail);
        }
    }

    public static XDocument Description(string version, DateTime utcNow, bool hasThumbnail)
    {
        var fixture = new XElement("FixtureType",
            new XAttribute("Name", FixtureName),
            new XAttribute("ShortName", "Caspar layer"),
            new XAttribute("LongName", "CasparCG DMX Bridge layer"),
            new XAttribute("Manufacturer", Manufacturer),
            new XAttribute("Description",
                "One CasparCG layer controlled by CasparCG DMX Bridge: bank/slot clip selection, transport, " +
                "opacity (dimmer), volume, loop, fade time, position, scale, rotation, saturation, blend mode and crop."),
            new XAttribute("FixtureTypeID", FixtureTypeId),
            new XAttribute("Thumbnail", hasThumbnail ? "thumbnail" : ""),
            new XAttribute("RefFT", ""),
            new XAttribute("CanHaveChildren", "No"),
            AttributeDefinitions(),
            new XElement("Wheels"),
            new XElement("PhysicalDescriptions"),
            new XElement("Models",
                new XElement("Model",
                    new XAttribute("Name", Geometry), new XAttribute("Length", "0.3"), new XAttribute("Width", "0.3"),
                    new XAttribute("Height", "0.1"), new XAttribute("PrimitiveType", "Cube"))),
            new XElement("Geometries",
                new XElement("Geometry", new XAttribute("Name", Geometry), new XAttribute("Model", Geometry))),
            new XElement("DMXModes", DmxMode()),
            new XElement("Revisions",
                new XElement("Revision",
                    new XAttribute("Text", $"CasparCG DMX Bridge {version}"),
                    new XAttribute("Date", utcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
                    new XAttribute("UserID", "0"),
                    new XAttribute("ModifiedBy", "CasparCG DMX Bridge"))),
            new XElement("FTPresets"),
            new XElement("Protocols"));

        return new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("GDTF", new XAttribute("DataVersion", "1.1"), fixture));
    }

    private static XElement AttributeDefinitions()
    {
        var groups = Attributes.Select(a => a.ActivationGroup).OfType<string>().Distinct();
        var features = Attributes.Select(a => a.Feature.Split('.')).GroupBy(f => f[0]);

        return new XElement("AttributeDefinitions",
            new XElement("ActivationGroups", groups.Select(g => new XElement("ActivationGroup", new XAttribute("Name", g)))),
            new XElement("FeatureGroups", features.Select(g =>
                new XElement("FeatureGroup", new XAttribute("Name", g.Key), new XAttribute("Pretty", g.Key),
                    g.Select(f => f[1]).Distinct().Select(f => new XElement("Feature", new XAttribute("Name", f)))))),
            new XElement("Attributes", Attributes.Select(a =>
                new XElement("Attribute",
                    new XAttribute("Name", a.Name),
                    new XAttribute("Pretty", a.Pretty),
                    a.ActivationGroup is null ? null : new XAttribute("ActivationGroup", a.ActivationGroup),
                    new XAttribute("Feature", a.Feature),
                    new XAttribute("PhysicalUnit", a.Unit)))));
    }

    private static XElement DmxMode() =>
        new("DMXMode",
            new XAttribute("Name", ModeName),
            new XAttribute("Description", "Bank, slot, transport, MIXER parameters and crop"),
            new XAttribute("Geometry", Geometry),
            new XElement("DMXChannels", Channels().Select(DmxChannel)),
            new XElement("Relations"),
            new XElement("FTMacros"));

    private static IEnumerable<Channel> Channels()
    {
        const int center = 32768;
        yield return new(ChannelMap.Bank, false, "MediaFolder1", "Bank", 0, 0, 255, Snap: true, Sets: Numbered("Bank"));
        yield return new(ChannelMap.Slot, false, "MediaContent1", "Slot", 0, 0, 255, Snap: true, Sets: Numbered("Slot"));
        yield return new(ChannelMap.Transport, false, "Playmode", "Transport", 0, 0, 255, Snap: true, Sets: TransportSets());
        yield return new(ChannelMap.Opacity, false, "Dimmer", "Opacity", 0, 0, 100, Master: "Grand", Highlight: 255);
        yield return new(ChannelMap.Volume, false, "VideoSoundVolume1", "Volume", 255, 0, 100);
        yield return new(ChannelMap.Loop, false, "Control1", "Loop", 0, 0, 1, Snap: true, Sets: [new("Off", 0), new("On", 128)]);
        yield return new(ChannelMap.FadeTime, false, "Control2", "Fade time", 0, 0, 255 * ChannelMap.FadeSecondsPerStep);
        yield return new(ChannelMap.PosX, true, "XYZ_X", "Position X", center, -1, 1);
        yield return new(ChannelMap.PosY, true, "XYZ_Y", "Position Y", center, -1, 1);
        yield return new(ChannelMap.Scale, true, "Scale_XYZ", "Scale", MixerInputs.ScaleUnity, 0, 100 * 65535.0 / MixerInputs.ScaleUnity);
        yield return new(ChannelMap.Rotation, true, "Rot_Z", "Rotation", center, -180, 180);
        yield return new(ChannelMap.Saturation, false, "VideoSaturation", "Saturation", MixerInputs.SaturationUnity, 0,
            100 * 255.0 / MixerInputs.SaturationUnity);
        yield return new(ChannelMap.BlendMode, false, "VideoBlendMode", "Blend mode", 0, 0, 255, Snap: true, Sets: BlendSets());
        yield return new(ChannelMap.CropLeft, true, "Blade1A", "Crop left", 0, 0, 100);
        yield return new(ChannelMap.CropTop, true, "Blade2A", "Crop top", 0, 0, 100);
        yield return new(ChannelMap.CropRight, true, "Blade3A", "Crop right", 0, 0, 100);
        yield return new(ChannelMap.CropBottom, true, "Blade4A", "Crop bottom", 0, 0, 100);
    }

    /// <summary>0 = no change, 1–254 = bank/slot number, 255 reserved.</summary>
    private static List<Set> Numbered(string what)
    {
        var sets = new List<Set> { new("No change", 0) };
        for (var i = 1; i <= Media.MediaIndex.MaxNumber; i++)
            sets.Add(new($"{what} {i:000}", i));
        sets.Add(new("Reserved", Media.MediaIndex.MaxNumber + 1));
        return sets;
    }

    /// <summary>Ranges read from <see cref="TransportChannel.FromDmx"/>.</summary>
    private static List<Set> TransportSets()
    {
        var sets = new List<Set>();
        Transport? previous = null;
        for (var v = 0; v <= 255; v++)
        {
            var t = TransportChannel.FromDmx((byte)v);
            if (t == previous)
                continue;
            previous = t;
            sets.Add(new(t switch
            {
                Transport.NoChange => v == 0 ? "No change" : "Reserved",
                Transport.PlayOnce => "Play once",
                _ => t.ToString(),
            }, v));
        }
        return sets;
    }

    private static List<Set> BlendSets()
    {
        var sets = BlendModes.Names.Select((name, i) => new Set(Pretty(name), i * BlendModes.Step)).ToList();
        sets.Add(new("Reserved", BlendModes.Names.Count * BlendModes.Step));
        return sets;
    }

    /// <summary>soft_light → Soft light.</summary>
    private static string Pretty(string mode) =>
        char.ToUpperInvariant(mode[0]) + mode[1..].Replace('_', ' ');

    private static XElement DmxChannel(Channel c)
    {
        var bytes = c.Wide ? 2 : 1;
        var max = c.Wide ? 65535 : 255;
        var offset = c.Wide ? $"{c.Offset + 1},{c.Offset + 2}" : $"{c.Offset + 1}";

        var function = new XElement("ChannelFunction",
            new XAttribute("Name", c.Function),
            new XAttribute("Attribute", c.Attribute),
            new XAttribute("OriginalAttribute", ""),
            new XAttribute("DMXFrom", $"0/{bytes}"),
            new XAttribute("Default", $"{c.Default}/{bytes}"),
            new XAttribute("PhysicalFrom", F(c.PhysicalFrom)),
            new XAttribute("PhysicalTo", F(c.PhysicalTo)),
            new XAttribute("RealFade", "0"),
            new XAttribute("RealAcceleration", "0"));

        if (c.Sets is { } sets)
        {
            for (var i = 0; i < sets.Count; i++)
            {
                var to = i + 1 < sets.Count ? sets[i + 1].From - 1 : max;
                function.Add(new XElement("ChannelSet",
                    new XAttribute("Name", sets[i].Name),
                    new XAttribute("DMXFrom", $"{sets[i].From}/{bytes}"),
                    new XAttribute("PhysicalFrom", F(Scale(sets[i].From, c, max))),
                    new XAttribute("PhysicalTo", F(Scale(to, c, max)))));
            }
        }

        return new XElement("DMXChannel",
            new XAttribute("DMXBreak", "1"),
            new XAttribute("Offset", offset),
            new XAttribute("InitialFunction", $"{Geometry}_{c.Attribute}.{c.Attribute}.{c.Function}"),
            new XAttribute("Highlight", c.Highlight is { } h ? $"{h}/{bytes}" : "None"),
            new XAttribute("Geometry", Geometry),
            new XElement("LogicalChannel",
                new XAttribute("Attribute", c.Attribute),
                new XAttribute("Snap", c.Snap ? "Yes" : "No"),
                new XAttribute("Master", c.Master),
                new XAttribute("MibFade", "0"),
                new XAttribute("DMXChangeTimeLimit", "0"),
                function));
    }

    private static double Scale(int dmx, Channel c, int max) =>
        c.PhysicalFrom + (c.PhysicalTo - c.PhysicalFrom) * dmx / max;

    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
