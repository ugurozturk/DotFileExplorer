using System.Collections.ObjectModel;
using System.ComponentModel;
using DotFileExplorer.Core.Browsing;
using UO.Mediator.Dispatching;

namespace DotFileExplorer.Presentation;

public sealed class BrowserViewModel : INotifyPropertyChanged
{
    private readonly IRequestDispatcher dispatcher;
    private readonly ISettingsService? store;
    private readonly ObservableCollection<BrowserTab> tabs;

    public BrowserViewModel(IRequestDispatcher dispatcher, ISettingsService? store = null)
    {
        this.dispatcher = dispatcher;
        this.store = store;
        Settings = store?.Load() ?? new();
        PinnedFolders = PinnedFolder.Load(Settings.PinnedFolderPaths);
        ActiveTab = new BrowserTab();
        tabs = [ActiveTab];
        Tabs = new ReadOnlyObservableCollection<BrowserTab>(tabs);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ReadOnlyObservableCollection<BrowserTab> Tabs { get; }
    public BrowserTab ActiveTab { get; private set; }
    public string CurrentPath => ActiveTab.CurrentPath;
    public bool IsHome => ActiveTab.IsHome;
    public string Location => ActiveTab.Location;
    public string FolderName => ActiveTab.FolderName;
    public IReadOnlyList<DirectoryEntry> Entries => ActiveTab.Entries;
    public string Status => ActiveTab.Status;
    public bool IsBusy => IsApplyingSettings || ActiveTab.IsBusy;
    public bool IsApplyingSettings { get; private set; }
    public bool CanApplySettings => !IsApplyingSettings && tabs.All(tab => !tab.IsBusy);
    public bool CanGoUp => !IsBusy && !IsHome && Directory.GetParent(CurrentPath) is not null;
    public bool CanGoBack => !IsBusy && ActiveTab.HasBackHistory;
    public bool CanGoForward => !IsBusy && ActiveTab.HasForwardHistory;

    public ExplorerSettings Settings { get; private set; }
    public IReadOnlyList<PinnedFolder> PinnedFolders { get; private set; }
    public bool HasPinnedFolders => PinnedFolders.Count > 0;
    public bool IsCurrentFolderPinned => !IsHome && IsFolderPinned(CurrentPath);
    public bool CanPinCurrentFolder => !IsHome && !IsBusy;
    public string PinCurrentFolderText => IsCurrentFolderPinned ? "Sabitlemeyi kaldır" : "Sabitle";

    public bool IsFolderPinned(string path) => FindPin(path) >= 0;

    public bool PinFolder(string path, int? insertionIndex = null)
    {
        if (IsBusy)
        {
            return false;
        }
        var normalized = PinnedFolder.NormalizePath(path);
        if (normalized is null || !Directory.Exists(normalized))
        {
            Report("Sabitlemek için erişilebilir bir klasör seçin.");
            return false;
        }
        if (IsFolderPinned(normalized))
        {
            return false;
        }
        var folders = PinnedFolders.ToList();
        folders.Insert(Math.Clamp(insertionIndex ?? folders.Count, 0, folders.Count), new PinnedFolder(normalized));
        return SavePinnedFolders(folders);
    }

    public bool UnpinFolder(string path)
    {
        var index = FindPin(path);
        if (IsBusy || index < 0)
        {
            return false;
        }
        var folders = PinnedFolders.ToList();
        folders.RemoveAt(index);
        return SavePinnedFolders(folders);
    }

    // The insertion index identifies a gap in the list before the dragged item is removed.
    public bool MovePinnedFolder(string path, int insertionIndex)
    {
        var index = FindPin(path);
        if (IsBusy || index < 0)
        {
            return false;
        }
        insertionIndex = Math.Clamp(insertionIndex, 0, PinnedFolders.Count);
        if (insertionIndex == index || insertionIndex == index + 1)
        {
            return false;
        }
        var folders = PinnedFolders.ToList();
        var folder = folders[index];
        folders.RemoveAt(index);
        folders.Insert(insertionIndex > index ? insertionIndex - 1 : insertionIndex, folder);
        return SavePinnedFolders(folders);
    }

    private int FindPin(string path)
    {
        var normalized = PinnedFolder.NormalizePath(path);
        for (var i = 0; i < PinnedFolders.Count; i++)
        {
            if (PinnedFolder.PathComparer.Equals(PinnedFolders[i].FullPath, normalized))
            {
                return i;
            }
        }
        return -1;
    }

    private bool SavePinnedFolders(List<PinnedFolder> folders)
    {
        var settings = Settings with { PinnedFolderPaths = Array.AsReadOnly(folders.Select(folder => folder.FullPath).ToArray()) };
        try
        {
            store?.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Sabitlenen klasörler kaydedilemedi.");
            return false;
        }
        Settings = settings;
        PinnedFolders = folders.AsReadOnly();
        NotifyStateChanged();
        return true;
    }

    public async Task InitializeAsync()
    {
        if (Settings.ResolvePath() is { Length: > 0 } path && Path.IsPathFullyQualified(path))
        {
            await NavigateAsync(ActiveTab, path, NavigationKind.Initial);
        }
    }

    public void SelectTab(BrowserTab tab)
    {
        if (IsApplyingSettings || ActiveTab == tab || !tabs.Contains(tab))
        {
            return;
        }
        ActiveTab = tab;
        RememberLastFolder(tab);
        NotifyStateChanged(tab);
    }

    public void CycleTab(bool backwards)
    {
        var index = tabs.IndexOf(ActiveTab);
        SelectTab(tabs[(index + (backwards ? tabs.Count - 1 : 1)) % tabs.Count]);
    }

    public async Task OpenTabAsync(string? path = null)
    {
        if (IsApplyingSettings)
        {
            return;
        }
        var tab = new BrowserTab();
        tabs.Add(tab);
        SelectTab(tab);
        if (path is not null)
        {
            await NavigateAsync(tab, path, NavigationKind.Initial);
        }
    }

    public void CloseTab(BrowserTab tab)
    {
        if (IsApplyingSettings || !tabs.Contains(tab))
        {
            return;
        }
        if (tabs.Count == 1)
        {
            tabs.Add(new BrowserTab());
        }
        if (ActiveTab == tab)
        {
            var index = tabs.IndexOf(tab);
            SelectTab(tabs[index < tabs.Count - 1 ? index + 1 : index - 1]);
        }
        tabs.Remove(tab);
        NotifyStateChanged();
    }

    public Task RefreshAsync() => IsHome || IsBusy ? Task.CompletedTask : NavigateAsync(ActiveTab, CurrentPath);

    public async Task ApplySettingsAsync(ExplorerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!CanApplySettings)
        {
            throw new InvalidOperationException("Klasör işlemleri devam ediyor.");
        }
        settings = settings with { PinnedFolderPaths = Settings.PinnedFolderPaths };
        if (settings.Startup == StartupLocation.LastFolder && !IsHome)
        {
            settings = settings with { LastPath = CurrentPath };
        }
        store?.Save(settings);
        Settings = settings;
        IsApplyingSettings = true;
        NotifyStateChanged();
        try
        {
            foreach (var tab in tabs)
            {
                if (!tab.IsHome)
                {
                    await NavigateAsync(tab, tab.CurrentPath);
                }
            }
        }
        finally
        {
            IsApplyingSettings = false;
            NotifyStateChanged();
        }
    }

    public void Report(string message) => Report(ActiveTab, message);

    internal void Report(BrowserTab tab, string message)
    {
        tab.Status = message;
        NotifyStateChanged(tab);
    }

    public async Task<string?> CreateAsync(string name, bool folder)
    {
        if (IsHome || IsBusy)
        {
            return null;
        }
        var tab = ActiveTab;
        tab.IsBusy = true;
        NotifyStateChanged(tab);
        try
        {
            var path = folder
                ? await dispatcher.DispatchAsync(new CreateDirectoryRequest(tab.CurrentPath, name))
                : await dispatcher.DispatchAsync(new CreateTextFileRequest(tab.CurrentPath, name));
            await ReadLocationAsync(tab, tab.CurrentPath, NavigationKind.Visit);
            return path;
        }
        finally
        {
            tab.IsBusy = false;
            NotifyStateChanged(tab);
        }
    }

    public void ShowHome()
    {
        if (IsBusy)
        {
            return;
        }
        var tab = ActiveTab;
        tab.Navigate(null, NavigationKind.Visit);
        tab.Entries = [];
        tab.Status = string.Empty;
        NotifyStateChanged(tab);
    }

    public Task GoUpAsync() => CanGoUp
        ? OpenDirectoryAsync(Directory.GetParent(CurrentPath)!.FullName)
        : Task.CompletedTask;

    public Task GoBackAsync() => CanGoBack
        ? NavigateAsync(ActiveTab, ActiveTab.BackPath, NavigationKind.Back)
        : Task.CompletedTask;

    public Task GoForwardAsync() => CanGoForward
        ? NavigateAsync(ActiveTab, ActiveTab.ForwardPath, NavigationKind.Forward)
        : Task.CompletedTask;

    public Task OpenDirectoryAsync(string path) => IsBusy
        ? Task.CompletedTask
        : NavigateAsync(ActiveTab, path);

    private async Task NavigateAsync(BrowserTab tab, string? path, NavigationKind kind = NavigationKind.Visit)
    {
        if (tab.IsBusy)
        {
            return;
        }
        tab.IsBusy = true;
        NotifyStateChanged(tab);
        try
        {
            await ReadLocationAsync(tab, path, kind);
        }
        finally
        {
            tab.IsBusy = false;
            NotifyStateChanged(tab);
        }
    }

    private async Task ReadLocationAsync(BrowserTab tab, string? path, NavigationKind kind)
    {
        if (path is null)
        {
            tab.Navigate(null, kind);
            tab.Entries = [];
            tab.Status = string.Empty;
            return;
        }

        tab.Status = "Klasör okunuyor…";
        NotifyStateChanged(tab);
        try
        {
            var entries = await dispatcher.DispatchAsync(new ListDirectoryRequest(path, Settings.Listing));
            tab.Navigate(path, kind);
            tab.Entries = entries;
            tab.Status = entries.Count == 0 ? "Bu klasör boş." : $"{entries.Count} öğe";
            RememberLastFolder(tab);
        }
        catch (ArgumentException)
        {
            tab.Status = "Klasör yolu geçersiz.";
        }
        catch (UnauthorizedAccessException)
        {
            tab.Status = "Klasöre erişim izni yok.";
        }
        catch (DirectoryNotFoundException)
        {
            tab.Status = "Klasör bulunamadı.";
        }
        catch (IOException)
        {
            tab.Status = "Klasör okunamadı.";
        }
    }

    private void RememberLastFolder(BrowserTab tab)
    {
        if (tab != ActiveTab || tab.IsHome || Settings.Startup != StartupLocation.LastFolder ||
            Settings.LastPath == tab.CurrentPath)
        {
            return;
        }
        Settings = Settings with { LastPath = tab.CurrentPath };
        try
        {
            store?.Save(Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            tab.Status = "Son klasör kaydedilemedi.";
        }
    }

    private void NotifyStateChanged(BrowserTab? tab = null)
    {
        tab?.NotifyStateChanged();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
