using System.Runtime.InteropServices;
using System.Text;

namespace DotFileExplorer.Core.Browsing;

internal static partial class MacMounts
{
    // Darwin's 64-bit struct statfs (sys/mount.h), shared by arm64 and x86_64.
    [StructLayout(LayoutKind.Explicit, Size = 2168)]
    internal unsafe struct MountInfo
    {
        [FieldOffset(64)] public uint Flags;
        [FieldOffset(72)] public fixed byte Type[16];
        [FieldOffset(88)] public fixed byte MountPoint[1024];
        [FieldOffset(1112)] public fixed byte Source[1024];
    }

    [LibraryImport("libc", EntryPoint = "statfs", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatFs(string path, out MountInfo info);

    [LibraryImport("libc", EntryPoint = "statfs$INODE64", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatFsIntel(string path, out MountInfo info);

    internal static bool TryGetMount(string path, out MountInfo info) =>
        (RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? StatFsIntel(path, out info) : StatFs(path, out info)) == 0;

    [LibraryImport("libc", EntryPoint = "getmntinfo_r_np")]
    private static unsafe partial int GetMounts(out MountInfo* mounts, int flags);

    [LibraryImport("libc", EntryPoint = "getmntinfo_r_np$INODE64")]
    private static unsafe partial int GetMountsIntel(out MountInfo* mounts, int flags);

    internal static unsafe IReadOnlyList<DriveEntry> ListDrives()
    {
        const int noWait = 2; // MNT_NOWAIT
        MountInfo* mounts;
        var count = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? GetMountsIntel(out mounts, noWait) : GetMounts(out mounts, noWait);
        if (count <= 0)
        {
            throw new IOException("Bağlı birimler okunamadı.");
        }

        try
        {
            var drives = new List<DriveEntry>();
            for (var i = 0; i < count; i++)
            {
                var path = Read(mounts[i].MountPoint, 1024);
                if (IsVisible(path, mounts[i].Flags))
                {
                    drives.Add(new(Path.GetFileName(path), path));
                }
            }
            return DriveCatalog.WithSystemRoot(drives, "/");
        }
        finally
        {
            NativeMemory.Free(mounts);
        }
    }

    internal static bool IsVisible(string path, uint flags)
    {
        const uint dontBrowse = 0x00100000; // MNT_DONTBROWSE
        const string prefix = "/Volumes/";
        return (flags & dontBrowse) == 0 && path.StartsWith(prefix, StringComparison.Ordinal) &&
            path.Length > prefix.Length && !path.AsSpan(prefix.Length).Contains('/');
    }

    internal static unsafe string Read(byte* field, int length)
    {
        var bytes = new ReadOnlySpan<byte>(field, length);
        var end = bytes.IndexOf((byte)0);
        return end < 0 ? "" : Encoding.UTF8.GetString(bytes[..end]);
    }
}
