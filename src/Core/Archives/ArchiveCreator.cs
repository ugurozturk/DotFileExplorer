using System.IO.Compression;
using DotFileExplorer.Core.Browsing;
using SharpCompress.Writers.SevenZip;

namespace DotFileExplorer.Core.Archives;

internal static class ArchiveCreator
{
    internal static string Create(CreateArchiveRequest request)
    {
        var destination = ArchivePaths.Destination(request.Destination);
        var extension = Path.GetExtension(destination).ToUpperInvariant();
        if (extension is not (".ZIP" or ".7Z")) throw new InvalidDataException(Strings.ArchiveInvalid);
        var token = request.Cancellation;
        var paths = new ArchivePaths();
        var sources = new List<(FileSystemInfo Source, string Key)>();
        var parent = TransferPaths.ResolveDirectory(Path.GetDirectoryName(destination)!);
        foreach (var path in request.Sources)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (Directory.Exists(full) && TransferPaths.Contains(TransferPaths.ResolveDirectory(full), parent))
                throw new InvalidDataException(Strings.ArchiveInside);
            Add(Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full), Path.GetFileName(full));
        }
        if (sources.Count == 0) throw new InvalidDataException(Strings.ArchiveChanged);
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        var stream = File.Open(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using (var output = stream)
            {
                // The SharpCompress ZIP writer marks empty directories as deflated with no payload.
                // Use the framework writer for compatibility with unzip and for automatic Zip64.
                using var zip = extension == ".ZIP" ? new ZipArchive(output, ZipArchiveMode.Create) : null;
                using var seven = extension == ".7Z" ? new SevenZipWriter(output, new SevenZipWriterOptions()) : null;
                var count = 0;
                foreach (var (source, key) in sources)
                {
                    token.ThrowIfCancellationRequested();
                    if (++count == 1 || count % 25 == 0 || count == sources.Count)
                        request.Progress?.Report(new(key, count));
                    if (source is FileInfo file)
                    {
                        using var input = new ArchiveInput(file.FullName, token);
                        if (input.Length != file.Length) throw new IOException(Strings.ArchiveChanged);
                        if (zip != null)
                        {
                            var entry = zip.CreateEntry(key);
                            if (file.LastWriteTime.Year is >= 1980 and <= 2107) entry.LastWriteTime = file.LastWriteTime;
                            using var target = entry.Open();
                            input.CopyTo(target);
                        }
                        else
                        {
                            seven!.Write(key, input, file.LastWriteTime);
                        }
                        if (input.Length != file.Length) throw new IOException(Strings.ArchiveChanged);
                    }
                    else
                    {
                        if (zip != null) zip.CreateEntry(key + "/");
                        else seven!.WriteDirectory(key, source.LastWriteTime);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination);
            return destination;
        }
        finally
        {
            File.Delete(temp);
        }

        void Add(FileSystemInfo source, string key)
        {
            token.ThrowIfCancellationRequested();
            if (source.LinkTarget != null || source.Attributes.HasFlag(FileAttributes.ReparsePoint) || source.Name.Contains('\\'))
                throw new InvalidDataException(Strings.ArchiveUnsafe);
            paths.Add(key, source is DirectoryInfo, source is FileInfo file ? file.Length : 0);
            sources.Add((source, key));
            if (source is DirectoryInfo directory)
            {
                foreach (var child in directory.EnumerateFileSystemInfos())
                    Add(child, key + "/" + child.Name);
            }
        }
    }

    // The synchronous codecs pull data directly from the source, including for a single large file.
    private sealed class ArchiveInput(string path, CancellationToken token)
        : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            return base.Read(buffer);
        }
    }
}
