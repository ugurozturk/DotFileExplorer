using DotFileExplorer.Core.Indexing;

namespace DotFileExplorer.Indexing;

internal sealed record Item(string Path, string Root, bool Folder, bool Hidden);

internal interface IFileSystemScanner
{
    IReadOnlyList<Item> Scan(ScanDirectoryJob job, CancellationToken cancellation);
    Item? Inspect(string path);
}

internal sealed class Scanner(IndexPaths paths) : IFileSystemScanner
{
    private static bool Hidden(string path, FileAttributes flags) =>
        Path.GetFileName(path).StartsWith('.') || flags.HasFlag(FileAttributes.Hidden);

    public Item? Inspect(string path)
    {
        if (paths.RootFor(path) is not { } root) return null;
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            var hidden = false;
            for (var current = path; current != null && IndexPaths.Key(current) != IndexPaths.Key(root);
                current = Path.GetDirectoryName(current))
            {
                var flags = current == path ? attributes : File.GetAttributes(current);
                if (flags.HasFlag(FileAttributes.ReparsePoint)) return null;
                hidden |= Hidden(current, flags);
            }
            return new(path, root, attributes.HasFlag(FileAttributes.Directory), hidden);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (!Directory.Exists(root)) throw;
            return null;
        }
    }

    public IReadOnlyList<Item> Scan(ScanDirectoryJob job, CancellationToken cancellation)
    {
        var result = new List<Item>();
        foreach (var info in new DirectoryInfo(job.Path).EnumerateFileSystemInfos())
        {
            cancellation.ThrowIfCancellationRequested();
            if (IndexPaths.Contains(paths.DirectoryPath, info.FullName) ||
                info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            result.Add(new(info.FullName, job.Root, info is DirectoryInfo, job.Hidden || Hidden(info.FullName, info.Attributes)));
        }
        return result;
    }
}
