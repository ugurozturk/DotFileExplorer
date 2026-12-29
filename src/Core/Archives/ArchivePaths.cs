namespace DotFileExplorer.Core.Archives;

internal sealed class ArchivePaths
{
    internal const int MaxEntries = 100_000;
    internal const long MaxBytes = 64L * 1024 * 1024 * 1024;
    private readonly Dictionary<string, ArchiveItem> items = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> explicitPaths = new(StringComparer.Ordinal);
    private long bytes;

    internal IReadOnlyList<ArchiveItem> Items => items.Values.ToArray();

    internal static string Normalize(string? key, bool directory)
    {
        var path = key?.Replace('\\', '/') ?? "";
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (directory) path = path.TrimEnd('/');
        if (path.Length is 0 or > 4096 || path.Contains(':', StringComparison.Ordinal))
            throw new InvalidDataException(Strings.ArchiveUnsafe);

        var parts = path.Split('/');
        if (parts.Length > 128) throw new InvalidDataException(Strings.ArchiveLimit);
        foreach (var part in parts)
        {
            if (part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Any(char.IsControl))
                throw new InvalidDataException(Strings.ArchiveUnsafe);
            if (OperatingSystem.IsWindows())
            {
                var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (stem is "CON" or "NUL" or "PRN" or "AUX" ||
                    stem is ['C', 'O', 'M', >= '0' and <= '9'] or ['L', 'P', 'T', >= '0' and <= '9'])
                    throw new InvalidDataException(Strings.ArchiveUnsafe);
            }
        }
        return path;
    }

    internal string Add(string? key, bool directory, long size)
    {
        var path = Normalize(key, directory);
        if (size < 0 || size > MaxBytes - bytes || explicitPaths.Count >= MaxEntries)
            throw new InvalidDataException(Strings.ArchiveLimit);
        bytes += size;
        if (!explicitPaths.Add(path)) throw new InvalidDataException(Strings.ArchiveUnsafe);
        var current = path;
        while (true)
        {
            var name = current.Normalize();
            if (items.TryGetValue(name, out var previous))
            {
                if (!directory || !previous.IsDirectory || previous.Path != current)
                    throw new InvalidDataException(Strings.ArchiveUnsafe);
                break;
            }
            if (items.Count >= MaxEntries) throw new InvalidDataException(Strings.ArchiveLimit);
            items.Add(name, new(current, directory, size));
            var slash = current.LastIndexOf('/');
            if (slash < 0) break;
            current = current[..slash];
            directory = true;
            size = 0;
        }
        return path;
    }

    internal static string Destination(string destination)
    {
        var path = Path.GetFullPath(destination);
        if (Path.Exists(path)) throw new IOException(Strings.NameTaken);
        var parent = Path.GetDirectoryName(path);
        if (parent is null || !Directory.Exists(parent)) throw new DirectoryNotFoundException(Strings.ArchiveMissingFolder);
        return path;
    }
}
