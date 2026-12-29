using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DotFileExplorer.Updates;

namespace DotFileExplorer.Presentation;

public sealed partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = TextFormat.Format(Strings.VersionLabel, UpdateService.CurrentVersion);
    }

    private async void OnCheckUpdates(object? sender, RoutedEventArgs args)
    {
        if (Application.Current is App app)
        {
            await app.ShowUpdatesAsync(this);
        }
    }

    private async void OnPackagesClick(object? sender, RoutedEventArgs args) =>
        await new PackagesWindow().ShowDialog(this);

    private void OnClose(object? sender, RoutedEventArgs args) => Close();
}
