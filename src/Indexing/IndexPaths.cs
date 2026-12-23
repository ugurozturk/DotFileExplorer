using System.Text;

namespace DotFileExplorer.Indexing;

public sealed class IndexPaths
{
    public IndexPaths(string directory, IEnumerable<string> roots)
    {
        DirectoryPath = Path.GetFullPath(directory);
        Database = Path.Combine(DirectoryPath, "index.db");
        var paths = new List<string>();
        foreach (var root in roots.Where(path => !string.IsNullOrWhiteSpace(path) &&
            !path.Contains('\0') && Path.IsPathFullyQualified(path)).Select(Path.GetFullPath)
            .Select(Path.TrimEndingDirectorySeparator).OrderBy(p => p.Length))
        {
            if (!Contains(DirectoryPath, root) && !paths.Any(p => Contains(p, root))) paths.Add(root);
        }
        Roots = paths;
    }

    public string DirectoryPath { get; }
    public string Database { get; }
    public IReadOnlyList<string> Roots { get; }
    public string? RootFor(string path) => Contains(DirectoryPath, path) ? null :
        Roots.FirstOrDefault(root => Contains(root, path));

    internal static string Key(string path) => OperatingSystem.IsLinux() ? path : path.ToUpperInvariant();
    internal static string Prefix(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
    internal static bool Contains(string root, string path) =>
        Key(path) == Key(root) || Key(path).StartsWith(Prefix(Key(root)), StringComparison.Ordinal);

    internal static string Fold(string text) => text.Normalize(NormalizationForm.FormC)
        .Replace('İ', 'I').Replace('ı', 'I').ToUpperInvariant();
}
