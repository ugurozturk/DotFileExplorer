using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Presentation;

public sealed partial class MainWindow
{
    internal sealed record CutSelection(IAsyncDataTransfer Owner, HashSet<string> Paths)
    {
        public CutSelection? Remaining(IAsyncDataTransfer? current, IReadOnlyList<string> moved)
        {
            if (current != Owner) return null;
            var remaining = Paths.Except(moved, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            return remaining.Count == 0 ? null : new(Owner, remaining);
        }
    }

    private CutSelection? cut;
    private bool clipboardBusy;

    private void InitializeClipboard()
    {
        EntryList.ContainerPrepared += (_, e) => SetCutOpacity(e.Container, e.Index);
        Activated += async (_, _) =>
        {
            if (cut is not null && Clipboard is { } clipboard)
            {
                try { await CheckCutAsync(clipboard); }
                catch (Exception ex) when (IsClipboardError(ex)) { SetCut(null); }
            }
        };
    }

    private void SetCutOpacity(Control container, int index)
    {
        container.Opacity = cut != null && index >= 0 && index < EntryList.ItemCount && EntryList.Items[index] is DirectoryEntry entry &&
            cut.Paths.Contains(entry.FullPath) ? 0.5 : 1;
    }

    private void SetCut(CutSelection? value)
    {
        cut = value;
        foreach (var container in EntryList.GetRealizedContainers())
        {
            SetCutOpacity(container, EntryList.IndexFromContainer(container));
        }
    }

    private async Task CheckCutAsync(IClipboard clipboard)
    {
        if (cut is { } previous && await clipboard.TryGetInProcessDataAsync() != previous.Owner && cut == previous)
        {
            SetCut(null);
        }
    }

    private bool TryHandleFileKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && cut != null && activeEntryDrag is null && activeFolderDrag is null)
        {
            e.Handled = true;
            _ = RunFileCommandAsync(Key.Escape);
            return true;
        }
        if (FileCommand(e.Key, e.KeyModifiers, OperatingSystem.IsMacOS()) is not { } command) return false;
        e.Handled = true;
        _ = RunFileCommandAsync(command);
        return true;
    }

    internal static Key? FileCommand(Key key, KeyModifiers modifiers, bool mac)
    {
        var primary = modifiers & ~KeyModifiers.Shift;
        if (primary != KeyModifiers.Control && !(mac && primary == KeyModifiers.Meta)) return null;
        if (modifiers.HasFlag(KeyModifiers.Shift)) return key == Key.Z ? Key.Y : null;
        return key is Key.X or Key.C or Key.V or Key.Z || (key == Key.Y && primary == KeyModifiers.Control)
            ? key : null;
    }

    private void AddFileCommands(ContextMenu menu, BrowserTab tab, string parent, bool selected)
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        MenuItem Add(string label, Key key, bool enabled, KeyGesture? gesture = null)
        {
            var item = new MenuItem { Header = label, InputGesture = gesture ?? new KeyGesture(key, modifier),
                IsEnabled = enabled && Browser.CanApplySettings && !clipboardBusy };
            item.Click += async (_, _) =>
            {
                if (Browser.ActiveTab == tab && Browser.CurrentPath == parent)
                {
                    await RunFileCommandAsync(key);
                }
            };
            menu.Items.Add(item);
            return item;
        }
        menu.Items.Add(new Separator());
        Add(Strings.Cut, Key.X, selected);
        Add(Strings.Copy, Key.C, selected);
        var paste = Add(Strings.Paste, Key.V, false);
        _ = EnablePasteAsync(paste);
        menu.Items.Add(new Separator());
        Add(Browser.UndoLabel, Key.Z, Browser.CanUndo);
        Add(Browser.RedoLabel, Key.Y, Browser.CanRedo, OperatingSystem.IsMacOS()
            ? new KeyGesture(Key.Z, modifier | KeyModifiers.Shift) : null);
    }

    private async Task EnablePasteAsync(MenuItem item)
    {
        if (Clipboard is not { } clipboard) return;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            item.IsEnabled = data?.Contains(DataFormat.File) == true && Browser.CanApplySettings && !clipboardBusy;
        }
        catch (Exception ex) when (IsClipboardError(ex)) { item.IsEnabled = false; }
    }

    private static bool IsClipboardError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException
        or System.Runtime.InteropServices.ExternalException;

    private async Task RunFileCommandAsync(Key key)
    {
        if (clipboardBusy || !Browser.CanApplySettings) return;
        if (key is Key.Z or Key.Y)
        {
            if (key == Key.Z) await Browser.UndoAsync();
            else await Browser.RedoAsync();
            return;
        }
        if (Browser.IsHome && key != Key.Escape) return;
        var tab = Browser.ActiveTab;
        var destination = tab.CurrentPath;
        clipboardBusy = true;
        try
        {
            var clipboard = Clipboard ?? throw new InvalidOperationException(Strings.ClipboardUnavailable);
            if (key is Key.X or Key.C)
            {
                var entries = EntryList.SelectedItems?.OfType<DirectoryEntry>().ToArray() ?? [];
                if (entries.Length == 0) return;
                var data = new DataTransfer();
                foreach (var entry in entries)
                {
                    IStorageItem? item = entry.IsDirectory
                        ? await StorageProvider.TryGetFolderFromPathAsync(entry.FullPath)
                        : await StorageProvider.TryGetFileFromPathAsync(entry.FullPath);
                    if (item is null) throw new IOException(TextFormat.Format(Strings.MissingItem, entry.Name));
                    data.Add(DataTransferItem.CreateFile(item));
                }
                await clipboard.SetDataAsync(data);
                SetCut(null);
                if (key == Key.X)
                {
                    if (await clipboard.TryGetInProcessDataAsync() != data)
                    {
                        Browser.Report(tab, Strings.CutUnsupported);
                        return;
                    }
                    SetCut(new(data, entries.Select(e => e.FullPath).ToHashSet(StringComparer.Ordinal)));
                }
                Browser.Report(tab, cut is null
                    ? TextFormat.Count(Strings.ClipboardCopyOne, Strings.ClipboardCopy, entries.Length)
                    : TextFormat.Count(Strings.ClipboardCutOne, Strings.ClipboardCut, entries.Length));
                return;
            }
            await CheckCutAsync(clipboard);
            if (key == Key.Escape)
            {
                if (cut != null)
                {
                    SetCut(null);
                    await clipboard.ClearAsync();
                    Browser.Report(tab, Strings.CutCancelled);
                }
                return;
            }
            var pending = cut;
            string[] sources;
            if (pending is not null)
            {
                // Only our original clipboard object authorizes a move, even if another app copied identical paths.
                sources = pending.Paths.ToArray();
            }
            else
            {
                var files = await clipboard.TryGetFilesAsync();
                var paths = files?.Select(file => file.TryGetLocalPath()).ToArray();
                if (paths is not { Length: > 0 } || paths.Any(p => p is null || !Path.IsPathFullyQualified(p)))
                {
                    Browser.Report(tab, Strings.ClipboardEmpty);
                    return;
                }
                sources = paths.OfType<string>().Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
                    .Distinct(StringComparer.Ordinal).ToArray();
            }
            if (Browser.ActiveTab != tab || tab.CurrentPath != destination || !Browser.CanApplySettings) return;
            var operation = pending is null ? EntryTransferOperation.Copy : EntryTransferOperation.Move;
            var completed = await Browser.TransferAsync(sources, destination, operation,
                ShowTransferConflictAsync, ShowTransferVerificationWarningAsync);
            if (pending is not null)
            {
                var owner = await clipboard.TryGetInProcessDataAsync();
                SetCut(pending.Remaining(owner, completed));
                if (cut is null && owner == pending.Owner) await clipboard.ClearAsync();
            }
        }
        catch (Exception ex) when (IsClipboardError(ex))
        {
            Browser.Report(tab, TextFormat.Format(Strings.ClipboardFailed, ex.Message));
        }
        finally
        {
            clipboardBusy = false;
        }
    }
}
