using System.Globalization;
using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Presentation;
using Microsoft.Extensions.DependencyInjection;
using UO.Mediator;
using UO.Mediator.Dispatching;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class HistoryTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly ServiceProvider provider;
    private readonly BrowserViewModel browser;
    private readonly string source;
    private readonly string target;

    public HistoryTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr");
        var services = new ServiceCollection();
        services.AddUOMediator(typeof(TransferEntryHandler).Assembly);
        provider = services.BuildServiceProvider();
        browser = new BrowserViewModel(provider.GetRequiredService<IRequestDispatcher>());
        source = root.CreateSubdirectory("source").FullName;
        target = root.CreateSubdirectory("target").FullName;
    }

    private Task<IReadOnlyList<string>> Transfer(string[] paths, EntryTransferOperation operation = EntryTransferOperation.Copy,
        EntryConflictResolution resolution = EntryConflictResolution.Cancel) =>
        browser.TransferAsync(paths, target, operation, _ => Task.FromResult(resolution));

    [Theory]
    [InlineData(EntryTransferOperation.Copy)]
    [InlineData(EntryTransferOperation.Move)]
    public async Task MultiSelectionIsOneStepAndRestoresExactKeepBothNames(EntryTransferOperation operation)
    {
        var folder = Directory.CreateDirectory(Path.Combine(source, "folder"));
        var file = Path.Combine(source, "a.txt");
        var existing = Path.Combine(target, "a.txt");
        var duplicate = Path.Combine(target, "a (2).txt");
        var nested = Path.Combine(target, "folder", "b");
        File.WriteAllText(file, "new");
        File.WriteAllText(existing, "old");
        File.WriteAllText(Path.Combine(folder.FullName, "b"), "nested");
        await browser.OpenDirectoryAsync(source);
        await browser.OpenTabAsync(target);
        await Transfer([file, folder.FullName], operation, EntryConflictResolution.KeepBoth);
        Assert.True(browser.CanUndo);
        for (var i = 0; i < 2; i++)
        {
            await browser.UndoAsync();
            Assert.False(browser.CanUndo);
            Assert.True(browser.CanRedo);
            Assert.Single(browser.Entries);
            Assert.False(File.Exists(duplicate));
            Assert.False(File.Exists(nested));
            Assert.True(File.Exists(file));
            Assert.True(Directory.Exists(folder.FullName));
            await browser.RedoAsync();
            Assert.False(browser.CanRedo);
            Assert.Equal("new", File.ReadAllText(duplicate));
            Assert.Equal("nested", File.ReadAllText(nested));
            Assert.Equal("old", File.ReadAllText(existing));
            Assert.Equal(operation == EntryTransferOperation.Copy, File.Exists(file));
        }
    }

    [Fact]
    public async Task ModifiedCopyStopsEntireBatchEvenWithSameLengthAndTimestamp()
    {
        var a = Path.Combine(source, "a");
        var b = Path.Combine(source, "b");
        File.WriteAllText(a, "old");
        File.WriteAllText(b, "other");
        await Transfer([a, b]);
        var copy = Path.Combine(target, "a");
        var written = File.GetLastWriteTimeUtc(copy);
        File.WriteAllText(copy, "new");
        File.SetLastWriteTimeUtc(copy, written);
        await browser.UndoAsync();
        Assert.True(browser.CanUndo);
        Assert.False(browser.CanRedo);
        Assert.Equal("new", File.ReadAllText(copy));
        Assert.True(File.Exists(Path.Combine(target, "b")));
        Assert.Contains("değişti", browser.Status);
    }

    [Fact]
    public async Task AddedChildrenPreventUndoAndChangedSourcePreventsRedo()
    {
        var folder = Directory.CreateDirectory(Path.Combine(source, "folder")).FullName;
        await Transfer([folder]);
        var extra = Path.Combine(target, "folder", "extra");
        File.WriteAllText(extra, "extra");
        await browser.UndoAsync();
        Assert.True(File.Exists(extra));
        File.Delete(extra);
        await browser.UndoAsync();
        Assert.True(browser.CanRedo);
        File.WriteAllText(Path.Combine(folder, "new"), "new");
        await browser.RedoAsync();
        Assert.False(Directory.Exists(Path.Combine(target, "folder")));
        Assert.True(browser.CanRedo);
        Assert.False(browser.IsBusy);
    }

    [Fact]
    public async Task ReplacementIsExcludedFromMixedBatchAndInvalidatesPriorCopy()
    {
        var a = Path.Combine(source, "a");
        var b = Path.Combine(source, "b");
        File.WriteAllText(a, "same");
        File.WriteAllText(b, "other");
        await Transfer([a]);
        await Transfer([a, b], resolution: EntryConflictResolution.Replace);
        Assert.Contains("1 öğe geri alınamaz", browser.Status);
        await browser.UndoAsync();
        Assert.False(browser.CanUndo);
        Assert.True(File.Exists(Path.Combine(target, "a")));
        Assert.False(File.Exists(Path.Combine(target, "b")));
        await Transfer([a], resolution: EntryConflictResolution.Skip);
        Assert.True(browser.CanRedo);
        await Transfer([a], resolution: EntryConflictResolution.Replace);
        Assert.False(browser.CanRedo);
        Assert.False(browser.CanUndo);
    }

    [Fact]
    public async Task MoveTracksTabsAndPinsAndNeverOverwritesOccupiedSource()
    {
        var folder = Directory.CreateDirectory(Path.Combine(source, "folder")).FullName;
        var moved = Path.Combine(target, "folder");
        await browser.ApplySettingsAsync(new() { VerifyTransferHash = true });
        await browser.OpenDirectoryAsync(folder);
        Assert.True(browser.PinFolder(folder));
        await Transfer([folder], EntryTransferOperation.Move);
        File.WriteAllText(folder, "busy");
        await browser.UndoAsync();
        Assert.Equal("busy", File.ReadAllText(folder));
        Assert.Equal(moved, browser.CurrentPath);
        File.Delete(folder);
        await browser.UndoAsync();
        Assert.Equal(folder, browser.CurrentPath);
        Assert.True(browser.IsFolderPinned(folder));
        await browser.RedoAsync();
        Assert.Equal(moved, browser.CurrentPath);
        Assert.True(browser.IsFolderPinned(moved));
    }

    [Fact]
    public async Task CopyNextToItselfCanBeReplayedWithoutDependingOnOriginalNameConflict()
    {
        var file = Path.Combine(target, "file");
        File.WriteAllText(file, "data");
        await Transfer([file], resolution: EntryConflictResolution.KeepBoth);
        await browser.UndoAsync();
        await browser.RedoAsync();
        Assert.Equal("data", File.ReadAllText(Path.Combine(target, "file (2)")));
        await browser.UndoAsync();
        await browser.OpenDirectoryAsync(source);
        await browser.CreateAsync("other", false);
        Assert.False(browser.CanRedo);
    }

    [Fact]
    public async Task UndoDoesNotFollowLinks()
    {
        if (OperatingSystem.IsWindows()) return;
        var linked = root.CreateSubdirectory("outside").FullName;
        var file = Path.Combine(linked, "keep");
        File.WriteAllText(file, "safe");
        var link = Directory.CreateSymbolicLink(Path.Combine(source, "link"), linked);
        await Transfer([link.FullName]);
        await browser.UndoAsync();
        Assert.False(Path.Exists(Path.Combine(target, "link")));
        Assert.Equal("safe", File.ReadAllText(file));
        await browser.RedoAsync();
        Assert.Equal(linked, new DirectoryInfo(Path.Combine(target, "link")).LinkTarget);
    }

    [Fact]
    public async Task HistoryKeepsLastFiftyBatchesInOrder()
    {
        for (var i = 0; i <= 50; i++)
        {
            var file = Path.Combine(source, $"file{i}");
            File.WriteAllText(file, "data");
            await Transfer([file]);
        }
        for (var i = 50; i > 0; i--)
        {
            await browser.UndoAsync();
            Assert.False(File.Exists(Path.Combine(target, $"file{i}")));
        }
        Assert.False(browser.CanUndo);
        Assert.True(File.Exists(Path.Combine(target, "file0")));
        await browser.RedoAsync();
        Assert.True(File.Exists(Path.Combine(target, "file1")));
        Assert.False(File.Exists(Path.Combine(target, "file2")));
    }

    [Fact]
    public async Task UndoReturnsTabsInsideRemovedCopyToItsParent()
    {
        var folder = Directory.CreateDirectory(Path.Combine(source, "folder"));
        folder.CreateSubdirectory("child");
        await Transfer([folder.FullName]);
        await browser.OpenDirectoryAsync(Path.Combine(target, "folder", "child"));
        await browser.UndoAsync();
        Assert.Equal(target, browser.CurrentPath);
        Assert.Empty(browser.Entries);
        await browser.RedoAsync();
        Assert.Equal("folder", Assert.Single(browser.Entries).Name);
    }

    [Fact]
    public async Task RedirectedParentCannotRemoveAnUnrelatedFile()
    {
        if (OperatingSystem.IsWindows()) return;
        var file = Path.Combine(source, "file");
        File.WriteAllText(file, "original");
        await Transfer([file]);
        var elsewhere = root.CreateSubdirectory("elsewhere").FullName;
        File.Copy(file, Path.Combine(elsewhere, "file"));
        Directory.Move(target, target + "-old");
        Directory.CreateSymbolicLink(target, elsewhere);
        await browser.UndoAsync();
        Assert.True(File.Exists(Path.Combine(elsewhere, "file")));
        Assert.True(browser.CanUndo);
        Assert.Contains("değişti", browser.Status);
    }

    public void Dispose()
    {
        provider.Dispose();
        root.Delete(recursive: true);
    }
}
