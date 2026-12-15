using UO.Mediator.Dispatching;

namespace DotFileExplorer.Core.Browsing;

public sealed class ListDirectoryHandler : IRequestHandler<ListDirectoryRequest, IReadOnlyList<DirectoryEntry>>
{
    public Task<IReadOnlyList<DirectoryEntry>> HandleAsync(ListDirectoryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run<IReadOnlyList<DirectoryEntry>>(() =>
        {
            var options = request.Options ?? new();
            var items = new DirectoryInfo(request.Path).EnumerateFileSystemInfos()
                .Where(item => options.ShowHidden || (!item.Name.StartsWith('.') &&
                    !item.Attributes.HasFlag(FileAttributes.Hidden)))
                .OrderByDescending(item => options.FoldersFirst && item is DirectoryInfo);
            var sorted = options.Descending
                ? items.ThenByDescending(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenByDescending(i => i.Name, StringComparer.Ordinal)
                : items.ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(i => i.Name, StringComparer.Ordinal);
            return sorted.Select(item => new DirectoryEntry(item.Name, item.FullName, item is DirectoryInfo)
            {
                DisplayName = !options.ShowExtensions && item is FileInfo &&
                    Path.GetFileNameWithoutExtension(item.Name) is { Length: > 0 } stem ? stem : item.Name
            }).ToArray();
        });
    }
}
