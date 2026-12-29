using DotFileExplorer.Core.Archives;
using Avalonia;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Presentation;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var driveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        driveTimer.Tick += async (_, _) => await Browser.RefreshDrivesAsync(DriveCatalog.List);
        Opened += async (_, _) =>
        {
            driveTimer.Start();
            await Task.WhenAll(Browser.InitializeAsync(), Browser.RefreshDrivesAsync(DriveCatalog.List));
        };
        Closed += (_, _) => driveTimer.Stop();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        TabList.AddHandler(PointerPressedEvent, OnTabPointerPressed, RoutingStrategies.Tunnel);
        InitializePinnedFolderDrag();
        InitializeEntryDrag();
        InitializeClipboard();
    }

    private BrowserViewModel Browser => (BrowserViewModel)DataContext!;

    internal void ShowUpdateNotice(string message, bool available)
    {
        UpdateNoticeText.Text = message;
        UpdateNoticeButton.IsVisible = available;
        UpdateNotice.IsVisible = true;
    }

    internal void ClearAvailableUpdateNotice()
    {
        if (UpdateNoticeButton.IsVisible)
        {
            UpdateNotice.IsVisible = false;
        }
    }

    private async void OnShowUpdate(object? sender, RoutedEventArgs args)
    {
        if (Application.Current is App app)
        {
            await app.ShowUpdatesAsync(this);
        }
    }

    private async void OnNewTab(object? sender, RoutedEventArgs args) => await Browser.OpenTabAsync();

    private void OnNextTab(object? sender, EventArgs args) => Browser.CycleTab(backwards: false);

    private void OnPreviousTab(object? sender, EventArgs args) => Browser.CycleTab(backwards: true);

    private void OnTabSelected(object? sender, SelectionChangedEventArgs args)
    {
        if (sender is ListBox { SelectedItem: BrowserTab tab } && DataContext is BrowserViewModel browser)
        {
            browser.SelectTab(tab);
        }
    }

    private void OnCloseTab(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: BrowserTab tab })
        {
            args.Handled = true;
            Browser.CloseTab(tab);
        }
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(TabList).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed &&
            (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is BrowserTab tab)
        {
            args.Handled = true;
            Browser.CloseTab(tab);
        }
    }

    private void OnHomeClick(object? sender, RoutedEventArgs args) => Browser.ShowHome();

    private async void OnDriveClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: DriveEntry drive })
        {
            await Browser.OpenDirectoryAsync(drive.FullPath);
        }
    }

    private async void OnGoUp(object? sender, RoutedEventArgs args) => await Browser.GoUpAsync();

    private async void OnGoBack(object? sender, RoutedEventArgs args) => await Browser.GoBackAsync();

    private async void OnGoForward(object? sender, RoutedEventArgs args) => await Browser.GoForwardAsync();

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (sender is Grid { DataContext: DirectoryEntry entry } && CanOpenEntry(entry))
        {
            args.Handled = true;
            await OpenEntryAsync(entry);
        }
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F2 && args.KeyModifiers == KeyModifiers.None)
        {
            args.Handled = true;
            await ShowRenameAsync();
            return;
        }
        if (args.Key == Key.Enter && sender is ListBox { SelectedItem: DirectoryEntry entry } && CanOpenEntry(entry))
        {
            args.Handled = true;
            await OpenEntryAsync(entry);
        }
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }
        if ((e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is null &&
            TryHandleFileKey(e))
        {
            return;
        }
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var navigation = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Alt;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.Escape, KeyModifiers.None) when activeFolderDrag is not null:
                e.Handled = true;
                EndFolderDrag();
                break;
            case (Key.Escape, KeyModifiers.None) when pendingEntryDrag is not null || activeEntryDrag is not null:
                e.Handled = true;
                EndEntryDrag();
                break;
            case (Key.F, var modifiers) when modifiers == command:
                e.Handled = true;
                await SearchAsync();
                break;
            case (Key.T, var modifiers) when modifiers == command:
                e.Handled = true;
                await Browser.OpenTabAsync();
                break;
            case (Key.W, var modifiers) when modifiers == command:
                e.Handled = true;
                Browser.CloseTab(Browser.ActiveTab);
                break;
            case (Key.Tab, KeyModifiers.Control):
            case (Key.Tab, KeyModifiers.Control | KeyModifiers.Shift):
                e.Handled = true;
                Browser.CycleTab(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case (Key.Left, var modifiers) when modifiers == navigation:
                e.Handled = true;
                await Browser.GoBackAsync();
                break;
            case (Key.Right, var modifiers) when modifiers == navigation:
                e.Handled = true;
                await Browser.GoForwardAsync();
                break;
            case (Key.F5, KeyModifiers.None):
                e.Handled = true;
                await Browser.RefreshAsync();
                break;
        }
    }

    private async void OnSearch(object? sender, RoutedEventArgs args) => await SearchAsync();

    private async Task SearchAsync()
    {
        if (!Browser.CanApplySettings) return;
        var panel = new SearchWindow(Browser.Settings);
        if (await panel.ShowDialog<DirectoryEntry?>(this) is not { } hit)
        {
            if (panel.OpenSettings) await new SettingsWindow(Browser).ShowDialog(this);
            return;
        }
        await Browser.OpenDirectoryAsync(hit.IsDirectory ? hit.FullPath : Path.GetDirectoryName(hit.FullPath)!);
        if (!hit.IsDirectory && Browser.Entries.FirstOrDefault(e => e.FullPath == hit.FullPath) is { } entry)
        {
            EntryList.SelectedItem = entry;
            EntryList.ScrollIntoView(entry);
            EntryList.Focus();
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs args) =>
        await new SettingsWindow(Browser).ShowDialog(this);

    private void OnContextRequested(object? sender, ContextRequestedEventArgs args)
    {
        if (Browser.IsHome || Browser.IsBusy)
        {
            return;
        }
        args.Handled = true;
        var tab = Browser.ActiveTab;
        var parent = tab.CurrentPath;
        var entry = args.TryGetPosition(EntryList, out _)
            ? (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as DirectoryEntry
            : EntryList.SelectedItem as DirectoryEntry;
        if (entry is null || EntryList.SelectedItems?.Contains(entry) != true)
        {
            EntryList.SelectedItem = entry;
        }

        var refresh = new MenuItem { Header = Strings.Refresh, InputGesture = new KeyGesture(Key.F5) };
        refresh.Click += async (_, _) =>
        {
            if (Browser.ActiveTab == tab && Browser.CurrentPath == parent)
            {
                await Browser.RefreshAsync();
            }
        };
        var folder = new MenuItem { Header = Strings.Folder };
        var file = new MenuItem { Header = Strings.TextFile };
        folder.Click += async (_, _) => await ShowCreateDialogAsync(true, tab, parent);
        file.Click += async (_, _) => await ShowCreateDialogAsync(false, tab, parent);
        var menu = new ContextMenu
        {
            Items = { refresh, new Separator(), new MenuItem { Header = Strings.New, Items = { folder, file } } }
        };
        if (entry is { IsDirectory: true })
        {
            var openTab = new MenuItem { Header = Strings.OpenTab };
            openTab.Click += async (_, _) => await Browser.OpenTabAsync(entry.FullPath);
            menu.Items.Insert(0, new Separator());
            menu.Items.Insert(0, CreatePinMenuItem(entry.FullPath));
            menu.Items.Insert(0, openTab);
        }
        if (entry != null)
        {
            var copy = new MenuItem { Header = Strings.CopyPath };
            copy.Click += async (_, _) =>
            {
                try
                {
                    if (Clipboard == null)
                    {
                        Browser.Report(tab, Strings.ClipboardUnavailable);
                        return;
                    }
                    await Clipboard.SetTextAsync(entry.FullPath);
                    SetCut(null);
                    Browser.Report(tab, Strings.PathCopied);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                    or System.Runtime.InteropServices.ExternalException or NotSupportedException)
                {
                    Browser.Report(tab, Strings.PathCopyFailed);
                }
            };
            menu.Items.Add(new Separator());
            var rename = new MenuItem { Header = Strings.Rename, InputGesture = new KeyGesture(Key.F2) };
            rename.Click += async (_, _) =>
            {
                if (Browser.ActiveTab == tab && Browser.CurrentPath == parent)
                {
                    await ShowRenameAsync();
                }
            };
            menu.Items.Add(rename);
            menu.Items.Add(copy);
        }
        if (entry is not null)
        {
            var selection = EntryList.SelectedItems?.OfType<DirectoryEntry>().ToArray() ?? [];
            if (selection.Length == 1 && !entry.IsDirectory && ArchiveFormats.CanOpen(entry.FullPath))
            {
                var open = new MenuItem { Header = Strings.ArchiveOpen };
                open.Click += async (_, _) => await OpenEntryAsync(entry);
                var extract = new MenuItem { Header = Strings.ArchiveExtract };
                extract.Click += async (_, _) => await ShowArchiveAsync(selection, ArchiveAction.Extract);
                menu.Items.Insert(0, open);
                menu.Items.Insert(1, extract);
            }
            var create = new MenuItem { Header = Strings.ArchiveCreate };
            create.Click += async (_, _) => await ShowArchiveAsync(selection, ArchiveAction.Create);
            menu.Items.Add(create);
        }
        AddFileCommands(menu, tab, parent, entry != null);
        menu.Open(EntryList);
    }

    private static bool CanOpenEntry(DirectoryEntry entry) =>
        entry.IsDirectory || ArchiveFormats.CanOpen(entry.FullPath);

    private Task OpenEntryAsync(DirectoryEntry entry) => entry.IsDirectory
        ? Browser.OpenDirectoryAsync(entry.FullPath)
        : ShowArchiveAsync([entry], ArchiveAction.Browse);

    private async Task ShowArchiveAsync(DirectoryEntry[] selection, ArchiveAction action)
    {
        if (!Browser.CanApplySettings || selection.Length == 0) return;
        var dialog = new ArchiveWindow(Browser.ArchiveDispatcher, selection, action);
        if (await dialog.ShowDialog<string?>(this) is { } path)
            await Browser.ArchiveCompletedAsync(path);
    }

    private async Task ShowRenameAsync()
    {
        if (Browser.IsHome || !Browser.CanApplySettings || EntryList.SelectedItems is not { Count: > 0 } selection)
        {
            return;
        }
        var selected = selection.OfType<DirectoryEntry>().ToHashSet();
        var entries = Browser.Entries.Where(selected.Contains).ToArray();
        if (entries.Length == 0)
        {
            return;
        }
        var dialog = new RenameWindow(Browser, entries);
        await dialog.ShowDialog(this);
        if (dialog.Changes.Count > 0)
        {
            var names = dialog.Changes.Select(x => x.Target).ToHashSet(StringComparer.Ordinal);
            EntryList.SelectedItems?.Clear();
            foreach (var entry in Browser.Entries.Where(x => names.Contains(x.Name)))
            {
                EntryList.SelectedItems?.Add(entry);
            }
            EntryList.Focus();
        }
    }

    private async Task ShowCreateDialogAsync(bool folder, BrowserTab tab, string parent)
    {
        if (Browser.IsBusy || Browser.ActiveTab != tab || Browser.CurrentPath != parent)
        {
            return;
        }
        var name = await Task.Run(() => EntryNames.Suggest(parent, folder));
        if (Browser.IsBusy || Browser.ActiveTab != tab || Browser.CurrentPath != parent || !IsVisible)
        {
            return;
        }
        var input = new TextBox { Text = name };
        var error = new TextBlock { Foreground = Avalonia.Media.Brushes.LightSalmon, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var cancel = new Button { Content = Strings.Cancel, IsCancel = true };
        var create = new Button { Content = Strings.Create, IsDefault = true, Classes = { "accent" } };
        var dialog = new Window
        {
            Title = folder ? Strings.NewFolder : Strings.NewTextFile,
            Width = 390, SizeToContent = SizeToContent.Height, CanResize = false,
            RequestedThemeVariant = ActualThemeVariant, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = folder ? Strings.FolderName : Strings.TextFileName }, input, error,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, create }
                    }
                }
            }
        };
        dialog.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectionStart = 0;
            input.SelectionEnd = folder ? name.Length : name.Length - 4;
        };
        cancel.Click += (_, _) => dialog.Close();
        create.Click += async (_, _) =>
        {
            if (Browser.ActiveTab != tab || Browser.CurrentPath != parent || Browser.IsBusy)
            {
                dialog.Close();
                return;
            }
            try
            {
                dialog.IsEnabled = false;
                var path = await Browser.CreateAsync(input.Text ?? "", folder);
                dialog.Close(path);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                dialog.IsEnabled = true;
                error.Text = ex switch
                {
                    ArgumentException => Strings.ValidName,
                    UnauthorizedAccessException => Strings.WriteDenied,
                    DirectoryNotFoundException => Strings.FolderGone,
                    _ => Strings.CreationFailed
                };
                input.Focus();
            }
        };
        if (await dialog.ShowDialog<string?>(this) is { } path && Browser.ActiveTab == tab &&
            Browser.CurrentPath == parent &&
            Browser.Entries.FirstOrDefault(e => e.FullPath == path) is { } entry)
        {
            EntryList.SelectedItem = entry;
            EntryList.ScrollIntoView(entry);
            EntryList.Focus();
        }
    }
}
