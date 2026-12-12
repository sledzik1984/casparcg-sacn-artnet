using CasparBridge.Amcp;
using CasparBridge.Core.Media;

namespace CasparBridge.Tests;

public class MediaIndexTests
{
    private static MediaFile F(string name) => new(name, "MOVIE", 1, null, 1, "1/25");

    private static MediaIndex Build(params string[] names) => MediaIndex.Build(names.Select(F));

    [Fact]
    public void Resolves_bank_and_slot()
    {
        var index = Build("001_TEST/001_1920_1080_30FPS", "001_TEST/002_UHD_3840_2160_25FPS", "002_OTHER/010_CLIP");

        Assert.True(index.TryResolve(1, 2, out var clip));
        Assert.Equal("001_TEST/002_UHD_3840_2160_25FPS", clip.Name);
        Assert.True(index.TryResolve(2, 10, out _));
        Assert.False(index.TryResolve(2, 1, out _));
        Assert.False(index.TryResolve(3, 1, out _));
        Assert.Empty(index.Issues);
    }

    [Theory]
    [InlineData("1_A", 1)]
    [InlineData("01_A", 1)]
    [InlineData("254_A", 254)]
    [InlineData("999_A", 999)]
    [InlineData("0001_A", null)]
    [InlineData("A_001", null)]
    [InlineData("001A", null)]
    public void Parses_prefix(string name, int? expected) =>
        Assert.Equal(expected, MediaIndex.ParsePrefix(name));

    [Fact]
    public void Reports_bad_layout_and_numbers()
    {
        var index = Build(
            "001_ROOTFILE",
            "001_A/002_B/001_DEEP",
            "NOPREFIX/001_X",
            "000_ZERO/001_X",
            "255_HIGH/001_X",
            "003_OK/NOPREFIX",
            "003_OK/255_HIGH",
            "003_OK/001_GOOD");

        // Layout issues first (input order), then per folder in alphabetical order.
        Assert.Equal(
            new[]
            {
                (MediaIssueKind.NotInBank, "001_ROOTFILE"),
                (MediaIssueKind.NestedTooDeep, "001_A/002_B/001_DEEP"),
                (MediaIssueKind.OutOfRange, "000_ZERO"),
                (MediaIssueKind.OutOfRange, "003_OK/255_HIGH"),
                (MediaIssueKind.NoPrefix, "003_OK/NOPREFIX"),
                (MediaIssueKind.OutOfRange, "255_HIGH"),
                (MediaIssueKind.NoPrefix, "NOPREFIX"),
            },
            index.Issues.Select(i => (i.Kind, i.Name)));

        Assert.Single(index.Banks);
        Assert.True(index.TryResolve(3, 1, out _));
    }

    [Fact]
    public void Duplicate_bank_first_alphabetically_wins()
    {
        var index = Build("001_B/001_FROM_B", "001_A/001_FROM_A", "1_C/001_FROM_C");

        Assert.True(index.TryResolve(1, 1, out var clip));
        Assert.Equal("001_A/001_FROM_A", clip.Name);
        Assert.Equal(2, index.Issues.Count);
        Assert.All(index.Issues, i => Assert.Equal(MediaIssueKind.DuplicateBank, i.Kind));
        Assert.All(index.Issues, i => Assert.Equal("001_A", i.WinnerName));
    }

    [Fact]
    public void Duplicate_slot_first_alphabetically_wins()
    {
        var index = Build("001_A/002_ZZZ", "001_A/2_AAA", "001_A/002_AAA");

        Assert.True(index.TryResolve(1, 2, out var clip));
        Assert.Equal("001_A/002_AAA", clip.Name);
        var issue = Assert.Single(index.Issues, i => i.Name == "001_A/002_ZZZ");
        Assert.Equal(MediaIssueKind.DuplicateSlot, issue.Kind);
        Assert.Equal("001_A/002_AAA", issue.WinnerName);
    }

    [Fact]
    public void Same_name_twice_is_flagged_as_format_duplicate()
    {
        // CLS strips extensions: 001_CLIP.mp4 and 001_CLIP.mov both appear as 001_A/001_CLIP.
        var index = Build("001_A/001_CLIP", "001_A/001_CLIP");

        var issue = Assert.Single(index.Issues);
        Assert.Equal(MediaIssueKind.DuplicateSlot, issue.Kind);
        Assert.Contains("several formats", issue.Description);
    }

    [Fact]
    public void Folder_names_are_case_insensitive()
    {
        var index = Build("001_Test/001_A", "001_TEST/002_B");

        Assert.Single(index.Banks);
        Assert.Equal(2, index.Banks[1].Slots.Count);
    }
}
