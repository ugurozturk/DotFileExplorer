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
                ? "Ayarlardan indekslenecek klasörleri seçin." : "Aramak için bir ad yazın.";
            if (settings.Index.Roots.Length == 0) return;
            Health.Text = (await IndexManager.Client.SendAsync(IndexCommand.Status)) switch
            {
                null => "Servis kapalı. Kayıtlar güncel olmayabilir.",
                { Paused: true } => "İndeksleme duraklatıldı.",
                { Error: { } error } => error,
                { Pending: > 0 } => "İndeks güncelleniyor…",
                var state => $"{state.Count:N0} öğe indekslendi."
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
                Summary.Text = "Aramak için bir ad yazın.";
                return;
            }
            Summary.Text = "Aranıyor…";
            await Task.Delay(200, request.Token);
            var entries = await search.SearchAsync(term, settings.Listing.ShowHidden, request.Token);
            request.Token.ThrowIfCancellationRequested();
            Results.ItemsSource = entries;
            Results.SelectedIndex = entries.Count == 0 ? -1 : 0;
            Summary.Text = entries.Count == 100 ? "İlk 100 sonuç" : $"{entries.Count} sonuç";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e) when (IndexManager.IsFailure(e) || e is ArgumentException)
        {
            if (!request.IsCancellationRequested) Summary.Text = "İndeks okunamadı. Ayarları kontrol edin.";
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
        else Summary.Text = "Öğe taşınmış veya silinmiş.";
    }
}
