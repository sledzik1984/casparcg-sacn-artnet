using System.Collections.Frozen;
using System.Text.RegularExpressions;
using CasparBridge.Amcp;

namespace CasparBridge.Core.Media;

public sealed record MediaClip(int Bank, int Slot, MediaFile File)
{
    /// <summary>Name to use in AMCP (PLAY/LOAD), exactly as CLS returned it.</summary>
    public string Name => File.Name;
}

public sealed record MediaBank(int Number, string FolderName, IReadOnlyDictionary<int, MediaClip> Slots);

public enum MediaIssueKind
{
    /// <summary>Folder or file name has no NNN_ prefix.</summary>
    NoPrefix,
    /// <summary>Prefix is 0 or above 254.</summary>
    OutOfRange,
    /// <summary>File lies directly in the media root, not in a bank folder.</summary>
    NotInBank,
    /// <summary>File lies in a sub-folder of a bank folder.</summary>
    NestedTooDeep,
    /// <summary>Another folder with the same bank number won (earlier alphabetically).</summary>
    DuplicateBank,
    /// <summary>Another file with the same slot number in this bank won (earlier alphabetically).</summary>
    DuplicateSlot,
}

/// <param name="Name">The offending CLS entry, or for bank-level issues the folder name.</param>
/// <param name="WinnerName">For duplicates: the entry that took the number.</param>
public sealed record MediaIssue(MediaIssueKind Kind, string Name, int? Bank = null, int? Slot = null, string? WinnerName = null)
{
    public string Description => Kind switch
    {
        MediaIssueKind.NoPrefix => $"Brak prefiksu NNN_: {Name}",
        MediaIssueKind.OutOfRange => $"Numer poza zakresem 1–254: {Name}",
        MediaIssueKind.NotInBank => $"Plik poza folderem banku: {Name}",
        MediaIssueKind.NestedTooDeep => $"Plik w podfolderze banku (ignorowany): {Name}",
        MediaIssueKind.DuplicateBank => $"Bank {Bank:000} zajęty przez {WinnerName}, folder {Name} pominięty",
        MediaIssueKind.DuplicateSlot when string.Equals(Name, WinnerName, StringComparison.OrdinalIgnoreCase)
            => $"Bank {Bank:000} slot {Slot:000}: {Name} występuje wielokrotnie (ten sam plik w kilku formatach?)",
        MediaIssueKind.DuplicateSlot => $"Bank {Bank:000} slot {Slot:000} zajęty przez {WinnerName}, {Name} pominięty",
        _ => Name,
    };
}

/// <summary>
/// Immutable bank/slot → clip map built from a CLS listing. Replace the whole instance on refresh.
/// Layout: &lt;NNN_bank&gt;/&lt;NNN_clip&gt;; everything else is ignored and reported in <see cref="Issues"/>.
/// </summary>
public sealed partial class MediaIndex
{
    public const int MinNumber = 1;
    public const int MaxNumber = 254;

    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    public static MediaIndex Empty { get; } = new(FrozenDictionary<int, MediaBank>.Empty, []);

    public IReadOnlyDictionary<int, MediaBank> Banks { get; }
    public IReadOnlyList<MediaIssue> Issues { get; }

    private MediaIndex(IReadOnlyDictionary<int, MediaBank> banks, IReadOnlyList<MediaIssue> issues)
    {
        Banks = banks;
        Issues = issues;
    }

    public bool TryResolve(int bank, int slot, out MediaClip clip)
    {
        clip = null!;
        return Banks.TryGetValue(bank, out var b) && b.Slots.TryGetValue(slot, out clip!);
    }

    [GeneratedRegex(@"^(\d{1,3})_")]
    private static partial Regex PrefixRegex();

    /// <summary>Returns the NNN_ prefix number (may be out of range), or null when there is none.</summary>
    public static int? ParsePrefix(string name)
    {
        var m = PrefixRegex().Match(name);
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    private static bool IsInRange(int n) => n is >= MinNumber and <= MaxNumber;

    public static MediaIndex Build(IEnumerable<MediaFile> files)
    {
        var issues = new List<MediaIssue>();
        var folders = new Dictionary<string, List<(string FileName, MediaFile File)>>(NameComparer);

        foreach (var file in files)
        {
            var parts = file.Name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            switch (parts.Length)
            {
                case 2:
                    if (!folders.TryGetValue(parts[0], out var list))
                        folders[parts[0]] = list = [];
                    list.Add((parts[1], file));
                    break;
                case < 2:
                    issues.Add(new MediaIssue(MediaIssueKind.NotInBank, file.Name));
                    break;
                default:
                    issues.Add(new MediaIssue(MediaIssueKind.NestedTooDeep, file.Name));
                    break;
            }
        }

        var banks = new Dictionary<int, MediaBank>();
        foreach (var folder in folders.Keys.Order(NameComparer))
        {
            if (ParsePrefix(folder) is not { } bankNo)
            {
                issues.Add(new MediaIssue(MediaIssueKind.NoPrefix, folder));
                continue;
            }
            if (!IsInRange(bankNo))
            {
                issues.Add(new MediaIssue(MediaIssueKind.OutOfRange, folder, Bank: bankNo));
                continue;
            }
            if (banks.TryGetValue(bankNo, out var existing))
            {
                issues.Add(new MediaIssue(MediaIssueKind.DuplicateBank, folder, Bank: bankNo, WinnerName: existing.FolderName));
                continue;
            }

            var slots = new Dictionary<int, MediaClip>();
            foreach (var (fileName, file) in folders[folder].OrderBy(f => f.FileName, NameComparer))
            {
                if (ParsePrefix(fileName) is not { } slotNo)
                {
                    issues.Add(new MediaIssue(MediaIssueKind.NoPrefix, file.Name, Bank: bankNo));
                    continue;
                }
                if (!IsInRange(slotNo))
                {
                    issues.Add(new MediaIssue(MediaIssueKind.OutOfRange, file.Name, Bank: bankNo, Slot: slotNo));
                    continue;
                }
                if (slots.TryGetValue(slotNo, out var winner))
                {
                    issues.Add(new MediaIssue(MediaIssueKind.DuplicateSlot, file.Name, bankNo, slotNo, winner.Name));
                    continue;
                }
                slots[slotNo] = new MediaClip(bankNo, slotNo, file);
            }

            banks[bankNo] = new MediaBank(bankNo, folder, slots.ToFrozenDictionary());
        }

        return new MediaIndex(banks.ToFrozenDictionary(), issues);
    }
}
