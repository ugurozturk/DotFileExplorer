using static DotFileExplorer.Core.Browsing.MacMounts;

namespace DotFileExplorer.Updates;

internal static class MacBundle
{
    public static unsafe string Resolve(string bundle)
    {
        if (!bundle.Contains("/AppTranslocation/", StringComparison.Ordinal) || !TryGetMount(bundle, out var info))
        {
            return bundle;
        }
        return ResolveSource(bundle, Read(info.Type, 16), Read(info.MountPoint, 1024), Read(info.Source, 1024));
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
