using System.Globalization;
using DotFileExplorer.Core.Browsing;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class DriveCatalogTests
{
    public DriveCatalogTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr");
    }

    [Fact]
    public void SystemRootComesFirstAndPathsAreUnique()
    {
        var drives = DriveCatalog.WithSystemRoot(
            [new("Zulu", "/z"), new("System", "/"), new("Alpha", "/a"), new("Alpha", "/a")], "/");
        Assert.Equal(["/", "/a", "/z"], drives.Select(drive => drive.FullPath));
    }

    [Theory]
    [InlineData("/Volumes/USB Disk", 0, true)]
    [InlineData("/Volumes/Share", 0x1000, true)]
    [InlineData("/Volumes/Recovery", 0x100001, false)]
    [InlineData("/Volumes/USB Disk/Backup", 0, false)]
    [InlineData("/System/Volumes/Data", 0, false)]
    [InlineData("/", 0, false)]
    public void MacFiltersHiddenAndInternalMounts(string path, uint flags, bool visible) =>
        Assert.Equal(visible, MacMounts.IsVisible(path, flags));

    [Fact]
    public void LinuxDecodesMountNamesAndIncludesNetworkShares()
    {
        var drives = DriveCatalog.LinuxDrives([
            @"12 1 8:1 / /run/media/user/USB\040Disk rw - exfat /dev/sdb1 rw",
            @"13 1 0:1 / /mnt/Team\134040 rw shared:1 - cifs //server/team rw",
            "14 1 0:2 / /shares/photos rw - nfs4 server:/photos rw",
            "15 1 0:3 / /media/cache rw - tmpfs tmpfs rw",
            "16 1 0:4 / /proc rw - proc proc rw",
            "17 1 8:2 / / rw - ext4 /dev/sda1 rw"
        ]);
        Assert.Equal(["Yerel disk", "photos", @"Team\040", "USB Disk"], drives.Select(drive => drive.Name));
        Assert.Equal("/run/media/user/USB Disk", drives[^1].FullPath);
    }

    [Fact]
    public void NativeCatalogContainsSystemRootOnce()
    {
        var drives = DriveCatalog.List();
        var root = OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory) : "/";
        Assert.Equal(root, drives[0].FullPath);
        Assert.Distinct(drives.Select(drive => drive.FullPath));
    }
}
