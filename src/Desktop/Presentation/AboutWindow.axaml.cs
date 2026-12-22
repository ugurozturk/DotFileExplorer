using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DotFileExplorer.Presentation;

public sealed partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var assembly = typeof(AboutWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version!.ToString(3);
        VersionText.Text = $"Sürüm {version}";
    }

    private async void OnPackagesClick(object? sender, RoutedEventArgs args) =>
        await new PackagesWindow().ShowDialog(this);

    private void OnClose(object? sender, RoutedEventArgs args) => Close();
}
