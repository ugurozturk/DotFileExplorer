using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DotFileExplorer.Presentation;

public sealed record PackageInfo(string Name, string Version, string License)
{
    public Uri PackageUri => new($"https://www.nuget.org/packages/{Name}/{Version}");

    public static IEnumerable<PackageInfo> ReadAll()
    {
        using var reader = new StreamReader(typeof(PackageInfo).Assembly
            .GetManifestResourceStream("DotFileExplorer.ThirdPartyPackages")!);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('|', 2);
            var identity = fields[0].Split('/');
            var license = fields[1] switch
            {
                "" => Strings.Unspecified,
                "LICENSE" => Strings.LicenseFile,
                var expression => expression
            };
            yield return new PackageInfo(identity[0], identity[1], license);
        }
    }
}

public sealed partial class PackagesWindow : Window
{
    public PackagesWindow()
    {
        InitializeComponent();
        Packages.ItemsSource = PackageInfo.ReadAll().OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async void OnNotices(object? sender, RoutedEventArgs args)
    {
        using var reader = new StreamReader(typeof(PackagesWindow).Assembly
            .GetManifestResourceStream("DotFileExplorer.ArchiveNotices")!);
        var window = new Window
        {
            Title = Strings.ArchiveNotices, Width = 660, Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox
            {
                Margin = new(16), Text = reader.ReadToEnd(), IsReadOnly = true,
                AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap
            }
        };
        await window.ShowDialog(this);
    }

    private void OnClose(object? sender, RoutedEventArgs args) => Close();
}
