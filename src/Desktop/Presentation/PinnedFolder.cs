namespace DotFileExplorer.Presentation;

public sealed record PinnedFolder(string FullPath)
{
    public string Name => Path.GetFileName(FullPath) is { Length: > 0 } name ? name : FullPath;

    internal static StringComparer PathComparer { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    internal static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return null;
        }
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<PinnedFolder> Load(IReadOnlyList<string>? paths)
    {
        paths ??= new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify)
        };
        return Array.AsReadOnly(paths.Select(NormalizePath).OfType<string>().Distinct(PathComparer)
            .Select(path => new PinnedFolder(path)).ToArray());
    }
}
