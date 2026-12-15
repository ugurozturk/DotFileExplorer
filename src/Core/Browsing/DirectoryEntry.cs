namespace DotFileExplorer.Core.Browsing;

public sealed record DirectoryEntry(string Name, string FullPath, bool IsDirectory)
{
    public string DisplayName { get; init; } = Name;
}
