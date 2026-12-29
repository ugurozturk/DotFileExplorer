using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DotFileExplorer.Core.Archives;
using DotFileExplorer.Core.Browsing;
using UO.Mediator.Dispatching;

namespace DotFileExplorer.Presentation;

internal enum ArchiveAction { Browse, Extract, Create }

public sealed partial class ArchiveWindow : Window
{
    private readonly IRequestDispatcher dispatcher = null!;
    private readonly string[] sources = [];
    private readonly bool creating;
    private IReadOnlyList<ArchiveItem> items = [];
    private string folder = "";
    private CancellationTokenSource? operation;

    public ArchiveWindow() => InitializeComponent();

    internal ArchiveWindow(IRequestDispatcher dispatcher, DirectoryEntry[] entries, ArchiveAction action) : this()
    {
        this.dispatcher = dispatcher;
        sources = entries.Select(e => e.FullPath).ToArray();
        creating = action == ArchiveAction.Create;
        Title = creating ? Strings.ArchiveCreate : entries[0].Name;
        Sources.IsVisible = creating;
        Sources.ItemsSource = sources;
        Format.IsVisible = creating;
        ContentsPanel.IsVisible = action == ArchiveAction.Browse;
        ExtractSelected.IsVisible = ContentsPanel.IsVisible;
        ExtractSelected.IsEnabled = false;
        Submit.Content = creating ? Strings.Create : Strings.ArchiveAll;
        var parent = Path.GetDirectoryName(sources[0])!;
        var name = entries.Length > 1 ? new DirectoryInfo(parent).Name : entries[0].Name;
        if (!creating || entries.Length == 1 && !entries[0].IsDirectory) name = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrWhiteSpace(name)) name = "Archive";
        if (!creating && Path.Exists(Path.Combine(parent, name))) name += " (2)";
        Destination.Text = Path.Combine(parent, name + (creating ? ".zip" : ""));
        if (action == ArchiveAction.Extract)
        {
            MinHeight = 220;
            Height = 235;
        }
        if (action == ArchiveAction.Browse)
        {
            Opened += async (_, _) => await RunAsync(async (progress, token) =>
            {
                items = await dispatcher.DispatchAsync(new ListArchiveRequest(sources[0], progress, token));
                ShowFolder("");
                return null;
            });
        }
        Closing += (_, e) =>
        {
            if (operation == null) return;
            e.Cancel = true;
            operation.Cancel();
        };
    }

    private void ShowFolder(string path)
    {
        folder = path;
        Location.Text = "/" + path;
        Up.IsEnabled = path.Length > 0;
        var prefix = path.Length == 0 ? "" : path + "/";
        Entries.ItemsSource = items.Where(i => i.Path.StartsWith(prefix, StringComparison.Ordinal) &&
                !i.Path.AsSpan(prefix.Length).Contains('/'))
            .OrderByDescending(i => i.IsDirectory)
            .ThenBy(i => i.Path, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private void OnUp(object? sender, RoutedEventArgs args)
    {
        var slash = folder.LastIndexOf('/');
        ShowFolder(slash < 0 ? "" : folder[..slash]);
    }

    private void OnEnter(object? sender, TappedEventArgs args)
    {
        if (sender is Grid { DataContext: ArchiveItem { IsDirectory: true } item }) ShowFolder(item.Path);
    }

    private void OnEntryKey(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && Entries.SelectedItem is ArchiveItem { IsDirectory: true } item)
        {
            args.Handled = true;
            ShowFolder(item.Path);
        }
    }

    private void OnSelection(object? sender, SelectionChangedEventArgs args) =>
        ExtractSelected.IsEnabled = Entries.SelectedItems?.Count > 0;

    private void OnFormat(object? sender, SelectionChangedEventArgs args)
    {
        if (Destination?.Text is { Length: > 0 } path)
            Destination.Text = Path.ChangeExtension(path, Format.SelectedIndex == 0 ? ".zip" : ".7z");
    }

    private async void OnChoose(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            Destination.Text = Path.Combine(path, Path.GetFileName(Destination.Text ?? ""));
    }

    private void OnCancel(object? sender, RoutedEventArgs args)
    {
        if (operation != null) operation.Cancel();
        else Close();
    }

    private async void OnSelected(object? sender, RoutedEventArgs args) =>
        await WriteAsync(Entries.SelectedItems!.OfType<ArchiveItem>().Select(i => i.Path).ToArray());

    private async void OnSubmit(object? sender, RoutedEventArgs args) => await WriteAsync(null);

    private Task WriteAsync(string[]? selected)
    {
        var path = Destination.Text ?? "";
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path) is "" or "." or "..")
        {
            Status.Text = Strings.ArchivePath;
            return Task.CompletedTask;
        }
        if (creating)
        {
            var extension = Format.SelectedIndex == 0 ? ".zip" : ".7z";
            if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                path += extension;
                Destination.Text = path;
            }
        }
        return RunAsync(async (progress, token) => creating
            ? await dispatcher.DispatchAsync(new CreateArchiveRequest(sources, path, progress, token))
            : await dispatcher.DispatchAsync(new ExtractArchiveRequest(sources[0], path, selected, progress, token)));
    }

    private async Task RunAsync(Func<IProgress<ArchiveProgress>, CancellationToken, Task<string?>> action)
    {
        if (operation != null) return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        SetBusy(true);
        var progress = new Progress<ArchiveProgress>(value =>
        {
            if (operation == cancellation) Status.Text = TextFormat.Format(Strings.ArchiveProgress, value.Count, value.Path);
        });
        string? result = null;
        try
        {
            result = await action(progress, cancellation.Token);
            Status.Text = "";
        }
        catch (Exception) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            Status.Text = error is IOException or InvalidDataException or UnauthorizedAccessException
                ? error.Message : Strings.ArchiveFailed;
        }
        finally
        {
            operation = null;
            SetBusy(false);
        }
        if (result != null || cancellation.IsCancellationRequested) Close(result);
    }

    private void SetBusy(bool busy)
    {
        Target.IsEnabled = ContentsPanel.IsEnabled = Submit.IsEnabled = !busy;
        ExtractSelected.IsEnabled = !busy && Entries.SelectedItems?.Count > 0;
        Activity.IsVisible = busy;
        Cancel.Content = busy ? Strings.Cancel : Strings.Close;
        if (busy) Status.Text = items.Count == 0 && ContentsPanel.IsVisible ? Strings.ArchiveReading : Strings.ArchiveWorking;
    }
}
