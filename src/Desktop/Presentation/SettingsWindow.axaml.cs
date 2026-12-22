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
        Populate();
    }

    private void Populate()
    {
        var settings = model.Draft;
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
            await Browser.ApplySettingsAsync(model.Draft);
            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            IsEnabled = true;
            ErrorText.Text = "Ayarlar kaydedilemedi.";
        }
    }
}
