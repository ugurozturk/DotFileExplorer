using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Core.Indexing;
using DotFileExplorer.Indexing;

namespace DotFileExplorer.Presentation;

public sealed partial class SearchWindow : Window
{
    private readonly IFileSearchService search;
    private readonly ExplorerSettings settings;
    private CancellationTokenSource? current;
    internal bool OpenSettings { get; private set; }

    public SearchWindow() : this(new ExplorerSettings()) { }

    internal SearchWindow(ExplorerSettings settings, IFileSearchService? service = null)
    {
        this.settings = settings;
        search = service ?? new FileSearch(IndexManager.Paths(settings.Index));
        InitializeComponent();
        AddHandler(KeyDownEvent, Keyboard, RoutingStrategies.Tunnel);
        Opened += async (_, _) =>
        {
            Query.Focus();
            Summary.Text = settings.Index.Roots.Length == 0
                ? Strings.SelectRoots : Strings.EnterQuery;
            if (settings.Index.Roots.Length == 0) return;
            Health.Text = (await IndexManager.Client.SendAsync(IndexCommand.Status)) switch
            {
                null => Strings.Offline,
                { Paused: true } => Strings.IndexPaused,
                { Error: { } error } => IndexManager.ErrorMessage(error),
                { Pending: > 0 } => Strings.IndexUpdating,
                var state => TextFormat.Count(Strings.IndexedOne, Strings.Indexed, state.Count)
            };
        };
        Closed += (_, _) => current?.Cancel();
    }

    private async void OnQuery(object? sender, TextChangedEventArgs args)
    {
        current?.Cancel();
        using var request = new CancellationTokenSource();
        current = request;
        Results.ItemsSource = null;
        try
        {
            var term = Query.Text?.Trim();
            if (settings.Index.Roots.Length == 0) return;
            if (string.IsNullOrEmpty(term))
            {
                Summary.Text = Strings.EnterQuery;
                return;
            }
            Summary.Text = Strings.Searching;
            await Task.Delay(200, request.Token);
            var entries = await search.SearchAsync(term, settings.Listing.ShowHidden, request.Token);
            request.Token.ThrowIfCancellationRequested();
            Results.ItemsSource = entries;
            Results.SelectedIndex = entries.Count == 0 ? -1 : 0;
            Summary.Text = entries.Count == 100 ? Strings.FirstResults : TextFormat.Count(Strings.ResultsOne, Strings.Results, entries.Count);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e) when (IndexManager.IsFailure(e) || e is ArgumentException)
        {
            if (!request.IsCancellationRequested) Summary.Text = Strings.IndexReadFailed;
        }
        finally
        {
            if (current == request) current = null;
        }
    }

    private void Keyboard(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter: Open(); break;
            case Key.Up or Key.Down when Results.ItemCount > 0:
                Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Up ? -1 : 1),
                    0, Results.ItemCount - 1);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnSettings(object? sender, RoutedEventArgs args)
    {
        OpenSettings = true;
        Close();
    }

    private void OnOpen(object? sender, TappedEventArgs args) => Open();

    private void Open()
    {
        if (Results.SelectedItem is not DirectoryEntry entry) return;
        if (entry.IsDirectory ? Directory.Exists(entry.FullPath) : File.Exists(entry.FullPath)) Close(entry);
        else Summary.Text = Strings.ItemGone;
    }
}
