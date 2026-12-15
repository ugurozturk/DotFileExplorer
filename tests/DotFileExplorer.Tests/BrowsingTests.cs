using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Presentation;
using Microsoft.Extensions.DependencyInjection;
using UO.Mediator;
using UO.Mediator.Dispatching;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class BrowsingTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly ServiceProvider provider;
    private readonly IServiceScope scope;

    public BrowsingTests()
    {
        var services = new ServiceCollection();
        services.AddUOMediator(typeof(ListDirectoryHandler).Assembly);
        provider = services.BuildServiceProvider(validateScopes: true);
        scope = provider.CreateScope();
    }

    private IRequestDispatcher Dispatcher => scope.ServiceProvider.GetRequiredService<IRequestDispatcher>();

    [Fact]
    public async Task ListsImmediateChildrenWithFoldersFirstAndNamesSorted()
    {
        var zulu = root.CreateSubdirectory("Zulu");
        var beta = root.CreateSubdirectory("Beta");
        await File.WriteAllTextAsync(Path.Combine(beta.FullName, "nested"), "");
        var alpha = Path.Combine(root.FullName, "Alpha.txt");
        var bravo = Path.Combine(root.FullName, "Bravo.txt");
        await File.WriteAllTextAsync(bravo, "");
        await File.WriteAllTextAsync(alpha, "");

        var entries = await Dispatcher.DispatchAsync(new ListDirectoryRequest(root.FullName));

        Assert.Equal([
            new DirectoryEntry("Beta", beta.FullName, true),
            new DirectoryEntry("Zulu", zulu.FullName, true),
            new DirectoryEntry("Alpha.txt", alpha, false),
            new DirectoryEntry("Bravo.txt", bravo, false)
        ], entries);
    }

    [Fact]
    public async Task OpensEmptyChildAndReturnsToParent()
    {
        var child = root.CreateSubdirectory("Child");
        var browser = new BrowserViewModel(Dispatcher);
        await browser.OpenDirectoryAsync(child.FullName);

        Assert.Empty(browser.Entries);
        Assert.Equal("Bu klasör boş.", browser.Status);
        Assert.True(browser.CanGoUp);

        await browser.GoUpAsync();
        Assert.Equal(root.FullName, browser.CurrentPath);
        Assert.Equal(child.FullName, Assert.Single(browser.Entries).FullPath);
    }

    [Fact]
    public async Task MissingDirectoryKeepsLastSuccessfulListing()
    {
        var child = root.CreateSubdirectory("Child");
        var browser = new BrowserViewModel(Dispatcher);
        await browser.OpenDirectoryAsync(root.FullName);
        child.Delete();

        await browser.OpenDirectoryAsync(child.FullName);

        Assert.Equal(root.FullName, browser.CurrentPath);
        Assert.Equal(child.FullName, Assert.Single(browser.Entries).FullPath);
        Assert.Equal("Klasör bulunamadı.", browser.Status);
        Assert.False(browser.IsBusy);
    }

    public void Dispose()
    {
        scope.Dispose();
        provider.Dispose();
        root.Delete(recursive: true);
    }

    [Fact]
    public async Task HiddenEntriesAndExtensionsAffectOnlyPresentation()
    {
        root.CreateSubdirectory(".hidden");
        root.CreateSubdirectory("Folder.ext");
        var path = Path.Combine(root.FullName, "a.b.txt");
        await File.WriteAllTextAsync(path, "");
        await File.WriteAllTextAsync(Path.Combine(root.FullName, ".env"), "");
        var browser = new BrowserViewModel(Dispatcher);
        await browser.OpenDirectoryAsync(root.FullName);
        Assert.Equal(2, browser.Entries.Count);
        await browser.ApplySettingsAsync(new() { Listing = new(ShowHidden: true, ShowExtensions: false) });
        Assert.Equal(4, browser.Entries.Count);
        Assert.Contains(browser.Entries, x => x.DisplayName == ".env");
        Assert.Contains(browser.Entries, x => x.DisplayName == "Folder.ext");
        Assert.Contains(browser.Entries, x => x.DisplayName == "a.b" && x.Name == "a.b.txt" && x.FullPath == path);
    }

    [Theory]
    [InlineData(true, true, "Beta,Charlie,Alpha")]
    [InlineData(false, true, "Charlie,Beta,Alpha")]
    [InlineData(false, false, "Alpha,Beta,Charlie")]
    public async Task SortsByUserPreferences(bool foldersFirst, bool descending, string expected)
    {
        root.CreateSubdirectory("Beta");
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "Alpha"), "");
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "Charlie"), "");
        var entries = await Dispatcher.DispatchAsync(new ListDirectoryRequest(root.FullName,
            new(Descending: descending, FoldersFirst: foldersFirst)));
        Assert.Equal(expected, string.Join(',', entries.Select(e => e.Name)));
    }

    [Fact]
    public async Task CreatesAndRefreshesWithoutOverwriting()
    {
        var browser = new BrowserViewModel(Dispatcher);
        await browser.OpenDirectoryAsync(root.FullName);
        var folder = await browser.CreateAsync(EntryNames.Suggest(root.FullName, true), true);
        Assert.True(Directory.Exists(folder));
        Assert.Equal("Yeni klasör (2)", EntryNames.Suggest(root.FullName, true));
        var file = await browser.CreateAsync("Yeni metin dosyası", false);
        Assert.NotNull(file);
        Assert.Equal("", await File.ReadAllTextAsync(file));
        Assert.Equal("Yeni metin dosyası (2).txt", EntryNames.Suggest(root.FullName, false));
        await File.WriteAllTextAsync(file, "koru");
        await Assert.ThrowsAsync<IOException>(() => browser.CreateAsync("Yeni metin dosyası.txt", false));
        await Assert.ThrowsAsync<IOException>(() => browser.CreateAsync("Yeni klasör", true));
        Assert.Equal("koru", await File.ReadAllTextAsync(file));
        Assert.False(browser.IsBusy);
        Assert.Equal(2, browser.Entries.Count);
        File.Delete(file);
        await browser.RefreshAsync();
        Assert.Single(browser.Entries);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(" ")]
    [InlineData("../test")]
    [InlineData("alt/öğe")]
    [InlineData("alt\\öğe")]
    public async Task RejectsInvalidNames(string name)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Dispatcher.DispatchAsync(new CreateDirectoryRequest(root.FullName, name)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Dispatcher.DispatchAsync(new CreateTextFileRequest(root.FullName, name)));
        Assert.Empty(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task PersistsPreferencesAndRestoresLastSuccessfulFolder()
    {
        var store = new JsonSettingsService(root.FullName);
        Assert.Equal(new ExplorerSettings(), store.Load());
        var child = root.CreateSubdirectory("Child");
        var browser = new BrowserViewModel(Dispatcher, store);
        await browser.ApplySettingsAsync(new()
        {
            Startup = StartupLocation.LastFolder, Listing = new(true, false, true, false)
        });
        await browser.OpenDirectoryAsync(child.FullName);
        await browser.OpenDirectoryAsync(Path.Combine(child.FullName, "missing"));
        var next = new BrowserViewModel(Dispatcher, store);
        await next.InitializeAsync();
        Assert.Equal(child.FullName, next.CurrentPath);
        Assert.Equal(browser.Settings, next.Settings);
        child.Delete();
        var fallback = new BrowserViewModel(Dispatcher, store);
        await fallback.InitializeAsync();
        Assert.True(fallback.IsHome);
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "settings.json"), "{");
        Assert.Equal(new ExplorerSettings(), store.Load());
    }

    [Fact]
    public async Task CustomLocationAppliesOnNextStartup()
    {
        var store = new JsonSettingsService(root.FullName);
        var browser = new BrowserViewModel(Dispatcher, store);
        await browser.ApplySettingsAsync(new() { Startup = StartupLocation.Custom, CustomPath = root.FullName });
        Assert.True(browser.IsHome);
        var next = new BrowserViewModel(Dispatcher, store);
        await next.InitializeAsync();
        Assert.Equal(root.FullName, next.CurrentPath);
        var draft = new SettingsViewModel(next.Settings);
        draft.Reset();
        Assert.Equal(new ExplorerSettings(), draft.Draft);
        Assert.Equal(next.Settings, store.Load());
    }
}
