using DotFileExplorer.Core.Indexing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DotFileExplorer.Indexing;

public static class IndexServices
{
    public static IServiceCollection AddIndexing(this IServiceCollection services, IndexPaths paths) => services
        .AddSingleton(paths)
        .AddSingleton<IIndexJobQueue, JobQueue>()
        .AddSingleton<IIndexRepository, SqliteIndex>()
        .AddSingleton<IFileSystemMonitor, FileMonitor>()
        .AddSingleton<IFileSystemScanner, Scanner>()
        .AddSingleton<EntryHandler>()
        .AddSingleton<DirectoryHandler>()
        .AddSingleton<MaintenanceHandler>()
        .AddSingleton<IIndexJobDispatcher>(provider =>
        {
            var entry = provider.GetRequiredService<EntryHandler>();
            var maintenance = provider.GetRequiredService<MaintenanceHandler>();
            return new Dispatcher()
                .Register<UpsertEntryJob>(entry)
                .Register<DeleteEntryJob>(entry)
                .Register<RenameEntryJob>(entry)
                .Register<ScanDirectoryJob>(provider.GetRequiredService<DirectoryHandler>())
                .Register<ReconcileDirectoryJob>(maintenance)
                .Register<RebuildIndexJob>(maintenance)
                .Register<OptimizeIndexJob>(maintenance);
        })
        .AddSingleton<IIndexWorker, IndexWorker>();
}

public interface IIndexWorker
{
    void Prune();
    Task RunAsync(CancellationToken cancellation);
    IndexStatus Control(IndexCommand command);
}

internal sealed class IndexWorker(IIndexJobQueue queue, IIndexJobDispatcher dispatcher,
    IIndexRepository repository, IFileSystemMonitor monitor) : IIndexWorker
{
    private volatile int active;
    private volatile string? error;
    private readonly Lock gate = new();
    private TaskCompletionSource? resume;
    private DateTimeOffset? verified;

    public IndexStatus Control(IndexCommand command)
    {
        lock (gate)
        {
            switch (command)
            {
                case IndexCommand.Pause:
                    resume ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                    break;
                case IndexCommand.Resume:
                    resume?.TrySetResult();
                    resume = null;
                    break;
                case IndexCommand.Rebuild: queue.Enqueue(new RebuildIndexJob()); break;
                case IndexCommand.Refresh: queue.Enqueue(new ReconcileDirectoryJob()); break;
            }
            return new(repository.Count, queue.Count + active, resume != null, verified, error ?? monitor.Error);
        }
    }

    // Initialization removes roots that were unselected while indexing was disabled.
    public void Prune() => repository.Initialize();

    public async Task RunAsync(CancellationToken cancellation)
    {
        repository.Initialize();
        lock (gate) { verified = repository.LastVerified; }
        queue.Enqueue(new ReconcileDirectoryJob());
        using var timer = new Timer(_ => queue.Enqueue(new ReconcileDirectoryJob()), null,
            TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30));
        while (true)
        {
            var job = await queue.ReadAsync(cancellation).ConfigureAwait(false);
            active = 1;
            var full = job is ReconcileDirectoryJob or RebuildIndexJob;
            if (full) error = null;
            await ProcessTreeAsync(job, cancellation).ConfigureAwait(false);
            if (full && error == null && monitor.Error == null)
            {
                var now = DateTimeOffset.UtcNow;
                repository.Verified(now);
                lock (gate) { verified = now; }
                queue.Enqueue(new OptimizeIndexJob());
            }
            active = 0;
        }
    }

    // Keep traversal continuations outside the bounded event channel. A sole consumer
    // must never block waiting for space to enqueue its own children.
    private async Task ProcessTreeAsync(IIndexJob root, CancellationToken cancellation)
    {
        var stack = new Stack<IEnumerator<IIndexJob>>();
        stack.Push(Enumerable.Repeat(root, 1).GetEnumerator());
        try
        {
            while (stack.TryPeek(out var cursor))
            {
                if (!cursor.MoveNext())
                {
                    cursor.Dispose();
                    stack.Pop();
                    continue;
                }
                for (var i = 0; i < 8 && queue.TryReadLive(out var live); i++)
                {
                    foreach (var child in await RunJobAsync(live!, cancellation).ConfigureAwait(false))
                        queue.Enqueue(child);
                }
                var next = await RunJobAsync(cursor.Current, cancellation).ConfigureAwait(false);
                stack.Push(next.GetEnumerator());
            }
        }
        finally
        {
            foreach (var cursor in stack) cursor.Dispose();
        }
    }

    private async Task<IEnumerable<IIndexJob>> RunJobAsync(IIndexJob job, CancellationToken cancellation)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            Task? wait;
            lock (gate) { wait = resume?.Task; }
            if (wait != null) await wait.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return dispatcher.Dispatch(job, cancellation);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
            {
                if (attempt == 3 || ex is UnauthorizedAccessException or DirectoryNotFoundException or FileNotFoundException)
                {
                    error = $"{job.GetType().Name} • {ex.GetType().Name}";
                    try { repository.RecordFailure(error); }
                    catch (SqliteException) { /* Storage itself may be unavailable. */ }
                    return [];
                }
                await Task.Delay(100 * attempt, cancellation).ConfigureAwait(false);
            }
        }
    }
}
