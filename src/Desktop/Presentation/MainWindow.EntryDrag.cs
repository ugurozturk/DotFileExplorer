using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Presentation;

public sealed partial class MainWindow
{
    private sealed record EntryDrag(IPointer Pointer, Point Start, DirectoryEntry Entry,
        DirectoryEntry[] Selection);
    private sealed record ActiveEntryDrag(IPointer Pointer, DirectoryEntry[] Selection, string[] Paths);
    private sealed record EntryDropTarget(Control Control, string? Directory, int PinInsertion = -1);

    private EntryDrag? pendingEntryDrag;
    private ActiveEntryDrag? activeEntryDrag;
    private const DragDropEffects FileEffects = DragDropEffects.Copy | DragDropEffects.Move;
    private bool startingEntryDrag;
    private string[]? localDragPaths;
    private bool localDropHandled;
    private string? lastDestination;
    private string[]? lastSources;
    private EntryTransferOperation lastDefaultOperation;

    private void InitializeEntryDrag()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(PointerPressedEvent, OnEntryDragPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnEntryDragMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnEntryDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerCaptureLost += (_, _) =>
        {
            if (activeEntryDrag is { } drag && drag.Pointer.Captured != this)
            {
                EndEntryDrag();
            }
        };
        AddHandler(DragDrop.DragOverEvent, OnEntryDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearEntryDropFeedback());
        AddHandler(DragDrop.DropEvent, OnEntryDrop);
        Deactivated += (_, _) => EndEntryDrag();
    }

    private void OnEntryDragPressed(object? sender, PointerPressedEventArgs args)
    {
        pendingEntryDrag = null;
        if (!Browser.CanApplySettings || localDragPaths is not null || startingEntryDrag || activeEntryDrag is not null ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            args.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: DirectoryEntry entry } row ||
            row.FindAncestorOfType<ListBox>() != EntryList)
        {
            return;
        }
        var selected = EntryList.SelectedItems?.OfType<DirectoryEntry>().ToArray() ?? [];
        var selection = args.KeyModifiers == KeyModifiers.None && selected.Contains(entry) ? selected : [];
        pendingEntryDrag = new(args.Pointer, args.GetPosition(this), entry, selection);
    }

    private async void OnEntryDragMoved(object? sender, PointerEventArgs args)
    {
        if (startingEntryDrag || activeEntryDrag is null && pendingEntryDrag is null)
        {
            return;
        }
        if (!Browser.CanApplySettings)
        {
            EndEntryDrag();
            return;
        }
        var position = args.GetPosition(this);
        if (activeEntryDrag is null)
        {
            var drag = pendingEntryDrag!;
            if (args.Pointer != drag.Pointer)
            {
                return;
            }
            var distance = position - drag.Start;
            if (Math.Abs(distance.X) < 5 && Math.Abs(distance.Y) < 5)
            {
                return;
            }
            var selection = drag.Selection.Length > 0 ? drag.Selection :
                EntryList.SelectedItems?.OfType<DirectoryEntry>().ToArray() ?? [];
            if (!selection.Contains(drag.Entry))
            {
                selection = [drag.Entry];
            }
            EntryList.SelectedItems?.Clear();
            foreach (var entry in selection)
            {
                EntryList.SelectedItems?.Add(entry);
            }
            pendingEntryDrag = null;
            activeEntryDrag = new(args.Pointer, selection, selection.Select(entry => entry.FullPath).ToArray());
            args.Pointer.Capture(this);
        }
        if (activeEntryDrag is not { } active || args.Pointer != active.Pointer)
        {
            return;
        }
        args.Handled = true;
        if (!new Rect(Bounds.Size).Contains(position))
        {
            await StartExternalDragAsync(active, args);
            return;
        }
        var paths = active.Paths;
        var target = FindEntryDropTarget(position, paths);
        var effect = ResolveDropEffect(args.KeyModifiers, FileEffects, target, paths, external: false);
        ShowEntryDropFeedback(position, target, effect, paths);
    }

    private async void OnEntryDragReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }
        pendingEntryDrag = null;
        if (activeEntryDrag is not { } drag || drag.Pointer != args.Pointer)
        {
            return;
        }
        args.Handled = true;
        var target = FindEntryDropTarget(args.GetPosition(this), drag.Paths);
        var effect = ResolveDropEffect(args.KeyModifiers, FileEffects, target, drag.Paths, external: false);
        EndEntryDrag();
        await CompleteEntryDropAsync(target, effect, drag.Paths);
    }

    private void EndEntryDrag()
    {
        var pointer = activeEntryDrag?.Pointer;
        pendingEntryDrag = null;
        activeEntryDrag = null;
        lastDestination = null;
        lastSources = null;
        ClearEntryDropFeedback();
        if (pointer?.Captured == this)
        {
            pointer.Capture(null);
        }
    }

    private async Task StartExternalDragAsync(ActiveEntryDrag drag, PointerEventArgs args)
    {
        startingEntryDrag = true;
        ClearEntryDropFeedback();
        var storageItems = new List<IStorageItem>();
        try
        {
            var data = new DataTransfer();
            foreach (var entry in drag.Selection)
            {
                IStorageItem? item = entry.IsDirectory
                    ? await StorageProvider.TryGetFolderFromPathAsync(entry.FullPath)
                    : await StorageProvider.TryGetFileFromPathAsync(entry.FullPath);
                if (item is null)
                {
                    Browser.Report($"Öğe sürüklenemedi: {entry.Name}");
                    return;
                }
                storageItems.Add(item);
                data.Add(DataTransferItem.CreateFile(item));
            }
            if (activeEntryDrag != drag || !Browser.CanApplySettings)
            {
                return;
            }
            EndEntryDrag();
            localDragPaths = drag.Paths;
            localDropHandled = false;
            var result = await DragDrop.DoDragDropAsync(args, data, FileEffects);
            if (!localDropHandled && result != DragDropEffects.None)
            {
                // The receiving file manager owns the filesystem operation for file URLs.
                await Browser.RefreshAfterExternalDragAsync(drag.Paths);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
            or System.Runtime.InteropServices.ExternalException)
        {
            Browser.Report($"Sürükle bırak işlemi tamamlanamadı: {ex.Message}");
        }
        finally
        {
            EndEntryDrag();
            localDragPaths = null;
            startingEntryDrag = false;
            foreach (var item in storageItems)
            {
                item.Dispose();
            }
            ClearEntryDropFeedback();
        }
    }

    private string[] GetDragPaths(DragEventArgs args)
    {
        if (localDragPaths is { } paths)
        {
            return paths;
        }
        try
        {
            var files = args.DataTransfer.TryGetFiles();
            if (files is null)
            {
                return [];
            }
            var result = files.Select(file => file.TryGetLocalPath()).ToArray();
            return result.All(path => path is not null && Path.IsPathFullyQualified(path))
                ? result.OfType<string>().Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
                    .Distinct(StringComparer.Ordinal).ToArray() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            return [];
        }
    }

    private EntryDropTarget? FindEntryDropTarget(Point position, string[] paths)
    {
        if (!Browser.CanApplySettings || paths.Length == 0 ||
            this.InputHitTest(position) is not Visual hit)
        {
            return null;
        }
        var button = hit.FindAncestorOfType<Button>(includeSelf: true);
        var canPin = paths.Length == 1 && Directory.Exists(paths[0]) && !Browser.IsFolderPinned(paths[0]);
        if (hit == PinDropZone || hit.GetVisualAncestors().Contains(PinDropZone))
        {
            if (button is { DataContext: PinnedFolder pinned })
            {
                var y = (this.TranslatePoint(position, button) ?? default).Y;
                if (!canPin || y >= button.Bounds.Height * 0.25 && y <= button.Bounds.Height * 0.75)
                {
                    return new(button, pinned.FullPath);
                }
            }
            if (canPin)
            {
                return new(PinDropZone, null, GetPinInsertion(this.TranslatePoint(position, PinDropZone) ?? default).Index);
            }
            return null;
        }
        if (button is { DataContext: PinnedFolder folder })
        {
            return new(button, folder.FullPath);
        }
        if (button == UpButton && Browser.CanGoUp)
        {
            return new(UpButton, Directory.GetParent(Browser.CurrentPath)!.FullName);
        }
        if (button == DriveButton || button == HomeDriveButton)
        {
            return new(button, Path.GetPathRoot(Environment.CurrentDirectory));
        }
        var row = hit.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (row is { DataContext: BrowserTab { IsHome: false, IsBusy: false } tab } &&
            row.FindAncestorOfType<ListBox>() == TabList)
        {
            return new(row, tab.CurrentPath);
        }
        if (Browser.IsHome || hit.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null ||
            hit != EntryList && !hit.GetVisualAncestors().Contains(EntryList))
        {
            return null;
        }
        if (row is { DataContext: DirectoryEntry entry })
        {
            return entry.IsDirectory ? new(row, entry.FullPath) : null;
        }
        return new(EntryList, Browser.CurrentPath);
    }

    private DragDropEffects ResolveDropEffect(KeyModifiers modifiers, DragDropEffects allowed,
        EntryDropTarget? target, string[] paths, bool external)
    {
        if (target is null || paths.Length == 0)
        {
            return DragDropEffects.None;
        }
        if (target.PinInsertion >= 0)
        {
            return allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
        }
        if (target.Directory is not { } destination || paths.Any(path => TransferPaths.Contains(path, destination)))
        {
            return DragDropEffects.None;
        }
        var copy = OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control;
        var move = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Shift;
        var explicitCopy = modifiers.HasFlag(copy);
        var explicitMove = modifiers.HasFlag(move);
        if (explicitCopy && explicitMove)
        {
            return DragDropEffects.None;
        }
        DragDropEffects effect;
        if (explicitCopy || explicitMove)
        {
            effect = explicitCopy ? DragDropEffects.Copy : DragDropEffects.Move;
        }
        else
        {
            if (lastDestination != destination || lastSources is null || !lastSources.SequenceEqual(paths))
            {
                lastDefaultOperation = TransferPaths.DefaultOperation(paths, destination);
                lastDestination = destination;
                lastSources = paths;
            }
            effect = lastDefaultOperation == EntryTransferOperation.Move ? DragDropEffects.Move : DragDropEffects.Copy;
            if (!allowed.HasFlag(effect))
            {
                effect = effect == DragDropEffects.Copy ? DragDropEffects.Move : DragDropEffects.Copy;
            }
        }
        if (!allowed.HasFlag(effect) || effect == DragDropEffects.Move && paths.All(path =>
                TransferPaths.Same(Path.GetDirectoryName(path) ?? string.Empty, destination)))
        {
            return DragDropEffects.None;
        }
        // External sources must allow the copy completion effect. The target performs any requested
        // filesystem move itself, so the source must not delete files while an asynchronous transfer is pending.
        return external && !allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.None : effect;
    }

    private void OnEntryDragOver(object? sender, DragEventArgs args)
    {
        var paths = GetDragPaths(args);
        var position = args.GetPosition(this);
        var target = FindEntryDropTarget(position, paths);
        var effect = ResolveDropEffect(args.KeyModifiers, args.DragEffects, target, paths, localDragPaths is null);
        args.DragEffects = effect;
        args.Handled = true;
        ShowEntryDropFeedback(position, target, effect, paths);
    }

    private async void OnEntryDrop(object? sender, DragEventArgs args)
    {
        var paths = GetDragPaths(args);
        var position = args.GetPosition(this);
        var target = FindEntryDropTarget(position, paths);
        var effect = ResolveDropEffect(args.KeyModifiers, args.DragEffects, target, paths, localDragPaths is null);
        args.Handled = true;
        ClearEntryDropFeedback();
        lastDestination = null;
        lastSources = null;
        if (effect == DragDropEffects.None || target is null)
        {
            args.DragEffects = DragDropEffects.None;
            return;
        }
        var isLocal = localDragPaths is not null;
        localDropHandled = isLocal;
        args.DragEffects = isLocal ? effect : DragDropEffects.Copy;
        await CompleteEntryDropAsync(target, effect, paths);
    }

    private async Task CompleteEntryDropAsync(EntryDropTarget? target, DragDropEffects effect, string[] paths)
    {
        if (target is null || effect == DragDropEffects.None)
        {
            return;
        }
        if (target.PinInsertion >= 0)
        {
            Browser.PinFolder(paths[0], target.PinInsertion);
            return;
        }
        await Browser.TransferAsync(paths, target.Directory!, effect == DragDropEffects.Move
            ? EntryTransferOperation.Move : EntryTransferOperation.Copy, ShowTransferConflictAsync, ShowTransferVerificationWarningAsync);
    }

    private async Task ShowTransferVerificationWarningAsync(string message)
    {
        var dialog = new Window
        {
            Title = "Aktarım doğrulama hatası", Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, RequestedThemeVariant = ActualThemeVariant,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var close = new Button { Content = "Tamam", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 14,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, close }
        };
        await dialog.ShowDialog(this);
    }

    private void ShowEntryDropFeedback(Point position, EntryDropTarget? target, DragDropEffects effect, string[] paths)
    {
        ClearEntryDropFeedback();
        if (paths.Length == 0)
        {
            return;
        }
        var valid = effect != DragDropEffects.None && target is not null;
        var action = valid ? target!.PinInsertion >= 0 ? "Sabitle" :
            effect == DragDropEffects.Copy ? "Kopyala" : "Taşı" : "Bu alana bırakılamaz";
        FolderDragPreviewName.Text = $"{action} · {(paths.Length == 1 ? Path.GetFileName(paths[0]) : $"{paths.Length} öğe")}";
        FolderDragPreviewIcon.Foreground = Brush.Parse(valid ? "#91BCFF" : "#F0A09A");
        FolderDragPreview.IsVisible = true;
        FolderDragPreview.Measure(Size.Infinity);
        UpdateFolderDragPreview(this.TranslatePoint(position, FolderDragPreviewLayer) ?? default);
        if (!valid)
        {
            return;
        }
        if (target!.PinInsertion >= 0)
        {
            var (_, y) = GetPinInsertion(this.TranslatePoint(position, PinDropZone) ?? default);
            PinDropIndicator.Width = PinDropZone.Bounds.Width;
            Canvas.SetTop(PinDropIndicator, y - 1);
            PinDropIndicator.IsVisible = true;
        }
        else if (target.Control.TranslatePoint(default, FolderDragPreviewLayer) is { } origin)
        {
            Canvas.SetLeft(TransferDropIndicator, origin.X);
            Canvas.SetTop(TransferDropIndicator, origin.Y);
            TransferDropIndicator.Width = target.Control.Bounds.Width;
            TransferDropIndicator.Height = target.Control.Bounds.Height;
            TransferDropIndicator.IsVisible = true;
        }
    }

    private void ClearEntryDropFeedback()
    {
        if (activeFolderDrag is null)
        {
            PinDropIndicator.IsVisible = false;
            FolderDragPreview.IsVisible = false;
        }
        TransferDropIndicator.IsVisible = false;
    }

    private async Task<EntryConflictResolution> ShowTransferConflictAsync(EntryTransferResult conflict)
    {
        var dialog = new Window
        {
            Title = "Aynı isimde öğe var", Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, RequestedThemeVariant = ActualThemeVariant,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8 };
        void AddChoice(string label, EntryConflictResolution resolution, bool enabled = true)
        {
            var button = new Button { Content = label, IsEnabled = enabled, IsCancel = resolution == EntryConflictResolution.Cancel };
            button.Click += (_, _) => dialog.Close(resolution);
            buttons.Children.Add(button);
        }
        AddChoice("İptal", EntryConflictResolution.Cancel);
        AddChoice("Atla", EntryConflictResolution.Skip);
        AddChoice("İkisini de tut", EntryConflictResolution.KeepBoth);
        AddChoice("Üzerine yaz…", EntryConflictResolution.Replace, conflict.CanReplace);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 14,
            Children =
            {
                new TextBlock { Text = $"{conflict.DestinationPath} zaten var.", TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "Üzerine yazma geri alınamaz.",
                    TextWrapping = TextWrapping.Wrap, IsVisible = conflict.CanReplace },
                buttons
            }
        };
        var result = await dialog.ShowDialog<EntryConflictResolution>(this);
        if (result != EntryConflictResolution.Replace)
            return result == EntryConflictResolution.Ask ? EntryConflictResolution.Cancel : result;

        var confirmation = new Window
        {
            Title = "Bu işlem geri alınamaz", Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, RequestedThemeVariant = ActualThemeVariant,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancel = new Button { Content = "İptal", IsCancel = true, IsDefault = true };
        var replace = new Button { Content = "Üzerine yaz" };
        cancel.Click += (_, _) => confirmation.Close(false);
        replace.Click += (_, _) => confirmation.Close(true);
        confirmation.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 14,
            Children =
            {
                new TextBlock { Text = conflict.DestinationPath, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "Hedefteki dosya veya klasör tüm içeriğiyle değiştirilecek. Önceki içerik geri getirilemeyecek.",
                    TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, replace } }
            }
        };
        return await confirmation.ShowDialog<bool>(this) ? EntryConflictResolution.Replace : EntryConflictResolution.Cancel;
    }
}
