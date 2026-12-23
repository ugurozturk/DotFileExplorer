using System.Runtime.InteropServices;
using System.Text;

namespace DotFileExplorer.Updates;

internal static partial class MacBundle
{
    // Darwin's 64-bit struct statfs (sys/mount.h), shared by arm64 and x86_64.
    [StructLayout(LayoutKind.Explicit, Size = 2168)]
    private unsafe struct MountInfo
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

    private static bool TryGetMount(string path, out MountInfo info) =>
        (RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? StatFsIntel(path, out info) : StatFs(path, out info)) == 0;

    public static unsafe string Resolve(string bundle)
    {
        if (!bundle.Contains("/AppTranslocation/", StringComparison.Ordinal) || !TryGetMount(bundle, out var info))
        {
            return bundle;
        }
        return ResolveSource(bundle, Read(info.Type, 16), Read(info.MountPoint, 1024), Read(info.Source, 1024));

        static string Read(byte* field, int length)
        {
            var bytes = new ReadOnlySpan<byte>(field, length);
            var end = bytes.IndexOf((byte)0);
            return end < 0 ? "" : Encoding.UTF8.GetString(bytes[..end]);
        }
    }

    internal static string ResolveSource(string bundle, string type, string mountPoint, string source)
    {
        // Only follow the exact bundle exposed by this translocation, never a same-named app elsewhere.
        if (type != "nullfs" || !mountPoint.Contains("/AppTranslocation/", StringComparison.Ordinal) ||
            bundle != Path.Combine(mountPoint, "d", Path.GetFileName(bundle)) ||
            !Path.IsPathFullyQualified(source) || Path.GetFileName(source) != Path.GetFileName(bundle) ||
            !File.Exists(Path.Combine(source, "Contents", "Info.plist")) ||
            !File.Exists(Path.Combine(source, "Contents", "MacOS", "DotFileExplorer")))
        {
            return bundle;
        }
        return source;
    }

    public static void EnsureWritableVolume(string bundle)
    {
        const uint readOnly = 1; // MNT_RDONLY
        if (TryGetMount(bundle, out var info) && (info.Flags & readOnly) != 0)
        {
            throw new InvalidOperationException("Uygulama salt okunur bir konumda çalışıyor. DotFileExplorer’ı kapatın, " +
                "Finder’da Uygulamalar klasörüne kopyalayın ve oradan açın.");
        }
    }
}
