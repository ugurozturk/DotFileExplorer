using System.Security.Cryptography;

namespace DotFileExplorer.Core.Browsing;

// The manifest contains no file contents. Paths are relative so it also works after a move.
public sealed class TransferReceipt
{
    private sealed record Item(string RelativePath, FileAttributes Type, string? Link, string? Digest, DateTime Written);
    private readonly Item[] items;
    private readonly string sourceParent;
    private readonly string destinationParent;

    public string Source { get; }
    public string Destination { get; }
    public EntryTransferOperation Operation { get; }
    public bool IsDirectory => items[^1].Type.HasFlag(FileAttributes.Directory);

    private TransferReceipt(string source, string destination, EntryTransferOperation operation,
        string sourceParent, string destinationParent, Item[] items)
    {
        Source = source;
        Destination = destination;
        Operation = operation;
        this.sourceParent = sourceParent;
        this.destinationParent = destinationParent;
        this.items = items;
    }

    internal static TransferReceipt? Capture(string source, string destination, EntryTransferOperation operation,
        string sourceParent, string destinationParent, string preparedPath)
    {
        try
        {
            return new(source, destination, operation, sourceParent, destinationParent, ReadTree(preparedPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or CryptographicException)
        {
            // An unreadable entry can still be renamed. Never offer undo without a complete manifest.
            return null;
        }
    }

    private static Item[] ReadTree(string root)
    {
        var mounts = DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName).ToArray();
        var result = new List<Item>();
        Visit(root, "");
        return result.ToArray();

        void Visit(string path, string relative)
        {
            var item = ReadItem(path, relative);
            if (item.Type == FileAttributes.Directory)
            {
                if (mounts.Any(mount => TransferPaths.Same(mount, path)))
                    throw new IOException(TextFormat.Format(Strings.MountedDrive, path));
                foreach (var name in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
                    Visit(name, Path.Combine(relative, Path.GetFileName(name)));
            }
            result.Add(item);
        }
    }

    private static Item ReadItem(string path, string relative)
    {
        var type = File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint);
        if (type.HasFlag(FileAttributes.ReparsePoint))
        {
            FileSystemInfo info = type.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
            return new(relative, type, info.LinkTarget ?? throw new IOException(TextFormat.Format(Strings.UnknownLink, path)), null, default);
        }
        if (type == FileAttributes.Directory) return new(relative, type, null, null, default);
        var written = File.GetLastWriteTimeUtc(path);
        using var file = File.OpenRead(path);
        return new(relative, type, null, Convert.ToHexString(SHA256.HashData(file)), written);
    }

    public void Validate(bool redo)
    {
        var current = redo ? Source : Destination;
        CheckParent(current, redo ? sourceParent : destinationParent);
        if (redo || Operation == EntryTransferOperation.Move)
        {
            var target = redo ? Destination : Source;
            CheckParent(target, redo ? destinationParent : sourceParent);
            if (Path.Exists(target)) throw new IOException($"Hedef zaten var: {target}");
        }
        CheckContents(current);
    }

    private static void CheckParent(string path, string expected)
    {
        var parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent) || !TransferPaths.Same(TransferPaths.ResolveDirectory(parent), expected))
            throw new IOException(TextFormat.Format(Strings.FolderChanged, parent));
    }

    internal void CheckContents(string path)
    {
        if (!items.SequenceEqual(ReadTree(path))) throw new IOException(TextFormat.Format(Strings.ItemChanged, path));
    }

    public void RemoveCopy()
    {
        if (Operation != EntryTransferOperation.Copy) throw new InvalidOperationException();
        Validate(redo: false);
        var root = Path.Combine(destinationParent, Path.GetFileName(Destination));
        // Traverse only the recorded paths in child-first order. Never recursively delete new children.
        foreach (var item in items)
        {
            var path = item.RelativePath.Length == 0 ? root : Path.Combine(root, item.RelativePath);
            if (item.RelativePath.Length != 0)
            {
                // A parent may have been replaced by a link since the preflight.
                CheckParent(path, Path.GetDirectoryName(path)!);
            }
            if (ReadItem(path, item.RelativePath) != item) throw new IOException(TextFormat.Format(Strings.ItemChanged, path));
            if (item.Type.HasFlag(FileAttributes.Directory)) Directory.Delete(path, recursive: false);
            else File.Delete(path);
        }
    }

    public TransferEntryRequest ReplayRequest(bool redo, bool verifyTransferHash)
    {
        if (!redo && Operation == EntryTransferOperation.Copy) throw new InvalidOperationException();
        var target = redo ? Destination : Source;
        return new(redo ? Source : Destination, Path.GetDirectoryName(target)!, Operation)
        {
            DestinationName = Path.GetFileName(target),
            Expected = this,
            VerifyTransferHash = verifyTransferHash
        };
    }
}
