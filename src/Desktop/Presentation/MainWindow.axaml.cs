using Avalonia;
using Avalonia.Layout;
using Avalonia.VisualTree;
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
        Opened += async (_, _) => await Browser.InitializeAsync();
    }

    private BrowserViewModel Browser => (BrowserViewModel)DataContext!;

    private void OnHomeClick(object? sender, RoutedEventArgs args) => Browser.ShowHome();

    private async void OnDriveClick(object? sender, RoutedEventArgs args)
    {
        var root = Path.GetPathRoot(Environment.CurrentDirectory);
        if (root is not null)
        {
            await Browser.OpenDirectoryAsync(root);
        }
    }

    private async void OnShortcutClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<Environment.SpecialFolder>(tag, out var folder))
        {
            var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (path.Length > 0)
            {
                await Browser.OpenDirectoryAsync(path);
            }
        }
    }

    private async void OnGoUp(object? sender, RoutedEventArgs args) => await Browser.GoUpAsync();

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (sender is Grid { DataContext: DirectoryEntry { IsDirectory: true } entry })
        {
            args.Handled = true;
            await Browser.OpenDirectoryAsync(entry.FullPath);
        }
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && sender is ListBox { SelectedItem: DirectoryEntry { IsDirectory: true } entry })
        {
            args.Handled = true;
            await Browser.OpenDirectoryAsync(entry.FullPath);
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.F5 && !Browser.IsHome)
        {
            e.Handled = true;
            await Browser.RefreshAsync();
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
        var entry = args.TryGetPosition(EntryList, out _)
            ? (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as DirectoryEntry
            : EntryList.SelectedItem as DirectoryEntry;
        EntryList.SelectedItem = entry;

        var refresh = new MenuItem { Header = "Yenile", InputGesture = new KeyGesture(Key.F5) };
        refresh.Click += async (_, _) => await Browser.RefreshAsync();
        var folder = new MenuItem { Header = "Klasör" };
        var file = new MenuItem { Header = "Metin dosyası" };
        folder.Click += async (_, _) => await ShowCreateDialogAsync(true);
        file.Click += async (_, _) => await ShowCreateDialogAsync(false);
        var menu = new ContextMenu
        {
            Items = { refresh, new Separator(), new MenuItem { Header = "Yeni", Items = { folder, file } } }
        };
        if (entry != null)
        {
            var copy = new MenuItem { Header = "Yolu kopyala" };
            copy.Click += async (_, _) =>
            {
                try
                {
                    if (Clipboard == null)
                    {
                        Browser.Report("Panoya erişilemiyor.");
                        return;
                    }
                    await Clipboard.SetTextAsync(entry.FullPath);
                    Browser.Report("Yol kopyalandı.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                    or System.Runtime.InteropServices.ExternalException or NotSupportedException)
                {
                    Browser.Report("Yol kopyalanamadı.");
                }
            };
            menu.Items.Add(new Separator());
            menu.Items.Add(copy);
        }
        menu.Open(EntryList);
    }

    private async Task ShowCreateDialogAsync(bool folder)
    {
        var parent = Browser.CurrentPath;
        var name = await Task.Run(() => EntryNames.Suggest(parent, folder));
        if (Browser.IsBusy || Browser.CurrentPath != parent || !IsVisible)
        {
            return;
        }
        var input = new TextBox { Text = name };
        var error = new TextBlock { Foreground = Avalonia.Media.Brushes.LightSalmon, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var cancel = new Button { Content = "İptal", IsCancel = true };
        var create = new Button { Content = "Oluştur", IsDefault = true, Classes = { "accent" } };
        var dialog = new Window
        {
            Title = folder ? "Yeni klasör" : "Yeni metin dosyası",
            Width = 390, SizeToContent = SizeToContent.Height, CanResize = false,
            RequestedThemeVariant = ActualThemeVariant, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = folder ? "Klasör adı" : "Metin dosyası adı" }, input, error,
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
                    ArgumentException => "Geçerli bir ad girin.",
                    UnauthorizedAccessException => "Bu klasöre yazma izni yok.",
                    DirectoryNotFoundException => "Klasör artık mevcut değil.",
                    _ => "Öğe oluşturulamadı. Adı ve yazma iznini kontrol edin."
                };
                input.Focus();
            }
        };
        if (await dialog.ShowDialog<string?>(this) is { } path &&
            Browser.Entries.FirstOrDefault(e => e.FullPath == path) is { } entry)
        {
            EntryList.SelectedItem = entry;
            EntryList.ScrollIntoView(entry);
            EntryList.Focus();
        }
    }
}
