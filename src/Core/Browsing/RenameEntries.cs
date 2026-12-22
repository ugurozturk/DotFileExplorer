using System.Globalization;
using System.Text.RegularExpressions;
using UO.Mediator.Dispatching;

namespace DotFileExplorer.Core.Browsing;

public enum RenameMode { Replace, Add, Number, Case, Exact }
public enum RenamePart { Stem, Extension, Full }
public enum RenameCase { Upper, Lower, Title }

public sealed record RenameRule(RenameMode Mode, RenamePart Part = RenamePart.Stem,
    string Text = "", string Find = "", bool MatchCase = false, bool UseRegex = false,
    bool Prefix = false, int Start = 1, int Digits = 3, string Separator = "_",
    RenameCase LetterCase = RenameCase.Upper)
{
    public RenameItem[] Preview(string parent, IReadOnlyList<DirectoryEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var regex = Mode == RenameMode.Replace && UseRegex && Find.Length > 0
            ? new Regex(Find, MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200))
            : null;
        var items = new RenameItem[entries.Count];
        var sequence = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[i];
            var name = entry.Name;
            var dot = entry.IsDirectory ? -1 : name.LastIndexOf('.');
            var split = dot > 0 && dot < name.Length - 1;
            var target = Part switch
            {
                RenamePart.Extension => split ? Transform(name[(dot + 1)..], sequence++, regex) : null,
                RenamePart.Stem when split => Transform(name[..dot], sequence++, regex) + name[dot..],
                _ => Transform(name, sequence++, regex)
            };
            if (Part == RenamePart.Extension && target != null)
            {
                target = name[..dot] + (target.Length == 0 ? "" : "." + target);
            }
            items[i] = new(name, target ?? name, entry.IsDirectory);
        }
        return RenameEntriesHandler.Validate(parent, items, cancellationToken);
    }

    private string Transform(string value, int index, Regex? regex)
    {
        var culture = CultureInfo.CurrentCulture;
        switch (Mode)
        {
            case RenameMode.Exact:
                return Text;
            case RenameMode.Replace:
                if (Find.Length == 0)
                {
                    return value;
                }
                return regex?.Replace(value, Text) ?? value.Replace(Find, Text,
                    MatchCase ? StringComparison.Ordinal : StringComparison.CurrentCultureIgnoreCase);
            case RenameMode.Add:
                return Prefix ? Text + value : value + Text;
            case RenameMode.Number:
                ArgumentOutOfRangeException.ThrowIfNegative(Start);
                ArgumentOutOfRangeException.ThrowIfLessThan(Digits, 1);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(Digits, 10);
                var number = ((long)Start + index).ToString($"D{Digits}", CultureInfo.InvariantCulture);
                var stem = Text.Length == 0 ? value : Text;
                return Prefix ? number + Separator + stem : stem + Separator + number;
            default:
                return LetterCase switch
                {
                    RenameCase.Upper => value.ToUpper(culture),
                    RenameCase.Lower => value.ToLower(culture),
                    _ => culture.TextInfo.ToTitleCase(value.ToLower(culture))
                };
        }
    }
}

public sealed record RenameItem(string Name, string Target, bool IsDirectory, string? Error = null)
{
    public bool Changed => Name != Target;
}

public sealed record RenameEntriesRequest(string Parent, IReadOnlyList<RenameItem> Items) : IRequest<RenameResult>;
public sealed record RenameResult(IReadOnlyList<RenameItem> Changes, string? Error = null);

public sealed class RenameEntriesHandler : IRequestHandler<RenameEntriesRequest, RenameResult>
{
    internal static RenameItem[] Validate(string parent, RenameItem[] items, CancellationToken token)
    {
        var comparer = TransferPaths.Comparison == StringComparison.Ordinal
            ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var sources = items.Where(x => x.Changed).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var existing = new Dictionary<string, bool>(StringComparer.Ordinal);
        var occupied = new HashSet<string>(comparer);
        foreach (var entry in new DirectoryInfo(parent).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            existing[entry.Name] = entry is DirectoryInfo;
            if (!sources.Contains(entry.Name))
            {
                occupied.Add(entry.Name);
            }
        }
        var duplicates = items.Where(x => x.Changed).GroupBy(x => x.Target, comparer)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(comparer);
        for (var i = 0; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[i];
            var target = item.Target;
            string? error = null;
            if (!existing.TryGetValue(item.Name, out var folder) || folder != item.IsDirectory)
            {
                error = "Kaynak değişti veya bulunamadı.";
            }
            else if (item.Changed)
            {
                if (string.IsNullOrWhiteSpace(target) || target is "." or ".." ||
                    target.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || target.Contains('\\') ||
                    target.Length > 255 || OperatingSystem.IsLinux() && System.Text.Encoding.UTF8.GetByteCount(target) > 255 ||
                    OperatingSystem.IsWindows() &&
                    (target.EndsWith('.') || target.EndsWith(' ') ||
                     Regex.IsMatch(target, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
                {
                    error = "Geçersiz ad.";
                }
                else if (duplicates.Contains(target) || occupied.Contains(target))
                {
                    error = "Ad çakışması.";
                }
            }
            items[i] = item with { Error = error };
        }
        return items;
    }

    public Task<RenameResult> HandleAsync(RenameEntriesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => Execute(request, MoveEntry));
    }

    private static void MoveEntry(string source, string destination, bool folder)
    {
        if (folder)
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination, overwrite: false);
        }
    }

    internal static RenameResult Execute(RenameEntriesRequest request, Action<string, string, bool> move)
    {
        var parent = request.Parent;
        var items = Validate(parent, request.Items.ToArray(), CancellationToken.None);
        if (items.FirstOrDefault(x => x.Error != null) is { } invalid)
        {
            return new([], $"{invalid.Name} — {invalid.Error}");
        }
        if (items.DistinctBy(x => x.Name).Count() != items.Length)
        {
            return new([], "Aynı kaynak birden fazla kez seçildi.");
        }
        var changes = items.Where(x => x.Changed).ToArray();
        var current = changes.Select(x => x.Name).ToArray();
        var undo = new Stack<(int Index, string Name)>();
        void Move(int index, string name)
        {
            var source = Path.Combine(parent, current[index]);
            var destination = Path.Combine(parent, name);
            move(source, destination, changes[index].IsDirectory);
            current[index] = name;
        }

        try
        {
            // Free all source names before committing swaps and case-only changes.
            for (var phase = 0; phase < 2; phase++)
            {
                for (var i = 0; i < changes.Length; i++)
                {
                    var previous = current[i];
                    Move(i, phase == 0 ? $".dfe-{Guid.NewGuid():N}" : changes[i].Target);
                    undo.Push((i, previous));
                }
            }
            return new(changes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            while (undo.TryPop(out var step))
            {
                try
                {
                    Move(step.Index, step.Name);
                }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    // Continue restoring the other entries. Report remaining paths below.
                }
            }
            var remaining = changes.Select((item, i) => item with { Target = current[i] }).Where(x => x.Changed).ToArray();
            var detail = remaining.Length == 0 ? "" : "\nGeri alınamayanlar:\n" +
                string.Join("\n", remaining.Select(x => $"{x.Name} → {x.Target}"));
            return new(remaining, $"Yeniden adlandırılamadı. {ex.Message}{detail}");
        }
    }
}
