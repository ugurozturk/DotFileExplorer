namespace DotFileExplorer.Core.Browsing;

public sealed record DriveEntry(string Name, string FullPath);

public static class DriveCatalog
{
    public static IReadOnlyList<DriveEntry> List()
    {
        if (OperatingSystem.IsMacOS())
        {
            return MacMounts.ListDrives();
        }
        if (OperatingSystem.IsLinux())
        {
            return LinuxDrives(File.ReadLines("/proc/self/mountinfo"));
        }

        var root = Path.GetPathRoot(Environment.SystemDirectory) ?? Path.GetPathRoot(Environment.CurrentDirectory)!;
        var drives = new List<DriveEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                var type = drive.DriveType;
                if (type is DriveType.Fixed or DriveType.Network or DriveType.Removable ||
                    type == DriveType.CDRom && drive.IsReady)
                {
                    drives.Add(new(drive.Name, drive.Name));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A disconnected drive should not hide the remaining drives.
            }
        }
        return WithSystemRoot(drives, root);
    }

    internal static IReadOnlyList<DriveEntry> WithSystemRoot(IEnumerable<DriveEntry> drives, string root)
    {
        var name = root == "/" ? Strings.LocalDisk : $"{Strings.LocalDisk} ({root.TrimEnd('\\')})";
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return drives.OrderBy(drive => drive.Name, StringComparer.CurrentCultureIgnoreCase)
            .Prepend(new(name, root))
            .DistinctBy(drive => drive.FullPath, comparer)
            .ToArray();
    }

    internal static IReadOnlyList<DriveEntry> LinuxDrives(IEnumerable<string> lines)
    {
        var drives = new List<DriveEntry>();
        foreach (var line in lines)
        {
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-");
            if (separator < 6 || separator + 2 >= fields.Length)
            {
                continue;
            }

            var path = fields[4].Replace(@"\040", " ", StringComparison.Ordinal)
                .Replace(@"\011", "\t", StringComparison.Ordinal)
                .Replace(@"\012", "\n", StringComparison.Ordinal)
                .Replace(@"\134", "\\", StringComparison.Ordinal);
            var type = fields[separator + 1];
            var network = type is "nfs" or "nfs4" or "cifs" or "smb3" or "fuse.sshfs" or "davfs" or "fuse.davfs";
            if (network || ((path.StartsWith("/media/", StringComparison.Ordinal) ||
                             path.StartsWith("/run/media/", StringComparison.Ordinal) ||
                             path.StartsWith("/mnt/", StringComparison.Ordinal) || path == "/mnt") &&
                            type is not ("tmpfs" or "proc" or "sysfs" or "devtmpfs" or "autofs" or "overlay")))
            {
                drives.Add(new(path[(path.LastIndexOf('/') + 1)..], path));
            }
        }
        return WithSystemRoot(drives, "/");
    }
}
