using System.IO.Enumeration;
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
            var items = new FileSystemEnumerable<DirectoryEntry>(Path.GetFullPath(request.Path),
                (ref FileSystemEntry item) =>
                {
                    var name = item.FileName.ToString();
                    return new DirectoryEntry(name, item.ToFullPath(), item.IsDirectory)
                    {
                        DisplayName = !options.ShowExtensions && !item.IsDirectory &&
                            Path.GetFileNameWithoutExtension(name) is { Length: > 0 } stem ? stem : name
                    };
                }, new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false });

            if (!options.ShowHidden)
            {
                items.ShouldIncludePredicate = static (ref FileSystemEntry item) =>
                    item.FileName[0] != '.' && !item.IsHidden;
            }

            var entries = items.ToList();
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            entries.Sort((left, right) =>
            {
                if (options.FoldersFirst && left.IsDirectory != right.IsDirectory)
                {
                    return left.IsDirectory ? -1 : 1;
                }
                var result = comparer.Compare(left.Name, right.Name);
                if (result == 0)
                {
                    result = StringComparer.Ordinal.Compare(left.Name, right.Name);
                }
                return options.Descending ? -result : result;
            });
            return entries;
        });
    }
}
