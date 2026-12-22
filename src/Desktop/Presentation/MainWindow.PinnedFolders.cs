using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Presentation;

public sealed partial class MainWindow
{
    private FolderDrag? pendingFolderDrag;
    private FolderDrag? activeFolderDrag;

    private sealed record FolderDrag(string Path, string Name, bool Reorder, IPointer Pointer, Point Start);

    private void OnPinCurrentFolder(object? sender, RoutedEventArgs args)
    {
        if (!Browser.CanPinCurrentFolder)
        {
            return;
        }
        if (Browser.IsCurrentFolderPinned)
        {
            Browser.UnpinFolder(Browser.CurrentPath);
        }
        else
        {
            Browser.PinFolder(Browser.CurrentPath);
        }
    }

    private async void OnPinnedFolderClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PinnedFolder folder } && activeFolderDrag is null)
        {
            await Browser.OpenDirectoryAsync(folder.FullPath);
        }
    }

    private MenuItem CreatePinMenuItem(string path)
    {
        var pinned = Browser.IsFolderPinned(path);
        var item = new MenuItem { Header = pinned ? "Sabitlemeyi kaldır" : "Sabitle" };
        item.Click += (_, _) =>
        {
            if (pinned)
            {
                Browser.UnpinFolder(path);
            }
            else
            {
                Browser.PinFolder(path);
            }
        };
        return item;
    }

    private void OnPinnedContextRequested(object? sender, ContextRequestedEventArgs args)
    {
        if (Browser.IsBusy || sender is not Button { DataContext: PinnedFolder folder } button)
        {
            return;
        }
        args.Handled = true;
        var openTab = new MenuItem { Header = "Yeni sekmede aç" };
        openTab.Click += async (_, _) => await Browser.OpenTabAsync(folder.FullPath);
        var menu = new ContextMenu { Items = { openTab, new Separator(), CreatePinMenuItem(folder.FullPath) } };
        menu.Open(button);
    }

    private void InitializePinnedFolderDrag()
    {
        AddHandler(PointerPressedEvent, OnFolderDragPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnFolderDragMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnFolderDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerCaptureLost += (_, _) =>
        {
            if (activeFolderDrag is { } drag && drag.Pointer.Captured != this)
            {
                EndFolderDrag();
            }
            else if (pendingFolderDrag is { Pointer.Captured: null })
            {
                pendingFolderDrag = null;
            }
        };
        Deactivated += (_, _) => EndFolderDrag();
    }

    private void OnFolderDragPressed(object? sender, PointerPressedEventArgs args)
    {
        pendingFolderDrag = null;
        if (Browser.IsBusy || activeFolderDrag is not null ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            args.Source is not Visual source)
        {
            return;
        }
        var position = args.GetPosition(this);
        if (source.FindAncestorOfType<Button>(includeSelf: true) is { DataContext: PinnedFolder folder } button &&
            button.FindAncestorOfType<ItemsControl>() == PinnedList)
        {
            pendingFolderDrag = new(folder.FullPath, folder.Name, true, args.Pointer, position);
        }
        else if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: DirectoryEntry { IsDirectory: true } entry } row &&
            row.FindAncestorOfType<ListBox>() == EntryList && !Browser.IsFolderPinned(entry.FullPath))
        {
            pendingFolderDrag = new(entry.FullPath, entry.DisplayName, false, args.Pointer, position);
        }
    }

    private void OnFolderDragMoved(object? sender, PointerEventArgs args)
    {
        var drag = activeFolderDrag ?? pendingFolderDrag;
        if (drag is null || drag.Pointer != args.Pointer)
        {
            return;
        }
        if (Browser.IsBusy)
        {
            EndFolderDrag();
            return;
        }
        if (activeFolderDrag is null)
        {
            var distance = args.GetPosition(this) - drag.Start;
            if (Math.Abs(distance.X) < 5 && Math.Abs(distance.Y) < 5)
            {
                return;
            }
            pendingFolderDrag = null;
            activeFolderDrag = drag;
            args.Pointer.Capture(this);
            FolderDragPreviewName.Text = drag.Name;
            FolderDragPreviewIcon.Foreground = Brush.Parse(drag.Reorder ? "#91BCFF" : "#D89B38");
            FolderDragPreview.IsVisible = true;
            FolderDragPreview.Measure(Size.Infinity);
        }
        args.Handled = true;
        UpdateFolderDragPreview(args.GetPosition(FolderDragPreviewLayer));
        var position = args.GetPosition(PinDropZone);
        if (!CanDropPin(args, drag))
        {
            PinDropIndicator.IsVisible = false;
            return;
        }
        var (_, y) = GetPinInsertion(position);
        PinDropIndicator.Width = PinDropZone.Bounds.Width;
        Canvas.SetTop(PinDropIndicator, y - 1);
        PinDropIndicator.IsVisible = true;
    }

    private void UpdateFolderDragPreview(Point position)
    {
        const double offset = 12;
        var previewSize = FolderDragPreview.DesiredSize;
        var layerSize = FolderDragPreviewLayer.Bounds.Size;
        var left = position.X + offset;
        var top = position.Y + offset;
        if (left + previewSize.Width > layerSize.Width)
        {
            left = position.X - offset - previewSize.Width;
        }
        if (top + previewSize.Height > layerSize.Height)
        {
            top = position.Y - offset - previewSize.Height;
        }
        Canvas.SetLeft(FolderDragPreview, Math.Clamp(left, 0, Math.Max(0, layerSize.Width - previewSize.Width)));
        Canvas.SetTop(FolderDragPreview, Math.Clamp(top, 0, Math.Max(0, layerSize.Height - previewSize.Height)));
    }

    private void OnFolderDragReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }
        pendingFolderDrag = null;
        if (activeFolderDrag is not { } drag || drag.Pointer != args.Pointer)
        {
            return;
        }
        args.Handled = true;
        var insertion = CanDropPin(args, drag) ? GetPinInsertion(args.GetPosition(PinDropZone)).Index : -1;
        EndFolderDrag();
        if (insertion >= 0)
        {
            if (drag.Reorder)
            {
                Browser.MovePinnedFolder(drag.Path, insertion);
            }
            else
            {
                Browser.PinFolder(drag.Path, insertion);
            }
        }
    }

    private void EndFolderDrag()
    {
        var pointer = activeFolderDrag?.Pointer;
        pendingFolderDrag = null;
        activeFolderDrag = null;
        PinDropIndicator.IsVisible = false;
        FolderDragPreview.IsVisible = false;
        if (pointer?.Captured == this)
        {
            pointer.Capture(null);
        }
    }

    private bool CanDropPin(PointerEventArgs args, FolderDrag drag) => !Browser.IsBusy &&
        new Rect(PinDropZone.Bounds.Size).Contains(args.GetPosition(PinDropZone)) &&
        new Rect(SidebarScroll.Viewport).Contains(args.GetPosition(SidebarScroll)) &&
        Browser.IsFolderPinned(drag.Path) == drag.Reorder;

    private (int Index, double Y) GetPinInsertion(Point position)
    {
        var bottom = PinnedList.TranslatePoint(default, PinDropZone)?.Y ?? 0;
        for (var i = 0; i < Browser.PinnedFolders.Count; i++)
        {
            if (PinnedList.ContainerFromIndex(i) is not { } row || row.TranslatePoint(default, PinDropZone) is not { } origin)
            {
                continue;
            }
            if (position.Y < origin.Y + row.Bounds.Height / 2)
            {
                return (i, origin.Y);
            }
            bottom = origin.Y + row.Bounds.Height;
        }
        return (Browser.PinnedFolders.Count, bottom);
    }
}
