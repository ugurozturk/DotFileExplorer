using DotFileExplorer.Core.Indexing;

namespace DotFileExplorer.Indexing;

internal interface IFileSystemMonitor : IDisposable
{
    void Start();
    string? Error { get; }
}

internal sealed class FileMonitor(IndexPaths paths, IIndexJobQueue queue) : IFileSystemMonitor
{
    private readonly List<FileSystemWatcher> watchers = [];
    public string? Error { get; private set; }

    public void Start()
    {
        Clear();
        Error = null;
        foreach (var root in paths.Roots)
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes
                };
                watchers.Add(watcher);
                watcher.Created += Changed;
                watcher.Changed += Changed;
                watcher.Deleted += (_, e) =>
                {
                    if (paths.RootFor(e.FullPath) != null) queue.Enqueue(new DeleteEntryJob(e.FullPath));
                };
                watcher.Renamed += (_, e) =>
                {
                    if (paths.RootFor(e.FullPath) != null || paths.RootFor(e.OldFullPath) != null)
                        queue.Enqueue(new RenameEntryJob(e.OldFullPath, e.FullPath));
                };
                watcher.Error += (_, _) => queue.Enqueue(new ReconcileDirectoryJob());
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
            {
                Error = "Bazı klasörler izlenemiyor. Periyodik tarama kullanılacak.";
            }
        }
    }

    private void Changed(object sender, FileSystemEventArgs e)
    {
        if (paths.RootFor(e.FullPath) != null) queue.Enqueue(new UpsertEntryJob(e.FullPath));
    }

    private void Clear()
    {
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
    }

    public void Dispose() => Clear();
}
