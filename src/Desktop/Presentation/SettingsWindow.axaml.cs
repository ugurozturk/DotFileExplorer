using Avalonia.Threading;
using DotFileExplorer.Core.Indexing;
using DotFileExplorer.Indexing;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace DotFileExplorer.Presentation;

public sealed class SettingsViewModel(ExplorerSettings initial)
{
    public ExplorerSettings Draft { get; set; } = initial;
    public void Reset() => Draft = new() { PinnedFolderPaths = Draft.PinnedFolderPaths };

    public bool HasValidLocation => Draft.Startup != StartupLocation.Custom ||
        Directory.Exists(Draft.CustomPath);
}

public sealed partial class SettingsWindow : Window
{
    private SettingsViewModel model = new(new());
    private BrowserViewModel Browser => (BrowserViewModel)DataContext!;

    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(BrowserViewModel browser) : this()
    {
        DataContext = browser;
        model = new(browser.Settings);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) => await RefreshIndexAsync();
        Opened += async (_, _) =>
        {
            timer.Start();
            await RefreshIndexAsync();
        };
        Closed += (_, _) => timer.Stop();
        Populate();
    }

    private void Populate()
    {
        var settings = model.Draft;
        EnableIndex.IsChecked = settings.Index.Enabled;
        LoginIndex.IsChecked = settings.Index.StartAtLogin;
        IndexRoots.ItemsSource = settings.Index.Roots;
        Startup.SelectedIndex = (int)settings.Startup;
        FolderPath.Text = settings.CustomPath;
        HiddenItems.IsChecked = settings.Listing.ShowHidden;
        Extensions.IsChecked = settings.Listing.ShowExtensions;
        FoldersFirst.IsChecked = settings.Listing.FoldersFirst;
        Sorting.SelectedIndex = settings.Listing.Descending ? 1 : 0;
        VerifyTransferHash.IsChecked = settings.VerifyTransferHash;
        CheckForUpdatesOnStartup.IsChecked = settings.CheckForUpdatesOnStartup;
        IncludePrereleaseUpdates.IsChecked = settings.IncludePrereleaseUpdates;
        ErrorText.Text = "";
    }

    private void OnStartupChanged(object? sender, SelectionChangedEventArgs args) =>
        CustomRow.IsVisible = Startup.SelectedIndex == (int)StartupLocation.Custom;

    private async void OnPick(object? sender, RoutedEventArgs args)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Açılış klasörünü seç" });
            if (folders.Count > 0)
            {
                FolderPath.Text = folders[0].TryGetLocalPath();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ErrorText.Text = "Klasör seçici açılamadı.";
        }
    }

    private bool paused;
    private bool retryRegistration;
    private int statusVersion;

    private async Task RefreshIndexAsync(IndexCommand command = IndexCommand.Status)
    {
        var version = ++statusVersion;
        var state = Browser.Settings.Index.Active ? await IndexManager.Client.SendAsync(command) : null;
        if (version != statusVersion) return;
        PauseIndex.IsEnabled = RebuildIndex.IsEnabled = state != null;
        paused = state?.Paused == true;
        PauseIndex.Content = paused ? "Devam ettir" : "Duraklat";
        IndexState.Text = state == null
            ? Browser.Settings.Index.Active ? "Servis kapalı. Başlatmak için kaydedin." : "İndeksleme etkin değil."
            : $"{(paused ? "Duraklatıldı" : "Çalışıyor")} · {state.Count:N0} öğe · {state.Pending} bekleyen iş\n" +
              $"Son doğrulama: {state.Verified?.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture) ?? "Henüz yok"}" +
              (state.Error == null ? "" : "\n" + state.Error);
    }

    private async void OnPause(object? sender, RoutedEventArgs args) =>
        await RefreshIndexAsync(paused ? IndexCommand.Resume : IndexCommand.Pause);

    private async void OnRebuild(object? sender, RoutedEventArgs args) =>
        await RefreshIndexAsync(IndexCommand.Rebuild);

    private async void OnAddRoot(object? sender, RoutedEventArgs args)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new()
                { Title = "İndekslenecek klasörleri seç", AllowMultiple = true });
            var roots = IndexRoots.ItemsSource!.Cast<string>().ToList();
            foreach (var folder in folders)
            {
                if (folder.TryGetLocalPath() is not { } path || !Directory.Exists(path) ||
                    File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                    IndexManager.Paths(new() { Roots = [path] }).Roots.Count == 0)
                {
                    ErrorText.Text = "Bağlantı olmayan, erişilebilir bir klasör seçin.";
                    continue;
                }
                if (!roots.Contains(path)) roots.Add(path);
            }
            IndexRoots.ItemsSource = roots;
        }
        catch (Exception e) when (IndexManager.IsFailure(e)) { ErrorText.Text = "Klasör seçilemedi."; }
    }

    private void OnRemoveRoot(object? sender, RoutedEventArgs args)
    {
        if (IndexRoots.SelectedItem is string path)
            IndexRoots.ItemsSource = IndexRoots.ItemsSource!.Cast<string>().Where(p => p != path).ToArray();
    }

    private void OnReset(object? sender, RoutedEventArgs args)
    {
        model.Reset();
        Populate();
    }

    private async void OnPackagesClick(object? sender, RoutedEventArgs args) =>
        await new PackagesWindow().ShowDialog(this);

    private void OnCancel(object? sender, RoutedEventArgs args) => Close();

    private async void OnAboutClick(object? sender, RoutedEventArgs args) =>
        await new AboutWindow().ShowDialog(this);

    private async void OnSave(object? sender, RoutedEventArgs args)
    {
        model.Draft = model.Draft with
        {
            Index = new IndexOptions
            {
                Enabled = EnableIndex.IsChecked == true,
                StartAtLogin = LoginIndex.IsChecked == true,
                Roots = IndexRoots.ItemsSource!.Cast<string>().ToArray()
            },
            Startup = (StartupLocation)Startup.SelectedIndex,
            CustomPath = FolderPath.Text,
            VerifyTransferHash = VerifyTransferHash.IsChecked == true,
            CheckForUpdatesOnStartup = CheckForUpdatesOnStartup.IsChecked == true,
            IncludePrereleaseUpdates = IncludePrereleaseUpdates.IsChecked == true,
            Listing = new(HiddenItems.IsChecked == true, Extensions.IsChecked == true,
                Sorting.SelectedIndex == 1, FoldersFirst.IsChecked == true)
        };
        if (!model.HasValidLocation)
        {
            ErrorText.Text = "Erişilebilir bir klasör seçin.";
            return;
        }
        try
        {
            IsEnabled = false;
            var previous = Browser.Settings.Index;
            var options = model.Draft.Index;
            await Browser.ApplySettingsAsync(model.Draft);
            try
            {
                if (retryRegistration || previous != options)
                    await IndexManager.ConfigureAsync(options);
                else await IndexManager.EnsureAsync(options);
            }
            catch (Exception ex) when (IndexManager.IsFailure(ex))
            {
                retryRegistration = true;
                IsEnabled = true;
                ErrorText.Text = "Ayarlar kaydedildi ancak servis yapılandırılamadı. " + ex.Message;
                return;
            }
            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            IsEnabled = true;
            ErrorText.Text = "Ayarlar kaydedilemedi.";
        }
    }
}
