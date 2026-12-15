using UO.Mediator.Dispatching;

namespace DotFileExplorer.Core.Browsing;

public sealed record ListingOptions(bool ShowHidden = false, bool ShowExtensions = true,
    bool Descending = false, bool FoldersFirst = true);

public sealed record ListDirectoryRequest(string Path, ListingOptions? Options = null)
    : IRequest<IReadOnlyList<DirectoryEntry>>;
