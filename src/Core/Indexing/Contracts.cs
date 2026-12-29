using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Core.Indexing;

public sealed record IndexOptions
{
    public bool Enabled { get; init; } = true;
    public bool StartAtLogin { get; init; } = true;
    public string[] Roots { get; init; } = [];
    public bool Equals(IndexOptions? other) => other != null && Enabled == other.Enabled &&
        StartAtLogin == other.StartAtLogin && Roots.SequenceEqual(other.Roots);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Enabled);
        hash.Add(StartAtLogin);
        foreach (var root in Roots) hash.Add(root);
        return hash.ToHashCode();
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Active => Enabled && Roots is { Length: > 0 };
}

public enum IndexCommand { Status, Pause, Resume, Rebuild, Refresh, Shutdown }

public sealed record IndexStatus(int Count, int Pending, bool Paused, DateTimeOffset? Verified, string? Error)
{
    public const string MonitorUnavailable = "MonitorUnavailable";
}

public interface IIndexerClient
{
    Task<IndexStatus?> SendAsync(IndexCommand command, CancellationToken cancellation = default);
}

public interface IFileSearchService
{
    Task<IReadOnlyList<DirectoryEntry>> SearchAsync(string text, bool showHidden, CancellationToken cancellation);
}
