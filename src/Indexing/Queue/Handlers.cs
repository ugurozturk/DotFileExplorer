using DotFileExplorer.Core.Indexing;

namespace DotFileExplorer.Indexing;

internal sealed class Dispatcher : IIndexJobDispatcher
{
    private readonly Dictionary<Type, Func<IIndexJob, CancellationToken, IEnumerable<IIndexJob>>> handlers = [];

    public Dispatcher Register<T>(IIndexJobHandler<T> handler) where T : IIndexJob
    {
        handlers.Add(typeof(T), (job, token) => handler.Handle((T)job, token));
        return this;
    }

    public IEnumerable<IIndexJob> Dispatch(IIndexJob job, CancellationToken cancellation) =>
        handlers[job.GetType()](job, cancellation);
}

// Re-read the current state even for deletes. Notifications can arrive late or out of order.
internal sealed class EntryHandler(IFileSystemScanner scanner, IIndexRepository repository, IndexPaths paths) :
    IIndexJobHandler<UpsertEntryJob>, IIndexJobHandler<DeleteEntryJob>, IIndexJobHandler<RenameEntryJob>
{
    private IEnumerable<IIndexJob> Refresh(string path)
    {
        if (paths.RootFor(path) is not { } root || IndexPaths.Key(path) == IndexPaths.Key(root)) return [];
        var item = scanner.Inspect(path);
        repository.Apply(path, item);
        return item is { Folder: true } ? [new ScanDirectoryJob(path, root, item.Hidden)] : [];
    }

    public IEnumerable<IIndexJob> Handle(UpsertEntryJob job, CancellationToken cancellation) => Refresh(job.Path);
    public IEnumerable<IIndexJob> Handle(DeleteEntryJob job, CancellationToken cancellation) => Refresh(job.Path);
    public IEnumerable<IIndexJob> Handle(RenameEntryJob job, CancellationToken cancellation) =>
        [.. Refresh(job.Previous), .. Refresh(job.Path)];
}

internal sealed class DirectoryHandler(IFileSystemScanner scanner, IIndexRepository repository)
    : IIndexJobHandler<ScanDirectoryJob>
{
    public IEnumerable<IIndexJob> Handle(ScanDirectoryJob job, CancellationToken cancellation)
    {
        if (scanner.Inspect(job.Path) is not { Folder: true } current) return [];
        var items = scanner.Scan(job with { Hidden = current.Hidden }, cancellation);
        repository.ReplaceChildren(job.Path, items, cancellation);
        return items.Where(i => i.Folder).Select(i => new ScanDirectoryJob(i.Path, i.Root, i.Hidden));
    }
}

internal sealed class MaintenanceHandler(IndexPaths paths, IIndexRepository repository, IFileSystemMonitor monitor)
    : IIndexJobHandler<ReconcileDirectoryJob>, IIndexJobHandler<RebuildIndexJob>, IIndexJobHandler<OptimizeIndexJob>
{
    public IEnumerable<IIndexJob> Handle(ReconcileDirectoryJob job, CancellationToken cancellation)
    {
        monitor.Start();
        return paths.Roots.Select(root => new ScanDirectoryJob(root, root, false));
    }

    public IEnumerable<IIndexJob> Handle(RebuildIndexJob job, CancellationToken cancellation)
    {
        repository.Reset();
        return Handle(new ReconcileDirectoryJob(), cancellation);
    }

    public IEnumerable<IIndexJob> Handle(OptimizeIndexJob job, CancellationToken cancellation)
    {
        repository.Optimize();
        return [];
    }
}
