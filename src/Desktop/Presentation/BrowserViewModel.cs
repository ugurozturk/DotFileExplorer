using System.Collections.ObjectModel;
using System.ComponentModel;
using DotFileExplorer.Core.Browsing;
using UO.Mediator.Dispatching;

namespace DotFileExplorer.Presentation;

public sealed class BrowserViewModel : INotifyPropertyChanged
{
    private readonly FileOperationHistory history = new();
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
    public bool IsBusy => IsApplyingSettings || IsTransferring || ActiveTab.IsBusy;
    public bool IsApplyingSettings { get; private set; }
    public bool IsTransferring { get; private set; }
    public bool CanChangeTabs => !IsApplyingSettings && !IsTransferring;
    public bool CanApplySettings => !IsApplyingSettings && !IsTransferring && tabs.All(tab => !tab.IsBusy);
    public bool CanGoUp => !IsBusy && !IsHome && Directory.GetParent(CurrentPath) is not null;
    public bool CanGoBack => !IsBusy && ActiveTab.HasBackHistory;
    public bool CanGoForward => !IsBusy && ActiveTab.HasForwardHistory;

    public ExplorerSettings Settings { get; private set; }
    public IReadOnlyList<PinnedFolder> PinnedFolders { get; private set; }
    public bool HasPinnedFolders => PinnedFolders.Count > 0;
    public bool IsCurrentFolderPinned => !IsHome && IsFolderPinned(CurrentPath);
    public bool CanPinCurrentFolder => !IsHome && !IsBusy;
    public string PinCurrentFolderText => IsCurrentFolderPinned ? Strings.Unpin : Strings.Pin;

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
            Report(Strings.PinAccessible);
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
            Report(Strings.PinSaveFailed);
            return false;
        }
        Settings = settings;
        PinnedFolders = folders.AsReadOnly();
        NotifyStateChanged();
        return true;
    }

    public IReadOnlyList<DriveEntry> Drives { get; private set; } = [];
    private bool refreshingDrives;

    internal async Task RefreshDrivesAsync(Func<IReadOnlyList<DriveEntry>> listDrives)
    {
        if (refreshingDrives)
        {
            return;
        }

        refreshingDrives = true;
        try
        {
            var drives = await Task.Run(listDrives);
            if (!Drives.SequenceEqual(drives))
            {
                Drives = drives;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Drives)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the last snapshot until the next poll succeeds.
        }
        finally
        {
            refreshingDrives = false;
        }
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
        if (IsApplyingSettings || IsTransferring || ActiveTab == tab || !tabs.Contains(tab))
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
        if (IsApplyingSettings || IsTransferring)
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
        if (IsApplyingSettings || IsTransferring || !tabs.Contains(tab))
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

    internal IRequestDispatcher ArchiveDispatcher => dispatcher;

    internal async Task ArchiveCompletedAsync(string path)
    {
        history.InvalidateRedo();
        await RefreshTransferLocationsAsync([path], null);
        NotifyStateChanged();
    }

    public Task RefreshAsync() => IsHome || IsBusy ? Task.CompletedTask : NavigateAsync(ActiveTab, CurrentPath);

    public async Task ApplySettingsAsync(ExplorerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!CanApplySettings)
        {
            throw new InvalidOperationException(Strings.Busy);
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
            history.InvalidateRedo();
            await ReadLocationAsync(tab, tab.CurrentPath, NavigationKind.Visit);
            return path;
        }
        finally
        {
            tab.IsBusy = false;
            NotifyStateChanged(tab);
        }
    }

    public bool CanUndo => CanApplySettings && history.CanUndo;
    public bool CanRedo => CanApplySettings && history.CanRedo;
    public string UndoLabel => HistoryLabel(false);
    public string RedoLabel => HistoryLabel(true);

    private string HistoryLabel(bool repeat)
    {
        return history.LastOperation(repeat) switch
        {
            EntryTransferOperation.Copy => repeat ? Strings.RedoCopy : Strings.UndoCopy,
            EntryTransferOperation.Move => repeat ? Strings.RedoMove : Strings.UndoMove,
            _ => repeat ? Strings.Redo : Strings.Undo
        };
    }

    public Task UndoAsync() => ReplayAsync(false);
    public Task RedoAsync() => ReplayAsync(true);

    private async Task ReplayAsync(bool repeat)
    {
        if (!(repeat ? CanRedo : CanUndo)) return;
        var paths = history.AffectedPaths(repeat);
        IsTransferring = true;
        try
        {
            Report(repeat ? Strings.Redoing : Strings.Undoing);
            var (completed, error) = await history.ReplayAsync(repeat, dispatcher, Settings.VerifyTransferHash, RelocateFolder);
            if (!repeat)
            {
                foreach (var entry in completed.Where(e => e.IsDirectory && e.Operation == EntryTransferOperation.Copy))
                {
                    foreach (var tab in tabs.Where(t => !t.IsHome && TransferPaths.Contains(entry.Destination, t.CurrentPath)))
                    {
                        tab.Navigate(Path.GetDirectoryName(entry.Destination), NavigationKind.Visit);
                    }
                }
            }
            await RefreshTransferLocationsAsync(paths, null);
            var summary = repeat
                ? TextFormat.Count(Strings.RedoneOne, Strings.Redone, completed.Count)
                : TextFormat.Count(Strings.UndoneOne, Strings.Undone, completed.Count);
            Report(error is null ? summary : TextFormat.Format(Strings.Stopped, summary, error));
        }
        finally
        {
            IsTransferring = false;
            NotifyStateChanged();
        }
    }

    public async Task<IReadOnlyList<string>> TransferAsync(IReadOnlyList<string> sources, string destination, EntryTransferOperation operation,
        Func<EntryTransferResult, Task<EntryConflictResolution>> resolveConflict,
        Func<string, Task>? warnVerificationFailure = null)
    {
        if (!CanApplySettings || sources.Count == 0)
        {
            return [];
        }
        var uniqueSources = sources.Distinct(StringComparer.Ordinal).ToArray();
        var origin = ActiveTab;
        IsTransferring = true;
        var batch = new List<TransferReceipt>();
        var overwritten = new List<string>();
        var completed = new List<string>();
        var skipped = 0;
        var errors = new List<string>();
        try
        {
            foreach (var source in uniqueSources)
            {
                var action = operation == EntryTransferOperation.Copy ? Strings.Copying : Strings.Moving;
                if (Settings.VerifyTransferHash)
                {
                    action += Strings.Verifying;
                }
                Report(origin, $"{action}… {completed.Count + skipped + errors.Count + 1}/{uniqueSources.Length}");
                try
                {
                    var request = new TransferEntryRequest(source, destination, operation)
                    {
                        RecordHistory = true,
                        VerifyTransferHash = Settings.VerifyTransferHash
                    };
                    var result = await dispatcher.DispatchAsync(request);
                    if (result.Status == EntryTransferStatus.Conflict)
                    {
                        var resolution = await resolveConflict(result);
                        if (resolution == EntryConflictResolution.Cancel)
                        {
                            break;
                        }
                        result = await dispatcher.DispatchAsync(request with { Resolution = resolution });
                    }
                    if (result.Status == EntryTransferStatus.Completed)
                    {
                        completed.Add(source);
                        if (result.Replaced)
                        {
                            overwritten.Add(result.DestinationPath);
                            batch.RemoveAll(item => TransferPaths.Same(item.Destination, result.DestinationPath));
                        }
                        if (result.Receipt != null) batch.Add(result.Receipt);
                        if (operation == EntryTransferOperation.Move && result.IsDirectory)
                        {
                            RelocateFolder(source, result.DestinationPath);
                        }
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch (TransferVerificationException ex)
                {
                    errors.Add($"{Path.GetFileName(source)}: {ex.Message}");
                    if (warnVerificationFailure is not null)
                    {
                        await warnVerificationFailure(ex.Message);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    errors.Add($"{Path.GetFileName(source)}: {ex.Message}");
                }
            }
            if (completed.Count > 0) history.Record(batch, overwritten);
            await RefreshTransferLocationsAsync(uniqueSources, destination);
            var summary = operation == EntryTransferOperation.Copy
                ? TextFormat.Count(Strings.CopiedOne, Strings.Copied, completed.Count)
                : TextFormat.Count(Strings.MovedOne, Strings.Moved, completed.Count);
            if (completed.Count > batch.Count) summary += TextFormat.Count(Strings.CannotUndoOne, Strings.CannotUndo, completed.Count - batch.Count);
            if (skipped > 0)
            {
                summary += TextFormat.Count(Strings.SkippedCountOne, Strings.SkippedCount, skipped);
            }
            if (errors.Count > 0)
            {
                summary += TextFormat.Count(Strings.ErrorsOne, Strings.Errors, errors.Count) + " " + string.Join(" | ", errors);
            }
            if (completed.Count + skipped + errors.Count < uniqueSources.Length)
            {
                summary += Strings.TransferCancelled;
            }
            Report(origin, summary);
            return completed;
        }
        finally
        {
            IsTransferring = false;
            NotifyStateChanged();
        }
    }

    public async Task<RenameResult> RenameAsync(RenameEntriesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CanApplySettings || IsHome || !TransferPaths.Same(CurrentPath, request.Parent))
        {
            return new([], Strings.FolderBusy);
        }
        IsTransferring = true;
        NotifyStateChanged();
        try
        {
            var result = await dispatcher.DispatchAsync(request);
            if (result.Changes.Count > 0) history.InvalidateRedo();
            var folders = result.Changes.Where(x => x.IsDirectory)
                .Select(x => (Source: Path.Combine(request.Parent, x.Name), Destination: Path.Combine(request.Parent, x.Target)))
                .ToArray();
            if (folders.Length > 0)
            {
                RelocateFolders(folders);
            }
            await RefreshTransferLocationsAsync(folders.Select(x => x.Destination).ToArray(), request.Parent);
            Report(result.Error ?? TextFormat.Count(Strings.RenamedOne, Strings.Renamed, result.Changes.Count));
            return result;
        }
        finally
        {
            IsTransferring = false;
            NotifyStateChanged();
        }
    }

    private void RelocateFolder(string source, string destination) => RelocateFolders([(source, destination)]);

    private void RelocateFolders((string Source, string Destination)[] folders)
    {
        string Relocate(string path)
        {
            foreach (var (source, destination) in folders)
            {
                if (TransferPaths.Contains(source, path))
                {
                    return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetRelativePath(source, path), destination));
                }
            }
            return path;
        }
        foreach (var tab in tabs)
        {
            tab.Relocate(Relocate);
        }
        var paths = PinnedFolders.Select(folder => Relocate(folder.FullPath)).Distinct(PinnedFolder.PathComparer).ToArray();
        if (!paths.SequenceEqual(PinnedFolders.Select(folder => folder.FullPath)))
        {
            SavePinnedFolders(paths.Select(path => new PinnedFolder(path)).ToList());
        }
    }

    public async Task RefreshAfterExternalDragAsync(IReadOnlyList<string> sources)
    {
        if (!CanApplySettings)
        {
            return;
        }
        IsTransferring = true;
        NotifyStateChanged();
        try
        {
            await RefreshTransferLocationsAsync(sources, null);
        }
        finally
        {
            IsTransferring = false;
            NotifyStateChanged();
        }
    }

    private async Task RefreshTransferLocationsAsync(IReadOnlyList<string> sources, string? destination)
    {
        foreach (var tab in tabs)
        {
            if (tab.IsHome)
            {
                continue;
            }
            var path = tab.CurrentPath;
            if (destination is not null && TransferPaths.Contains(destination, path) ||
                sources.Any(source => TransferPaths.Same(Path.GetDirectoryName(source) ?? string.Empty, path) ||
                    TransferPaths.Contains(source, path)))
            {
                await ReadLocationAsync(tab, path, NavigationKind.Visit);
                if (!Directory.Exists(path))
                {
                    tab.Entries = [];
                    tab.NotifyStateChanged();
                }
            }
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

        tab.Status = Strings.Reading;
        NotifyStateChanged(tab);
        try
        {
            var entries = await dispatcher.DispatchAsync(new ListDirectoryRequest(path, Settings.Listing));
            tab.Navigate(path, kind);
            tab.Entries = entries;
            tab.Status = entries.Count == 0 ? Strings.EmptyFolder : TextFormat.Count(Strings.ItemsOne, Strings.Items, entries.Count);
            RememberLastFolder(tab);
        }
        catch (ArgumentException)
        {
            tab.Status = Strings.InvalidFolderPath;
        }
        catch (UnauthorizedAccessException)
        {
            tab.Status = Strings.AccessDenied;
        }
        catch (DirectoryNotFoundException)
        {
            tab.Status = Strings.FolderMissing;
        }
        catch (IOException)
        {
            tab.Status = Strings.ReadFailed;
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
            tab.Status = Strings.LastFolderFailed;
        }
    }

    private void NotifyStateChanged(BrowserTab? tab = null)
    {
        tab?.NotifyStateChanged();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
