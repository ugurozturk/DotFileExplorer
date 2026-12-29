using System.Globalization;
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
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr");
        var services = new ServiceCollection();
        services.AddUOMediator(typeof(ListDirectoryHandler).Assembly);
        provider = services.BuildServiceProvider(validateScopes: true);
        scope = provider.CreateScope();
    }

    private IRequestDispatcher Dispatcher => scope.ServiceProvider.GetRequiredService<IRequestDispatcher>();

    [Fact]
    public async Task DrivesRefreshTogetherAndKeepTheLastSuccessfulSnapshotOnFailure()
    {
        var browser = new BrowserViewModel(Dispatcher);
        var notifications = 0;
        browser.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(browser.Drives))
            {
                notifications++;
            }
        };
        var system = new DriveEntry("Yerel disk", "/");
        var external = new DriveEntry("USB", "/Volumes/USB");
        await browser.RefreshDrivesAsync(() => [system]);
        await browser.RefreshDrivesAsync(() => [system, external]);
        await browser.RefreshDrivesAsync(() => [system, external]);
        await browser.RefreshDrivesAsync(() => throw new IOException());
        Assert.Equal([system, external], browser.Drives);
        Assert.Equal(2, notifications);

        await browser.RefreshDrivesAsync(() => [system]);
        Assert.Equal(system, Assert.Single(browser.Drives));
        Assert.Equal(3, notifications);
    }

    [Fact]
    public async Task DriveNavigationAndTransferUseTheSelectedPath()
    {
        var browser = new BrowserViewModel(Dispatcher);
        var target = root.CreateSubdirectory("USB Disk");
        var source = Path.Combine(root.FullName, "sample.txt");
        await File.WriteAllTextAsync(source, "sample");
        await browser.RefreshDrivesAsync(() => [new("USB Disk", target.FullName)]);
        var drive = Assert.Single(browser.Drives);
        await browser.OpenDirectoryAsync(drive.FullPath);
        Assert.Equal(target.FullName, browser.CurrentPath);
        await browser.TransferAsync([source], drive.FullPath, EntryTransferOperation.Copy,
            _ => Task.FromResult(EntryConflictResolution.Cancel));
        Assert.Equal(Path.Combine(target.FullName, "sample.txt"), Assert.Single(browser.Entries).FullPath);
    }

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
    public async Task SortsTurkishNamesByCultureThenOrdinalInBothDirections()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            foreach (var name in new[] { "İzmir", "Isparta", "ışık", "iglo", "Şile", "Sivas", "a\u00adb", "ab" })
            {
                await File.WriteAllTextAsync(Path.Combine(root.FullName, name), "");
            }
            var expected = root.GetFiles().Select(file => file.Name)
                .Order(StringComparer.CurrentCultureIgnoreCase).ThenBy(name => name, StringComparer.Ordinal)
                .ToArray();
            foreach (var descending in new[] { false, true })
            {
                var entries = await Dispatcher.DispatchAsync(new ListDirectoryRequest(root.FullName,
                    new(Descending: descending)));
                Assert.Equal(descending ? expected.Reverse() : expected, entries.Select(entry => entry.Name));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task HonorsHiddenAttributeOnNamesWithoutDot()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            return;
        }
        var path = Path.Combine(root.FullName, "secret.txt");
        await File.WriteAllTextAsync(path, "");
        File.SetAttributes(path, FileAttributes.Hidden);
        Assert.Empty(await Dispatcher.DispatchAsync(new ListDirectoryRequest(root.FullName)));
        var all = await Dispatcher.DispatchAsync(new ListDirectoryRequest(root.FullName, new(ShowHidden: true)));
        Assert.Equal(path, Assert.Single(all).FullPath);
    }

    [Fact]
    public async Task ListsSymbolicLinksWithTheirOwnPathsAndTargetTypes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var folder = root.CreateSubdirectory("folder");
        var file = Path.Combine(folder.FullName, "file");
        await File.WriteAllTextAsync(file, "");
        var directoryLink = Directory.CreateSymbolicLink(Path.Combine(root.FullName, "alias"), folder.FullName);
        var fileLink = File.CreateSymbolicLink(Path.Combine(root.FullName, "copy"), file);
        var entries = await Dispatcher.DispatchAsync(new ListDirectoryRequest(root.FullName));
        Assert.Contains(new DirectoryEntry("alias", directoryLink.FullName, true), entries);
        Assert.Contains(new DirectoryEntry("copy", fileLink.FullName, false), entries);
    }

    [Fact]
    public async Task InaccessibleFolderDoesNotAppearEmpty()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var folder = root.CreateSubdirectory("restricted");
        var mode = File.GetUnixFileMode(folder.FullName);
        try
        {
            File.SetUnixFileMode(folder.FullName, UnixFileMode.None);
            if (Record.Exception(() => folder.GetFileSystemInfos()) is UnauthorizedAccessException)
            {
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                    Dispatcher.DispatchAsync(new ListDirectoryRequest(folder.FullName)));
            }
        }
        finally
        {
            File.SetUnixFileMode(folder.FullName, mode);
        }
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
            Startup = StartupLocation.LastFolder, Listing = new(true, false, true, false), VerifyTransferHash = true
        });
        await browser.OpenDirectoryAsync(child.FullName);
        await browser.OpenDirectoryAsync(Path.Combine(child.FullName, "missing"));
        var next = new BrowserViewModel(Dispatcher, store);
        await next.InitializeAsync();
        Assert.Equal(child.FullName, next.CurrentPath);
        Assert.Equal(browser.Settings, next.Settings);
        Assert.True(next.Settings.VerifyTransferHash);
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

    [Fact]
    public async Task TransferHashVerificationDefaultsToOffAndResetsToOff()
    {
        var store = new JsonSettingsService(root.FullName);
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "settings.json"), "{\"Startup\":0,\"Listing\":{}}");
        Assert.False(store.Load().VerifyTransferHash);
        var draft = new SettingsViewModel(new() { VerifyTransferHash = true });
        draft.Reset();
        Assert.False(draft.Draft.VerifyTransferHash);
    }

    [Fact]
    public async Task TabsKeepIndependentLocationsListingsAndHistory()
    {
        var firstFolder = root.CreateSubdirectory("First");
        var secondFolder = root.CreateSubdirectory("Second");
        var browser = new BrowserViewModel(Dispatcher);
        var first = browser.ActiveTab;
        await browser.OpenDirectoryAsync(root.FullName);
        await browser.OpenDirectoryAsync(firstFolder.FullName);

        await browser.OpenTabAsync();
        var second = browser.ActiveTab;
        Assert.True(browser.IsHome);
        Assert.False(browser.CanGoBack);
        await browser.OpenDirectoryAsync(secondFolder.FullName);
        browser.Report("İkinci sekme");

        browser.SelectTab(first);
        Assert.Equal(firstFolder.FullName, browser.CurrentPath);
        Assert.Equal("Bu klasör boş.", browser.Status);
        await browser.GoBackAsync();
        Assert.Equal(root.FullName, browser.CurrentPath);
        Assert.Equal(2, browser.Entries.Count);
        Assert.True(browser.CanGoForward);

        browser.SelectTab(second);
        Assert.Equal(secondFolder.FullName, browser.CurrentPath);
        Assert.Equal("İkinci sekme", browser.Status);
        Assert.False(browser.CanGoForward);
        await browser.GoBackAsync();
        Assert.True(browser.IsHome);
        await browser.GoForwardAsync();
        Assert.Equal(secondFolder.FullName, browser.CurrentPath);

        browser.SelectTab(first);
        await browser.GoForwardAsync();
        Assert.Equal(firstFolder.FullName, browser.CurrentPath);
    }

    [Fact]
    public async Task OpensFoldersInNewTabsAndCyclesAndClosesTabs()
    {
        var child = root.CreateSubdirectory("Child");
        var browser = new BrowserViewModel(Dispatcher);
        var first = browser.ActiveTab;
        await browser.OpenTabAsync(root.FullName);
        var second = browser.ActiveTab;
        Assert.Equal(root.FullName, second.CurrentPath);
        Assert.False(browser.CanGoBack);
        await browser.OpenTabAsync(child.FullName);
        var third = browser.ActiveTab;

        browser.CycleTab(backwards: false);
        Assert.Same(first, browser.ActiveTab);
        browser.CycleTab(backwards: true);
        Assert.Same(third, browser.ActiveTab);
        browser.CloseTab(second);
        Assert.Same(third, browser.ActiveTab);
        browser.CloseTab(third);
        Assert.Same(first, browser.ActiveTab);
        browser.CloseTab(first);
        Assert.Single(browser.Tabs);
        Assert.NotSame(first, browser.ActiveTab);
        Assert.True(browser.IsHome);
        Assert.False(browser.CanGoBack);
        Assert.False(browser.CanGoForward);
    }

    [Fact]
    public async Task FailedHistoryNavigationAndRefreshKeepHistoryUntilNewVisit()
    {
        var child = root.CreateSubdirectory("Child");
        var other = root.CreateSubdirectory("Other");
        var browser = new BrowserViewModel(Dispatcher);
        await browser.OpenDirectoryAsync(root.FullName);
        await browser.OpenDirectoryAsync(child.FullName);
        await browser.GoBackAsync();
        child.Delete();

        await browser.GoForwardAsync();
        Assert.Equal(root.FullName, browser.CurrentPath);
        Assert.True(browser.CanGoForward);
        Assert.Equal("Klasör bulunamadı.", browser.Status);
        await browser.RefreshAsync();
        Assert.True(browser.CanGoForward);
        await browser.OpenDirectoryAsync(child.FullName);
        Assert.True(browser.CanGoForward);
        await browser.OpenDirectoryAsync(other.FullName);
        Assert.False(browser.CanGoForward);
        browser.ShowHome();
        await browser.GoBackAsync();
        Assert.Equal(other.FullName, browser.CurrentPath);
    }

    [Fact]
    public async Task SettingsRefreshEveryOpenFolderAndPreserveHistoryAndActiveTab()
    {
        var first = root.CreateSubdirectory("First");
        var second = root.CreateSubdirectory("Second");
        await File.WriteAllTextAsync(Path.Combine(first.FullName, "first.txt"), "");
        await File.WriteAllTextAsync(Path.Combine(second.FullName, "second.txt"), "");
        var browser = new BrowserViewModel(Dispatcher);
        await browser.OpenDirectoryAsync(first.FullName);
        var firstTab = browser.ActiveTab;
        await browser.OpenTabAsync(second.FullName);
        var secondTab = browser.ActiveTab;
        await browser.OpenTabAsync();
        var home = browser.ActiveTab;

        await browser.ApplySettingsAsync(new() { Listing = new(ShowExtensions: false) });

        Assert.Same(home, browser.ActiveTab);
        Assert.Equal("first", Assert.Single(firstTab.Entries).DisplayName);
        Assert.Equal("second", Assert.Single(secondTab.Entries).DisplayName);
        Assert.Empty(home.Entries);
        browser.SelectTab(firstTab);
        await browser.GoBackAsync();
        Assert.True(browser.IsHome);
        Assert.True(browser.CanGoForward);
    }

    [Fact]
    public async Task BackgroundNavigationKeepsItsOwnResultAndLastFolderFollowsActiveTab()
    {
        var first = root.CreateSubdirectory("First");
        var second = root.CreateSubdirectory("Second");
        var store = new JsonSettingsService(root.FullName);
        var delayed = new DelayedListingDispatcher(Dispatcher, first.FullName);
        var browser = new BrowserViewModel(delayed, store);
        await browser.ApplySettingsAsync(new() { Startup = StartupLocation.LastFolder });
        var firstTab = browser.ActiveTab;

        var pending = browser.OpenDirectoryAsync(first.FullName);
        Assert.True(firstTab.IsBusy);
        await browser.OpenTabAsync(second.FullName);
        var secondTab = browser.ActiveTab;
        Assert.False(browser.CanApplySettings);
        delayed.Release();
        await pending;

        Assert.Equal(first.FullName, firstTab.CurrentPath);
        Assert.Same(secondTab, browser.ActiveTab);
        Assert.Equal(second.FullName, browser.CurrentPath);
        Assert.Equal(second.FullName, store.Load().LastPath);
        Assert.True(browser.CanApplySettings);
        browser.SelectTab(firstTab);
        Assert.Equal(first.FullName, store.Load().LastPath);
        var restored = new BrowserViewModel(Dispatcher, store);
        await restored.InitializeAsync();
        Assert.Single(restored.Tabs);
        Assert.Equal(first.FullName, restored.CurrentPath);
    }

    [Fact]
    public async Task ClosingLoadingTabDoesNotChangeReplacementTab()
    {
        var child = root.CreateSubdirectory("Child");
        var delayed = new DelayedListingDispatcher(Dispatcher, child.FullName);
        var browser = new BrowserViewModel(delayed);
        var original = browser.ActiveTab;
        var pending = browser.OpenDirectoryAsync(child.FullName);
        browser.CloseTab(original);
        var replacement = browser.ActiveTab;
        delayed.Release();
        await pending;

        Assert.Same(replacement, Assert.Single(browser.Tabs));
        Assert.True(browser.IsHome);
        Assert.Empty(browser.Entries);
        Assert.False(browser.IsBusy);
    }

    [Fact]
    public async Task DefaultPinsLoadFromOldSettingsAndAnEmptyListStaysEmpty()
    {
        var store = new JsonSettingsService(root.FullName);
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "settings.json"), "{\"Startup\":0}");
        var browser = new BrowserViewModel(Dispatcher, store);
        var expected = new[]
        {
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.UserProfile
        }.Select(folder => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify))
            .Where(path => path.Length > 0).Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        Assert.Equal(expected, browser.PinnedFolders.Select(folder => folder.FullPath));

        foreach (var pin in browser.PinnedFolders)
        {
            Assert.True(browser.UnpinFolder(pin.FullPath));
        }
        Assert.Empty(browser.PinnedFolders);
        Assert.Empty(new BrowserViewModel(Dispatcher, store).PinnedFolders);
        Assert.Empty(store.Load().PinnedFolderPaths!);
    }

    [Fact]
    public async Task PinsShareOneOrderAcrossTabsAndSurviveSettingsChangesAndRestart()
    {
        var first = root.CreateSubdirectory("First").FullName;
        var second = root.CreateSubdirectory("Second").FullName;
        var third = root.CreateSubdirectory("Third").FullName;
        var store = new JsonSettingsService(root.FullName);
        store.Save(new() { PinnedFolderPaths = [] });
        var browser = new BrowserViewModel(Dispatcher, store);

        await browser.OpenDirectoryAsync(first);
        Assert.False(browser.IsCurrentFolderPinned);
        Assert.True(browser.PinFolder(first));
        Assert.True(browser.IsCurrentFolderPinned);
        Assert.False(browser.PinFolder(first + Path.DirectorySeparatorChar));
        Assert.True(browser.PinFolder(second));
        Assert.True(browser.PinFolder(third, 1));
        Assert.Equal([first, third, second], browser.PinnedFolders.Select(folder => folder.FullPath));
        Assert.True(browser.MovePinnedFolder(first, 3));
        Assert.True(browser.MovePinnedFolder(first, 0));
        Assert.False(browser.MovePinnedFolder(first, 1));

        await browser.OpenTabAsync(second);
        Assert.True(browser.IsCurrentFolderPinned);
        Assert.True(browser.UnpinFolder(first));
        browser.SelectTab(browser.Tabs[0]);
        Assert.False(browser.IsCurrentFolderPinned);
        Assert.True(browser.PinFolder(first));

        var draft = new SettingsViewModel(browser.Settings);
        draft.Reset();
        await browser.ApplySettingsAsync(draft.Draft with { Startup = StartupLocation.LastFolder });
        await browser.OpenDirectoryAsync(third);
        var restored = new BrowserViewModel(Dispatcher, store);
        await restored.InitializeAsync();
        Assert.Equal([third, second, first], restored.PinnedFolders.Select(folder => folder.FullPath));
        Assert.Equal(["Third", "Second", "First"], restored.PinnedFolders.Select(folder => folder.Name));
        Assert.Equal(third, restored.CurrentPath);
        Assert.True(restored.IsCurrentFolderPinned);
    }

    [Fact]
    public async Task MissingPinsRemainRemovableAndFilesCannotBePinned()
    {
        var child = root.CreateSubdirectory("Child");
        var file = Path.Combine(root.FullName, "file.txt");
        await File.WriteAllTextAsync(file, "");
        var store = new JsonSettingsService(root.FullName);
        store.Save(new() { PinnedFolderPaths = [] });
        var browser = new BrowserViewModel(Dispatcher, store);
        Assert.False(browser.PinFolder(file));
        Assert.False(browser.PinFolder("relative"));
        Assert.False(browser.PinFolder(Path.Combine(root.FullName, "missing")));
        Assert.Empty(browser.PinnedFolders);
        Assert.True(browser.PinFolder(child.FullName));

        child.Delete();
        var restored = new BrowserViewModel(Dispatcher, store);
        Assert.Equal(child.FullName, Assert.Single(restored.PinnedFolders).FullPath);
        await restored.OpenDirectoryAsync(root.FullName);
        await restored.OpenDirectoryAsync(child.FullName);
        Assert.Equal(root.FullName, restored.CurrentPath);
        Assert.Equal("Klasör bulunamadı.", restored.Status);
        Assert.True(restored.UnpinFolder(child.FullName));
        Assert.Empty(store.Load().PinnedFolderPaths!);
    }

    [Fact]
    public void FailedPinChangesPreserveThePreviousList()
    {
        var first = root.CreateSubdirectory("First").FullName;
        var second = root.CreateSubdirectory("Second").FullName;
        var third = root.CreateSubdirectory("Third").FullName;
        var store = new FailingSettingsService(new() { PinnedFolderPaths = [first, second] });
        var browser = new BrowserViewModel(Dispatcher, store);

        Assert.False(browser.PinFolder(third));
        Assert.False(browser.UnpinFolder(first));
        Assert.False(browser.MovePinnedFolder(first, 2));
        Assert.Equal([first, second], browser.PinnedFolders.Select(folder => folder.FullPath));
        Assert.Equal([first, second], browser.Settings.PinnedFolderPaths);
        Assert.Equal("Sabitlenen klasörler kaydedilemedi.", browser.Status);
    }

    private sealed class FailingSettingsService(ExplorerSettings settings) : ISettingsService
    {
        public ExplorerSettings Load() => settings;
        public void Save(ExplorerSettings settings) => throw new IOException();
    }

    private sealed class DelayedListingDispatcher(IRequestDispatcher inner, string path) : IRequestDispatcher
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => release.SetResult();

        public Task DispatchAsync(IRequest request) => inner.DispatchAsync(request);

        public async Task<TResponse> DispatchAsync<TResponse>(IRequest<TResponse> request)
        {
            if (request is ListDirectoryRequest listing && listing.Path == path)
            {
                await release.Task;
            }
            return await inner.DispatchAsync(request);
        }
    }
}
