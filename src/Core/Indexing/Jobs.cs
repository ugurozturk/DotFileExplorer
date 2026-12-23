namespace DotFileExplorer.Core.Indexing;

public enum Priority { Live, Normal, Maintenance }
public interface IIndexJob
{
    Priority Priority => Priority.Live;
}

public sealed record UpsertEntryJob(string Path) : IIndexJob;
public sealed record DeleteEntryJob(string Path) : IIndexJob;
public sealed record RenameEntryJob(string Previous, string Path) : IIndexJob;
public sealed record ScanDirectoryJob(string Path, string Root, bool Hidden) : IIndexJob
{
    public Priority Priority => Priority.Normal;
}

public sealed record ReconcileDirectoryJob : IIndexJob
{
    public Priority Priority => Priority.Maintenance;
}

public sealed record RebuildIndexJob : IIndexJob
{
    public Priority Priority => Priority.Maintenance;
}

public sealed record OptimizeIndexJob : IIndexJob
{
    public Priority Priority => Priority.Maintenance;
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "Represents a FIFO job queue.")]
public interface IIndexJobQueue
{
    int Count { get; }
    bool TryReadLive(out IIndexJob? job);
    void Enqueue(IIndexJob job);
    ValueTask<IIndexJob> ReadAsync(CancellationToken cancellation);
}

public interface IIndexJobHandler<in T> where T : IIndexJob
{
    IEnumerable<IIndexJob> Handle(T job, CancellationToken cancellation);
}

public interface IIndexJobDispatcher
{
    IEnumerable<IIndexJob> Dispatch(IIndexJob job, CancellationToken cancellation);
}
