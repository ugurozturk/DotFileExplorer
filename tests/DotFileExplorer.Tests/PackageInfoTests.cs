using DotFileExplorer.Presentation;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class PackageInfoTests
{
    [Fact]
    public void EmbeddedPackagesIncludeDesktopCoreAndTransitiveDependencies()
    {
        var packages = PackageInfo.ReadAll().ToArray();
        Assert.Contains(packages, p => p.Name == "SharpCompress" && p.Version == "0.50.12" && p.License == "MIT");
        using var notices = new StreamReader(typeof(PackageInfo).Assembly
            .GetManifestResourceStream("DotFileExplorer.ArchiveNotices")!);
        var text = notices.ReadToEnd();
        Assert.Contains("Adam Hathcock", text, StringComparison.Ordinal);
        Assert.Contains("UnRAR source code", text, StringComparison.Ordinal);
        Assert.Contains(packages, p => p.Name == "Avalonia.Desktop" && p.License == "MIT");
        Assert.Contains(packages, p => p.Name == "UO.Mediator");
        Assert.Contains(packages, p => p.Name == "Avalonia");
        Assert.DoesNotContain(packages, p => p.Name is "DotFileExplorer.Core" or "xunit");
        Assert.Distinct(packages);
        Assert.All(packages, p =>
        {
            Assert.NotEmpty(p.Version);
            Assert.NotEmpty(p.License);
            Assert.Equal($"https://www.nuget.org/packages/{p.Name}/{p.Version}", p.PackageUri.AbsoluteUri);
        });
    }
}
