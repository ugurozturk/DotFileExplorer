using DotFileExplorer.Presentation;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class PackageInfoTests
{
    [Fact]
    public void EmbeddedPackagesIncludeDesktopCoreAndTransitiveDependencies()
    {
        var packages = PackageInfo.ReadAll().ToArray();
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
