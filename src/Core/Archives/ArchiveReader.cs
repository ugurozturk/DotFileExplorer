using SharpCompress.Common.Rar;
using System.Buffers.Binary;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Crypto;
using SharpCompress.Readers;

namespace DotFileExplorer.Core.Archives;

internal static class ArchiveReader
{
    internal static IArchive Open(string path)
    {
        var stream = File.OpenRead(path);
        try
        {
            // Use a single stream so the library never discovers adjacent volumes by name.
            Span<byte> signature = stackalloc byte[8];
            var header = signature[..stream.ReadAtLeast(signature, 8, throwOnEndOfStream: false)];
            stream.Position = 0;
            var options = new ReaderOptions { LeaveStreamOpen = false };
            switch (Path.GetExtension(path).ToUpperInvariant())
            {
                case ".ZIP" when header.StartsWith("PK\x03\x04"u8) || header.StartsWith("PK\x05\x06"u8):
                    CheckZipEnd(stream);
                    return ZipArchive.OpenArchive(stream, options);
                case ".7Z" when header.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]):
                    return SevenZipArchive.OpenArchive(stream, options);
                case ".RAR" when header.StartsWith("Rar!\x1a\x07"u8):
                    return RarArchive.OpenArchive(stream, options);
                default:
                    if (header.StartsWith("PK\x07\x08"u8)) throw new InvalidDataException(Strings.ArchiveParts);
                    throw new InvalidDataException(Strings.ArchiveInvalid);
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // A truncated ZIP can otherwise look like a valid empty archive.
    private static void CheckZipEnd(Stream stream)
    {
        var tail = new byte[Math.Min(stream.Length, 22 + ushort.MaxValue)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        stream.Position = 0;
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            if (!tail.AsSpan(i, 4).SequenceEqual("PK\x05\x06"u8) ||
                BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) != tail.Length - i - 22)
                continue;
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 4)) != 0)
                throw new InvalidDataException(Strings.ArchiveParts);
            return;
        }
        throw new InvalidDataException(Strings.ArchiveInvalid);
    }

    internal static IReadOnlyList<ArchiveItem> List(IArchive archive, CancellationToken token,
        IProgress<ArchiveProgress>? progress)
    {
        if (archive is IRarArchive rar && rar.IsMultipartVolume())
            throw new InvalidDataException(Strings.ArchiveParts);
        var paths = new ArchivePaths();
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.IsEncrypted) throw new InvalidDataException(Strings.ArchiveEncrypted);
            if (!entry.IsComplete || entry.IsSplitAfter)
                throw new InvalidDataException(Strings.ArchiveParts);
            var attributes = entry.Attrib ?? 0;
            if (entry.LinkTarget != null || entry is RarEntry { IsRedir: true } ||
                (attributes & 0xF0000000) == 0xA0000000 ||
                (attributes & (int)FileAttributes.ReparsePoint) != 0 ||
                archive.Type == ArchiveType.Rar && (attributes & 0xF000) == 0xA000)
                throw new InvalidDataException(Strings.ArchiveUnsafe);
            if (entry.IsDirectory && entry.Key is "." or "./" or @".\") continue;
            var path = paths.Add(entry.Key, entry.IsDirectory, entry.Size);
            if (++count % 100 == 0) progress?.Report(new(path, count));
        }
        return paths.Items;
    }

    internal static string Extract(ExtractArchiveRequest request)
    {
        var destination = ArchivePaths.Destination(request.Destination);
        var token = request.Cancellation;
        using var archive = Open(request.Path);
        var items = List(archive, token, request.Progress);
        var selection = request.Selected?.ToHashSet(StringComparer.Ordinal);
        if (selection != null && (selection.Count == 0 || !selection.IsSubsetOf(items.Select(i => i.Path))))
            throw new InvalidDataException(Strings.ArchiveChanged);

        var files = new Dictionary<string, long>(StringComparer.Ordinal);
        var staging = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        if (Path.Exists(staging)) throw new IOException(Strings.NameTaken);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                if (selection != null && !Selected(item.Path, selection)) continue;
                var path = Path.Combine(staging, item.Path);
                if (item.IsDirectory) Directory.CreateDirectory(path);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    files.Add(item.Path, item.Size);
                }
            }
            if (files.Count > 0) ExtractFiles(archive, staging, files, request);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            return destination;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    private static bool Selected(string path, HashSet<string> selection)
    {
        while (!selection.Contains(path))
        {
            var separator = path.LastIndexOf('/');
            if (separator < 0) return false;
            path = path[..separator];
        }
        return true;
    }

    private static void ExtractFiles(IArchive archive, string staging, Dictionary<string, long> files,
        ExtractArchiveRequest request)
    {
        var count = 0;
        var buffer = new byte[81920];
        var token = request.Cancellation;
        // Solid blocks share decoder state. Read intervening files in order, even for a selection.
        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            using var reader = archive.ExtractAllEntries();
            using var registration = token.Register(reader.Cancel);
            while (files.Count > 0 && reader.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                if (reader.Entry.IsDirectory) continue;
                using var input = reader.OpenEntryStream();
                Copy(reader.Entry, input);
            }
        }
        else
        {
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsDirectory || !files.ContainsKey(ArchivePaths.Normalize(entry.Key, false))) continue;
                using var input = entry.OpenEntryStream();
                Copy(entry, input);
            }
        }
        token.ThrowIfCancellationRequested();
        if (files.Count != 0) throw new InvalidDataException(Strings.ArchiveInvalid);

        void Copy(IEntry entry, Stream input)
        {
            var path = ArchivePaths.Normalize(entry.Key, false);
            var extract = files.Remove(path, out var size);
            if (!extract) size = entry.Size;
            if (++count == 1 || count % 25 == 0 || files.Count == 0)
                request.Progress?.Report(new(path, count));
            using var output = extract ? File.Open(Path.Combine(staging, path), FileMode.CreateNew, FileAccess.Write) : null;
            using var checkedOutput = new Crc32Stream(output ?? Stream.Null);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = input.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                if (read > size) throw new InvalidDataException(Strings.ArchiveInvalid);
                checkedOutput.Write(buffer, 0, read);
                size -= read;
            }
            if (size != 0 || (archive.Type == ArchiveType.Zip || archive.Type == ArchiveType.SevenZip && entry.Crc != 0)
                && checkedOutput.Crc != entry.Crc)
                throw new InvalidDataException(Strings.ArchiveInvalid);
        }
    }
}
