using System.IO.Compression;
using DotFileExplorer.Core.Archives;
using Microsoft.Extensions.DependencyInjection;
using UO.Mediator;
using UO.Mediator.Dispatching;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class ArchiveTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string At(string name) => Path.Combine(root.FullName, name);
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(".zip")]
    [InlineData(".7z")]
    public async Task RoundTripAndSelect(string extension)
    {
        Directory.CreateDirectory(At("docs/empty"));
        File.WriteAllText(At("docs/ışık.txt"), "İstanbul");
        File.WriteAllText(At("docs/zero"), "");
        File.WriteAllText(At("other"), "outside selection");
        var path = At("test" + extension);
        await new CreateArchiveHandler().HandleAsync(new([At("docs"), At("other")], path));
        if (extension == ".zip")
        {
            using var zip = ZipFile.OpenRead(path);
            Assert.Equal(0, zip.GetEntry("docs/empty/")!.CompressedLength);
        }
        var items = await new ListArchiveHandler().HandleAsync(new(path));
        Assert.Contains(items, e => e.Path == "docs/empty" && e.IsDirectory);
        Assert.Contains(items, e => e.Path == "docs/ışık.txt" && e.Size > 0);
        Assert.Equal(5, items.Count);
        await new ExtractArchiveHandler().HandleAsync(new(path, At("out"), ["docs"]));
        Assert.False(File.Exists(At("out/other")));
        Assert.True(Directory.Exists(At("out/docs/empty")));
        Assert.Equal("İstanbul", File.ReadAllText(At("out/docs/ışık.txt")));
        Assert.Equal(0, new FileInfo(At("out/docs/zero")).Length);
        await new ExtractArchiveHandler().HandleAsync(new(path, At("one"), ["other"]));
        Assert.Single(Directory.EnumerateFileSystemEntries(At("one")));
        Assert.Equal("outside selection", File.ReadAllText(At("one/other")));
        await new ExtractArchiveHandler().HandleAsync(new(path, At("all")));
        Assert.True(File.Exists(At("all/docs/zero")));
        Assert.True(File.Exists(At("all/other")));
    }

    [Fact]
    public async Task ReadRar5()
    {
        // SharpCompress 0.50.12 tests/TestArchives/Archives/Rar5.comment.plain.rar (MIT).
        var path = At("sample.RAR");
        File.WriteAllBytes(path, Convert.FromBase64String(
            "UmFyIRoHAQDB319WAwEEACUj1XYTAwKRAASRAADbmNhBgAABA0NNVDEyMzQ1Njc4OTAxMjM0NcOpdkIYxSkCAwuQAASQAKSDAkoDyL2AAAELcGF5bG9hZC50eHQKAxO+fr9q3rWXH2hlbGxvIGZyb20gUkFSIQodd1ZRAwUEAA=="));
        var item = Assert.Single(await new ListArchiveHandler().HandleAsync(new(path)));
        Assert.Equal("payload.txt", item.Path);
        await new ExtractArchiveHandler().HandleAsync(new(path, At("out")));
        Assert.Equal("hello from RAR!\n", File.ReadAllText(At("out/payload.txt")));
    }

    [Theory]
    [InlineData("../escaped")]
    [InlineData("dir\\..\\escaped")]
    [InlineData("/absolute")]
    [InlineData("C:\\other")]
    [InlineData("name:stream")]
    [InlineData("one//two")]
    [InlineData("dir/./file")]
    public async Task RejectUnsafePaths(string key)
    {
        var path = At("input.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry(key);
        await Assert.ThrowsAsync<InvalidDataException>(() => new ExtractArchiveHandler().HandleAsync(new(path, At("out"))));
        Assert.Single(root.EnumerateFileSystemInfos());
    }

    [Theory]
    [InlineData("folder", "folder/item")]
    [InlineData("File", "file")]
    [InlineData("dup", "dup")]
    public async Task RejectCollisions(string first, string second)
    {
        var path = At("input.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry(first);
            zip.CreateEntry(second);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => new ListArchiveHandler().HandleAsync(new(path)));
    }

    [Fact]
    public async Task RejectLinksAndLargeEntries()
    {
        var path = At("input.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            zip.CreateEntry("link").ExternalAttributes = unchecked((int)0xA1FF0000);
        await Assert.ThrowsAsync<InvalidDataException>(() => new ListArchiveHandler().HandleAsync(new(path)));
        var paths = new ArchivePaths();
        paths.Add("x", false, ArchivePaths.MaxBytes);
        Assert.Throws<InvalidDataException>(() => paths.Add("y", false, 1));
    }

    [Fact]
    public async Task PreserveTargetsAndCleanUpOnError()
    {
        var path = At("input.zip");
        File.WriteAllText(At("existing"), "keep");
        await Assert.ThrowsAsync<IOException>(() => new CreateArchiveHandler().HandleAsync(new([At("existing")], At("existing"))));
        await Assert.ThrowsAsync<IOException>(() => new ExtractArchiveHandler().HandleAsync(new(path, At("existing"))));
        Assert.Equal("keep", File.ReadAllText(At("existing")));
        File.WriteAllText(path, "broken");
        await Assert.ThrowsAsync<InvalidDataException>(() => new ListArchiveHandler().HandleAsync(new(path)));
        File.Delete(path);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var file = zip.CreateEntry("a", CompressionLevel.NoCompression).Open();
            file.Write("sample content"u8);
        }
        File.Copy(path, At("wrong.7z"));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ListArchiveHandler().HandleAsync(new(At("wrong.7z"))));
        var bytes = File.ReadAllBytes(path);
        bytes[bytes.AsSpan().IndexOf("sample content"u8)] ^= 1;
        File.WriteAllBytes(path, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => new ExtractArchiveHandler().HandleAsync(new(path, At("out"))));
        Assert.Equal(3, root.EnumerateFileSystemInfos().Count());
    }

    [Fact]
    public async Task CancelDuringWriteAndExtraction()
    {
        File.WriteAllText(At("source"), "example");
        var path = At("cancel.zip");
        using var cancel = new CancellationTokenSource();
        var progress = new CancelProgress(cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new CreateArchiveHandler().HandleAsync(new([At("source")], path, progress, cancel.Token)));
        Assert.Single(root.EnumerateFileSystemInfos());
        await new CreateArchiveHandler().HandleAsync(new([At("source")], path));
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExtractArchiveHandler().HandleAsync(
            new(path, At("out"), null, new CancelProgress(stop), stop.Token)));
        Assert.Equal(2, root.EnumerateFileSystemInfos().Count());
    }

    [Fact]
    public async Task RejectSourceLinksAndArchiveInsideSource()
    {
        var directory = Directory.CreateDirectory(At("source"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new CreateArchiveHandler().HandleAsync(new([directory.FullName], At("source/self.zip"))));
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(At("outside"), "data");
        File.CreateSymbolicLink(At("source/link"), At("outside"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new CreateArchiveHandler().HandleAsync(new([directory.FullName], At("linked.zip"))));
        Assert.False(File.Exists(At("linked.zip")));
    }

    [Fact]
    public async Task SupportRelativeArchiveRootsAndImplicitFolders()
    {
        var path = At("input.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("./");
            zip.CreateEntry("./inside/first");
            zip.CreateEntry("./inside/second");
        }
        var items = await new ListArchiveHandler().HandleAsync(new(path));
        Assert.Single(items, i => i.IsDirectory && i.Path == "inside");
        await new ExtractArchiveHandler().HandleAsync(new(path, At("out"), ["inside/second"]));
        Assert.True(File.Exists(At("out/inside/second")));
        Assert.False(File.Exists(At("out/inside/first")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectTruncatedAndSplitZip(bool split)
    {
        var path = At("bad.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry("doc");
        var bytes = File.ReadAllBytes(path);
        if (split) bytes[^18] = 1;
        File.WriteAllBytes(path, split ? bytes : bytes[..^8]);
        await Assert.ThrowsAsync<InvalidDataException>(() => new ExtractArchiveHandler().HandleAsync(new(path, At("out"))));
        Assert.Single(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task PreserveTargetCreatedDuringExtraction()
    {
        var path = At("input.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry("a");
        await Assert.ThrowsAsync<IOException>(() => new ExtractArchiveHandler().HandleAsync(
            new(path, At("out"), Progress: new CreateTarget(At("out")))));
        Assert.Equal("keep", File.ReadAllText(At("out/other")));
        Assert.Equal(2, root.EnumerateFileSystemInfos().Count());
    }

    [Fact]
    public async Task ArchiveCommandsUseApplicationDispatcher()
    {
        var services = new ServiceCollection();
        services.AddUOMediator(typeof(ListArchiveHandler).Assembly);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IRequestDispatcher>();
        File.WriteAllText(At("a"), "test");
        var file = await dispatcher.DispatchAsync(new CreateArchiveRequest([At("a")], At("file.zip")));
        var entry = Assert.Single(await dispatcher.DispatchAsync(new ListArchiveRequest(file)));
        var destination = await dispatcher.DispatchAsync(new ExtractArchiveRequest(file, At("out"), [entry.Path]));
        Assert.Equal("test", File.ReadAllText(Path.Combine(destination, entry.Name)));
    }

    [Fact]
    public async Task RejectEncryptedZipBeforeWriting()
    {
        var path = At("protected.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry("file");
        var data = File.ReadAllBytes(path);
        data[6] |= 1;
        var central = data.AsSpan().IndexOf("PK\x01\x02"u8);
        data[central + 8] |= 1;
        File.WriteAllBytes(path, data);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new ListArchiveHandler().HandleAsync(new(path)));
        Assert.Equal(Core.Strings.ArchiveEncrypted, error.Message);
        Assert.Single(root.EnumerateFileSystemInfos());
    }

    private sealed class CreateTarget(string destination) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value)
        {
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, "other"), "keep");
        }
    }

    private sealed class CancelProgress(CancellationTokenSource source) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => source.Cancel();
    }
}
