using System.Globalization;
using System.Runtime.ExceptionServices;
using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Presentation;
using Microsoft.Extensions.DependencyInjection;
using UO.Mediator;
using UO.Mediator.Dispatching;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class TransferTests : IDisposable
{
    public TransferTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr");
    }

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly TransferEntryHandler handler = new();

    [Fact]
    public async Task CopiesNestedFoldersAndMovesFiles()
    {
        var source = root.CreateSubdirectory("Source");
        var nested = source.CreateSubdirectory("Nested");
        var target = root.CreateSubdirectory("Target");
        var file = Path.Combine(nested.FullName, "data.bin");
        await File.WriteAllBytesAsync(file, [1, 2, 3, 255]);

        var copy = await handler.HandleAsync(new(source.FullName, target.FullName, EntryTransferOperation.Copy));
        Assert.Equal(EntryTransferStatus.Completed, copy.Status);
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, await File.ReadAllBytesAsync(Path.Combine(copy.DestinationPath, "Nested", "data.bin")));
        Assert.True(File.Exists(file));

        var move = await handler.HandleAsync(new(file, target.FullName, EntryTransferOperation.Move));
        Assert.Equal(EntryTransferStatus.Completed, move.Status);
        Assert.False(File.Exists(file));
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, await File.ReadAllBytesAsync(move.DestinationPath));
        Assert.DoesNotContain(target.EnumerateFileSystemInfos(), item => item.Name.StartsWith(".dotfileexplorer-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(EntryTransferOperation.Copy)]
    [InlineData(EntryTransferOperation.Move)]
    public async Task VerifiesNestedFilesBeforeCompletingTransfer(EntryTransferOperation operation)
    {
        var source = root.CreateSubdirectory("Source");
        var nested = source.CreateSubdirectory("Nested");
        nested.CreateSubdirectory("Empty");
        var file = Path.Combine(nested.FullName, "data.bin");
        await File.WriteAllBytesAsync(file, [1, 2, 3, 255]);
        var target = root.CreateSubdirectory("Target");
        var existing = target.CreateSubdirectory(source.Name);
        await File.WriteAllTextAsync(Path.Combine(existing.FullName, "old.txt"), "old");

        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(nested.FullName, "link"), "data.bin");
        }

        var request = new TransferEntryRequest(source.FullName, target.FullName, operation, EntryConflictResolution.Replace)
        {
            VerifyTransferHash = true
        };
        var result = await handler.HandleAsync(request);

        Assert.Equal(EntryTransferStatus.Completed, result.Status);
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, await File.ReadAllBytesAsync(Path.Combine(result.DestinationPath, "Nested", "data.bin")));
        Assert.True(Directory.Exists(Path.Combine(result.DestinationPath, "Nested", "Empty")));
        Assert.Equal(operation == EntryTransferOperation.Copy, Directory.Exists(source.FullName));
        Assert.False(File.Exists(Path.Combine(result.DestinationPath, "old.txt")));
        Assert.Single(target.GetFileSystemInfos());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("data.bin", new FileInfo(Path.Combine(result.DestinationPath, "Nested", "link")).LinkTarget);
        }
    }

    [Fact]
    public async Task RejectsEqualLengthFilesWithDifferentHashes()
    {
        var source = root.CreateSubdirectory("Source").CreateSubdirectory("Nested");
        var target = root.CreateSubdirectory("Target").CreateSubdirectory("Nested");
        var file = Path.Combine(source.FullName, "data.bin");
        var copy = Path.Combine(target.FullName, "data.bin");
        await File.WriteAllBytesAsync(file, [1, 2, 3]);
        await File.WriteAllBytesAsync(copy, [1, 2, 4]);
        File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(file));

        var error = Assert.Throws<TransferVerificationException>(() =>
            TransferEntryHandler.VerifyCopy(source.Parent!.FullName, target.Parent!.FullName));

        Assert.Contains("SHA-256", error.Message);
        Assert.Contains("hash değerleri eşleşmiyor", error.Message);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task ConflictsPreserveExistingEntriesUntilResolved()
    {
        var source = root.CreateSubdirectory("Source");
        var target = root.CreateSubdirectory("Target");
        var file = Path.Combine(source.FullName, "notes.txt");
        var existing = Path.Combine(target.FullName, "notes.txt");
        await File.WriteAllTextAsync(file, "new");
        await File.WriteAllTextAsync(existing, "old");
        var request = new TransferEntryRequest(file, target.FullName, EntryTransferOperation.Copy);

        var conflict = await handler.HandleAsync(request);
        Assert.Equal(EntryTransferStatus.Conflict, conflict.Status);
        Assert.True(conflict.CanReplace);
        Assert.Equal("old", await File.ReadAllTextAsync(existing));
        Assert.Equal(EntryTransferStatus.Skipped, (await handler.HandleAsync(request with { Resolution = EntryConflictResolution.Skip })).Status);
        var duplicate = await handler.HandleAsync(request with { Resolution = EntryConflictResolution.KeepBoth });
        Assert.Equal("notes (2).txt", Path.GetFileName(duplicate.DestinationPath));
        Assert.Equal("new", await File.ReadAllTextAsync(duplicate.DestinationPath));
        Assert.Equal("old", await File.ReadAllTextAsync(existing));
        await handler.HandleAsync(request with { Operation = EntryTransferOperation.Move, Resolution = EntryConflictResolution.Replace });
        Assert.Equal("new", await File.ReadAllTextAsync(existing));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task MissingDestinationNamesDoNotThrowFirstChanceExceptions()
    {
        var source = root.CreateSubdirectory("Source");
        var target = root.CreateSubdirectory("Target");
        var file = Path.Combine(source.FullName, "item.txt");
        await File.WriteAllTextAsync(file, "content");
        var request = new TransferEntryRequest(file, target.FullName, EntryTransferOperation.Copy);
        var exceptions = 0;
        void OnFirstChanceException(object? sender, FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is FileNotFoundException missing && missing.FileName is { } path &&
                TransferPaths.Contains(target.FullName, path))
            {
                Interlocked.Increment(ref exceptions);
            }
        }
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
        try
        {
            Assert.Equal(EntryTransferStatus.Completed, (await handler.HandleAsync(request)).Status);
            Assert.Equal(EntryTransferStatus.Completed, (await handler.HandleAsync(request with
            {
                Resolution = EntryConflictResolution.KeepBoth
            })).Status);
            Assert.Equal(0, exceptions);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
        }
    }

    [Fact]
    public async Task DanglingDestinationLinkStillCausesConflict()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var source = root.CreateSubdirectory("Source");
        var target = root.CreateSubdirectory("Target");
        var file = Path.Combine(source.FullName, "item.txt");
        await File.WriteAllTextAsync(file, "content");
        var link = Path.Combine(target.FullName, "item.txt");
        File.CreateSymbolicLink(link, "missing");

        var conflict = await handler.HandleAsync(new(file, target.FullName, EntryTransferOperation.Move));

        Assert.Equal(EntryTransferStatus.Conflict, conflict.Status);
        Assert.Equal("missing", new FileInfo(link).LinkTarget);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task RejectsDescendantAndSelfReplacementButPermitsDuplicate()
    {
        var source = root.CreateSubdirectory("Source");
        var child = source.CreateSubdirectory("Child");
        await Assert.ThrowsAsync<IOException>(() => handler.HandleAsync(new(source.FullName, child.FullName, EntryTransferOperation.Copy)));
        var same = new TransferEntryRequest(source.FullName, root.FullName, EntryTransferOperation.Copy);
        Assert.False((await handler.HandleAsync(same)).CanReplace);
        await Assert.ThrowsAsync<IOException>(() => handler.HandleAsync(same with { Resolution = EntryConflictResolution.Replace }));
        Assert.Equal(EntryTransferStatus.Skipped, (await handler.HandleAsync(same with { Operation = EntryTransferOperation.Move })).Status);
        var duplicate = await handler.HandleAsync(same with { Resolution = EntryConflictResolution.KeepBoth });
        Assert.True(Directory.Exists(Path.Combine(duplicate.DestinationPath, "Child")));
        Assert.True(child.Exists);
    }

    [Fact]
    public async Task ReplacesEntireDirectoryAfterCopyCompletes()
    {
        var source = root.CreateSubdirectory("Source").CreateSubdirectory("Folder");
        var target = root.CreateSubdirectory("Target");
        var existing = target.CreateSubdirectory("Folder");
        await File.WriteAllTextAsync(Path.Combine(source.FullName, "new.txt"), "new");
        await File.WriteAllTextAsync(Path.Combine(existing.FullName, "old.txt"), "old");
        await handler.HandleAsync(new(source.FullName, target.FullName, EntryTransferOperation.Copy, EntryConflictResolution.Replace));
        Assert.Equal("new.txt", Assert.Single(existing.GetFiles()).Name);
        Assert.True(File.Exists(Path.Combine(source.FullName, "new.txt")));
        Assert.Single(target.GetFileSystemInfos());
    }

    [Fact]
    public async Task MovesDirectoryFromSystemTemporaryFolderToBuildVolume()
    {
        // The build output can reside on a different volume from the system temporary folder.
        var destination = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"transfer-test-{Guid.NewGuid():N}"));
        try
        {
            var source = root.CreateSubdirectory("Source");
            var nested = source.CreateSubdirectory("Nested");
            await File.WriteAllTextAsync(Path.Combine(nested.FullName, "item.txt"), "content");
            var result = await handler.HandleAsync(new(source.FullName, destination.FullName, EntryTransferOperation.Move));
            Assert.Equal(EntryTransferStatus.Completed, result.Status);
            Assert.False(Directory.Exists(source.FullName));
            Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(result.DestinationPath, "Nested", "item.txt")));
            Assert.Single(destination.GetFileSystemInfos());
        }
        finally
        {
            destination.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CopiesSymbolicLinksWithoutTraversingTheirTargets()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var source = root.CreateSubdirectory("Source");
        var target = root.CreateSubdirectory("Target");
        var outside = root.CreateSubdirectory("Outside");
        await File.WriteAllTextAsync(Path.Combine(outside.FullName, "keep.txt"), "keep");
        Directory.CreateSymbolicLink(Path.Combine(source.FullName, "link"), outside.FullName);
        File.CreateSymbolicLink(Path.Combine(source.FullName, "dangling"), "missing");
        var result = await handler.HandleAsync(new(source.FullName, target.FullName, EntryTransferOperation.Copy));
        Assert.Equal(outside.FullName, new DirectoryInfo(Path.Combine(result.DestinationPath, "link")).LinkTarget);
        Assert.Equal("missing", new FileInfo(Path.Combine(result.DestinationPath, "dangling")).LinkTarget);
        Assert.True(File.Exists(Path.Combine(outside.FullName, "keep.txt")));
        var alias = Path.Combine(root.FullName, "alias");
        Directory.CreateSymbolicLink(alias, source.FullName);
        await Assert.ThrowsAsync<IOException>(() => handler.HandleAsync(new(source.FullName, alias, EntryTransferOperation.Copy)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrowserRefreshesSourceTargetAndMovedFolderTabs(bool verifyTransferHash)
    {
        var source = root.CreateSubdirectory("Source");
        var target = root.CreateSubdirectory("Target");
        var child = source.CreateSubdirectory("Child");
        await File.WriteAllTextAsync(Path.Combine(child.FullName, "item.txt"), "item");
        var services = new ServiceCollection();
        services.AddUOMediator(typeof(TransferEntryHandler).Assembly);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var browser = new BrowserViewModel(scope.ServiceProvider.GetRequiredService<IRequestDispatcher>());
        await browser.ApplySettingsAsync(new() { VerifyTransferHash = verifyTransferHash });
        await browser.OpenDirectoryAsync(source.FullName);
        var sourceTab = browser.ActiveTab;
        await browser.OpenTabAsync(target.FullName);
        var targetTab = browser.ActiveTab;
        await browser.OpenTabAsync(child.FullName);
        var movedTab = browser.ActiveTab;
        browser.SelectTab(sourceTab);
        Assert.True(browser.PinFolder(child.FullName));
        await browser.TransferAsync([child.FullName], target.FullName, EntryTransferOperation.Move,
            _ => Task.FromResult(EntryConflictResolution.Cancel));
        var newPath = Path.Combine(target.FullName, child.Name);
        Assert.Empty(sourceTab.Entries);
        Assert.Equal(newPath, Assert.Single(targetTab.Entries).FullPath);
        Assert.Equal(newPath, movedTab.CurrentPath);
        Assert.Equal("item.txt", Assert.Single(movedTab.Entries).Name);
        Assert.Contains(browser.PinnedFolders, folder => folder.FullPath == newPath);
        Assert.False(browser.IsBusy);
        Assert.Contains("1 öğe taşındı", browser.Status);
    }

    [Fact]
    public async Task BrowserCancelsRemainingItemsAndReleasesBusyState()
    {
        var source = root.CreateSubdirectory("Source");
        var target = root.CreateSubdirectory("Target");
        var first = Path.Combine(source.FullName, "first.txt");
        var second = Path.Combine(source.FullName, "second.txt");
        await File.WriteAllTextAsync(first, "new");
        await File.WriteAllTextAsync(second, "new");
        await File.WriteAllTextAsync(Path.Combine(target.FullName, "first.txt"), "old");
        var services = new ServiceCollection();
        services.AddUOMediator(typeof(TransferEntryHandler).Assembly);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var browser = new BrowserViewModel(scope.ServiceProvider.GetRequiredService<IRequestDispatcher>());
        await browser.OpenDirectoryAsync(source.FullName);
        await browser.TransferAsync([first, second], target.FullName, EntryTransferOperation.Move, _ =>
        {
            Assert.True(browser.IsBusy);
            Assert.False(browser.CanChangeTabs);
            return Task.FromResult(EntryConflictResolution.Cancel);
        });
        Assert.False(browser.IsBusy);
        Assert.Equal(2, browser.Entries.Count);
        Assert.False(File.Exists(Path.Combine(target.FullName, "second.txt")));
        Assert.Contains("iptal edildi", browser.Status);
    }

    public void Dispose() => root.Delete(recursive: true);
}
