using System.Security.Cryptography;
using UO.Mediator.Dispatching;

namespace DotFileExplorer.Core.Browsing;

public enum EntryTransferOperation { Copy, Move }
public enum EntryConflictResolution { Ask, Replace, KeepBoth, Skip, Cancel }
public enum EntryTransferStatus { Completed, Conflict, Skipped }

public sealed record TransferEntryRequest(string SourcePath, string DestinationDirectory,
    EntryTransferOperation Operation, EntryConflictResolution Resolution = EntryConflictResolution.Ask)
    : IRequest<EntryTransferResult>
{
    internal string? DestinationName { get; init; }
    internal TransferReceipt? Expected { get; init; }
    public bool RecordHistory { get; init; }
    public bool VerifyTransferHash { get; init; }
}

public sealed record EntryTransferResult(EntryTransferStatus Status, string DestinationPath,
    bool IsDirectory, bool CanReplace = true)
{
    public bool Replaced { get; init; }
    public TransferReceipt? Receipt { get; init; }
}

public sealed class TransferVerificationException : IOException
{
    public TransferVerificationException() { }
    public TransferVerificationException(string message) : base(message) { }
    public TransferVerificationException(string message, Exception innerException) : base(message, innerException) { }
}

public static class TransferPaths
{
    // Be conservative on platforms with commonly case-insensitive filesystems.
    public static StringComparison Comparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool Same(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second), Comparison);

    public static bool Contains(string directory, string path) => Same(directory, path) ||
        path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar,
            Comparison);

    public static EntryTransferOperation DefaultOperation(IEnumerable<string> sources, string destination)
    {
        // On Unix, Path.GetPathRoot alone cannot distinguish mounted volumes.
        try
        {
            var mounts = DriveInfo.GetDrives().Select(drive => drive.RootDirectory.FullName)
                .OrderByDescending(path => path.Length).ToArray();
            string? Volume(string path)
            {
                var resolved = ResolveDirectory(path);
                return mounts.FirstOrDefault(mount => Contains(mount, resolved));
            }
            var targetMount = Volume(destination);
            return targetMount is not null && sources.All(source =>
                Same(targetMount, Volume(Path.GetDirectoryName(source)!) ?? string.Empty))
                ? EntryTransferOperation.Move : EntryTransferOperation.Copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return EntryTransferOperation.Copy;
        }
    }

    internal static string ResolveDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.Parent is null)
        {
            return directory.FullName;
        }
        var parent = ResolveDirectory(directory.Parent.FullName);
        var child = new DirectoryInfo(Path.Combine(parent, directory.Name));
        return child.ResolveLinkTarget(returnFinalTarget: true) is { } target
            ? ResolveDirectory(target.FullName) : child.FullName;
    }
}

public sealed class TransferEntryHandler : IRequestHandler<TransferEntryRequest, EntryTransferResult>
{
    private sealed record CopiedEntry(string Path, FileAttributes Attributes, long Length, DateTime LastWriteTime, string? LinkTarget);

    public Task<EntryTransferResult> HandleAsync(TransferEntryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => Transfer(request));
    }

    private static EntryTransferResult Transfer(TransferEntryRequest request)
    {
        if (!Path.IsPathFullyQualified(request.SourcePath) || !Path.IsPathFullyQualified(request.DestinationDirectory))
        {
            throw new ArgumentException("Geçersiz aktarım yolu.");
        }
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.SourcePath));
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.DestinationDirectory));
        var parent = Path.GetDirectoryName(source) ?? throw new IOException("Disk kökü aktarılamaz.");
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException("Hedef klasör bulunamadı.");
        }
        var attributes = File.GetAttributes(source);
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        var isLink = attributes.HasFlag(FileAttributes.ReparsePoint);
        var name = request.DestinationName ?? Path.GetFileName(source);
        var destination = Path.Combine(directory, name);
        if (request.Resolution is EntryConflictResolution.Skip or EntryConflictResolution.Cancel)
        {
            return new(EntryTransferStatus.Skipped, destination, isDirectory);
        }
        var resolvedSource = Path.Combine(TransferPaths.ResolveDirectory(parent), Path.GetFileName(source));
        var resolvedDirectory = TransferPaths.ResolveDirectory(directory);
        var resolvedDestination = Path.Combine(resolvedDirectory, name);
        var mounts = DriveInfo.GetDrives().Select(drive => drive.RootDirectory.FullName).ToArray();
        if (isDirectory && !isLink && mounts.Any(mount => TransferPaths.Same(mount, resolvedSource)))
        {
            throw new IOException("Disk kökü aktarılamaz.");
        }
        if (isDirectory && !isLink && TransferPaths.Contains(resolvedSource, resolvedDirectory))
        {
            throw new IOException("Klasör kendi içine veya alt klasörüne aktarılamaz.");
        }
        var sameEntry = TransferPaths.Same(resolvedSource, resolvedDestination);
        if (sameEntry && request.Operation == EntryTransferOperation.Move)
        {
            return new(EntryTransferStatus.Skipped, destination, isDirectory, false);
        }
        var existing = GetAttributes(destination);
        if (existing is not null)
        {
            var canReplace = !sameEntry && !TransferPaths.Contains(resolvedDestination, resolvedSource);
            switch (request.Resolution)
            {
                case EntryConflictResolution.Ask:
                    return new(EntryTransferStatus.Conflict, destination, isDirectory, canReplace);
                case EntryConflictResolution.KeepBoth:
                    destination = AvailableName(directory, name, isDirectory);
                    existing = null;
                    break;
                case EntryConflictResolution.Replace when !canReplace:
                    throw new IOException("Öğe kendisiyle veya üst klasörüyle değiştirilemez.");
            }
        }

        TransferReceipt? receipt = null;
        TransferReceipt? PrepareHistory(string path)
        {
            request.Expected?.CheckContents(path);
            return request.RecordHistory && existing is null
                ? TransferReceipt.Capture(source, destination, request.Operation, Path.GetDirectoryName(resolvedSource)!,
                    resolvedDirectory, path)
                : null;
        }

        var rename = !request.VerifyTransferHash && request.Operation == EntryTransferOperation.Move &&
            TransferPaths.DefaultOperation([source], directory) == EntryTransferOperation.Move;
        // A same-volume rename preserves the entry itself, including its metadata.
        if (rename && existing is null)
        {
            receipt = PrepareHistory(resolvedSource);
            try
            {
                MoveEntry(source, destination, attributes);
                return new(EntryTransferStatus.Completed, destination, isDirectory) { Receipt = receipt };
            }
            catch (IOException) when (GetAttributes(destination) is null && GetAttributes(source) is not null)
            {
                // A mount may have changed since the volume check.
                rename = false;
            }
        }

        // Finish the copy before publishing it, replacing an existing entry, or removing the source.
        var staging = Directory.CreateDirectory(Path.Combine(directory, $".dotfileexplorer-{Guid.NewGuid():N}")).FullName;
        var staged = Path.Combine(staging, "entry");
        var backup = Path.Combine(staging, "original");
        var preserveBackup = false;
        var copied = request.Operation == EntryTransferOperation.Move ? new List<CopiedEntry>() : null;
        try
        {
            if (!rename)
            {
                CopyEntry(resolvedSource, staged, attributes, copied, mounts);
            }
            if (request.VerifyTransferHash)
            {
                // The staged entry is already on the destination volume. Verify it before publishing
                // it, replacing an existing destination, or removing any part of the source.
                VerifyCopy(resolvedSource, staged);
            }
            if (!rename)
            {
                receipt = PrepareHistory(staged);
            }
            if (existing is { } oldAttributes)
            {
                MoveEntry(destination, backup, oldAttributes);
                preserveBackup = true;
            }
            try
            {
                try
                {
                    MoveEntry(rename ? source : staged, destination, attributes);
                }
                catch (IOException) when (rename && GetAttributes(destination) is null && GetAttributes(source) is not null)
                {
                    rename = false;
                    CopyEntry(resolvedSource, staged, attributes, copied, mounts);
                    MoveEntry(staged, destination, attributes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (preserveBackup)
                {
                    try
                    {
                        MoveEntry(backup, destination, existing!.Value);
                        preserveBackup = false;
                    }
                    catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
                    {
                        throw new IOException($"Hedef geri yüklenemedi. Önceki öğe şurada: {backup}", restoreError);
                    }
                }
                throw;
            }
            if (request.Operation == EntryTransferOperation.Move && !rename)
            {
                try
                {
                    DeleteCopiedEntries(copied!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    var backupMessage = preserveBackup ? $" Önceki hedef şurada korundu: {backup}" : "";
                    throw new IOException($"Öğe kopyalandı ancak kaynak tamamen kaldırılamadı. {ex.Message}{backupMessage}", ex);
                }
            }
            // The replacement is complete. Delete the old entry only now.
            preserveBackup = false;
        }
        finally
        {
            if (!preserveBackup)
            {
                Directory.Delete(staging, recursive: true);
            }
        }
        return new(EntryTransferStatus.Completed, destination, isDirectory) { Receipt = receipt, Replaced = existing != null };
    }

    private static FileAttributes? GetAttributes(string path)
    {
        if (!Path.Exists(path))
        {
            return null;
        }
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string AvailableName(string directory, string name, bool isDirectory)
    {
        var extension = isDirectory || name.StartsWith('.') && name.LastIndexOf('.') == 0 ? "" : Path.GetExtension(name);
        var stem = name[..(name.Length - extension.Length)];
        string candidate;
        var index = 2;
        do
        {
            candidate = Path.Combine(directory, $"{stem} ({index++}){extension}");
        } while (GetAttributes(candidate) is not null);
        return candidate;
    }

    private static void CopyEntry(string source, string destination, FileAttributes attributes, List<CopiedEntry>? copied,
        string[] mounts)
    {
        var directory = attributes.HasFlag(FileAttributes.Directory);
        var snapshot = copied is null ? null : CaptureEntry(source, attributes);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            FileSystemInfo info = directory ? new DirectoryInfo(source) : new FileInfo(source);
            var target = info.LinkTarget ?? throw new IOException("Bağlantı türü desteklenmiyor.");
            if (directory)
            {
                Directory.CreateSymbolicLink(destination, target);
            }
            else
            {
                File.CreateSymbolicLink(destination, target);
            }
        }
        else if (!directory)
        {
            File.Copy(source, destination, overwrite: false);
        }
        else
        {
            if (mounts.Any(mount => TransferPaths.Same(mount, source)))
            {
                throw new IOException($"Klasör bağlı bir disk içeriyor: {source}");
            }
            Directory.CreateDirectory(destination);
            foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
            {
                CopyEntry(item.FullName, Path.Combine(destination, item.Name), item.Attributes, copied, mounts);
            }
            Directory.SetLastWriteTimeUtc(destination, Directory.GetLastWriteTimeUtc(source));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(destination, File.GetUnixFileMode(source));
            }
        }
        if (snapshot is not null)
        {
            copied!.Add(snapshot);
        }
    }

    private static void MoveEntry(string source, string destination, FileAttributes attributes)
    {
        if (attributes.HasFlag(FileAttributes.Directory))
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination, overwrite: false);
        }
    }

    internal static void VerifyCopy(string source, string destination)
    {
        try
        {
            VerifyEntry(source, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or CryptographicException)
        {
            throw new TransferVerificationException($"SHA-256 doğrulaması başarısız. Kaynak korundu. {ex.Message}", ex);
        }
    }

    private static void VerifyEntry(string source, string destination)
    {
        const FileAttributes entryType = FileAttributes.Directory | FileAttributes.ReparsePoint;
        var type = File.GetAttributes(source) & entryType;
        if (type != (File.GetAttributes(destination) & entryType))
        {
            throw new IOException($"Öğe türleri eşleşmiyor: {source}");
        }
        if (type.HasFlag(FileAttributes.ReparsePoint))
        {
            FileSystemInfo sourceLink = type.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(source) : new FileInfo(source);
            FileSystemInfo destinationLink = type.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(destination) : new FileInfo(destination);
            if (sourceLink.LinkTarget is null || sourceLink.LinkTarget != destinationLink.LinkTarget)
            {
                throw new IOException($"Sembolik bağlantı eşleşmiyor: {source}");
            }
        }
        else if (type.HasFlag(FileAttributes.Directory))
        {
            var entries = new DirectoryInfo(source).GetFileSystemInfos();
            if (entries.Length != Directory.EnumerateFileSystemEntries(destination).Count())
            {
                throw new IOException($"Klasör içerikleri eşleşmiyor: {source}");
            }
            foreach (var entry in entries)
            {
                VerifyEntry(entry.FullName, Path.Combine(destination, entry.Name));
            }
        }
        else
        {
            using var sourceStream = File.OpenRead(source);
            using var destinationStream = File.OpenRead(destination);
            var sourceHash = SHA256.HashData(sourceStream);
            var destinationHash = SHA256.HashData(destinationStream);
            if (!sourceHash.AsSpan().SequenceEqual(destinationHash))
            {
                throw new IOException($"Dosya hash değerleri eşleşmiyor: {source}");
            }
        }
    }

    private static CopiedEntry CaptureEntry(string path, FileAttributes attributes)
    {
        var directory = attributes.HasFlag(FileAttributes.Directory);
        FileSystemInfo entry = directory ? new DirectoryInfo(path) : new FileInfo(path);
        var link = attributes.HasFlag(FileAttributes.ReparsePoint) ? entry.LinkTarget : null;
        return new(path, attributes, directory || link is not null ? 0 : ((FileInfo)entry).Length,
            directory || link is not null ? default : entry.LastWriteTimeUtc, link);
    }

    private static void DeleteCopiedEntries(List<CopiedEntry> copied)
    {
        // Never recursively remove a source directory: it may contain newly created, uncopied entries.
        foreach (var entry in copied)
        {
            VerifyUnchanged(entry);
        }
        foreach (var entry in copied)
        {
            VerifyUnchanged(entry);
            if (entry.Attributes.HasFlag(FileAttributes.Directory))
            {
                Directory.Delete(entry.Path, recursive: false);
            }
            else
            {
                File.Delete(entry.Path);
            }
        }
    }

    private static void VerifyUnchanged(CopiedEntry entry)
    {
        if (CaptureEntry(entry.Path, File.GetAttributes(entry.Path)) != entry)
        {
            throw new IOException($"Kaynak aktarım sırasında değişti: {entry.Path}");
        }
    }
}
