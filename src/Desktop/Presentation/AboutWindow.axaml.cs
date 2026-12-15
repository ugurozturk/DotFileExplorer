using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DotFileExplorer.Presentation;

public sealed partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Sürüm {typeof(AboutWindow).Assembly.GetName().Version!.ToString(3)}";
    }

    private async void OnPackagesClick(object? sender, RoutedEventArgs args) =>
        await new PackagesWindow().ShowDialog(this);

    private void OnClose(object? sender, RoutedEventArgs args) => Close();
}
