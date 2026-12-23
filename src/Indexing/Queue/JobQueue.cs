using System.Threading.Channels;
using DotFileExplorer.Core.Indexing;

namespace DotFileExplorer.Indexing;

internal sealed class JobQueue(int capacity = 4096) : IIndexJobQueue
{
    private readonly Lock gate = new();
    private readonly HashSet<IIndexJob> pending = [];
    private readonly Channel<IIndexJob>[] lanes = [
        Channel.CreateBounded<IIndexJob>(capacity),
        Channel.CreateBounded<IIndexJob>(capacity),
        Channel.CreateBounded<IIndexJob>(4)
    ];
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private int liveReads;
    private int normalReads;

    public int Count { get { lock (gate) { return pending.Count; } } }

    public void Enqueue(IIndexJob job)
    {
        lock (gate)
        {
            if (pending.Contains(job)) return;
            if (!lanes[(int)job.Priority].Writer.TryWrite(job))
            {
                // Watcher callbacks cannot wait for space. Recover lost events in a full pass.
                job = new ReconcileDirectoryJob();
                if (pending.Contains(job) || !lanes[(int)job.Priority].Writer.TryWrite(job)) return;
            }
            pending.Add(job);
            wake.Writer.TryWrite(true);
        }
    }

    private bool Take(Priority priority, out IIndexJob? job)
    {
        if (!lanes[(int)priority].Reader.TryRead(out job)) return false;
        pending.Remove(job);
        return true;
    }

    public bool TryReadLive(out IIndexJob? job)
    {
        lock (gate) { return Take(Priority.Live, out job); }
    }

    public async ValueTask<IIndexJob> ReadAsync(CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (liveReads < 8 && Take(Priority.Live, out var live))
                {
                    liveReads++;
                    return live!;
                }
                liveReads = 0;
                if (normalReads < 4 && Take(Priority.Normal, out var normal))
                {
                    normalReads++;
                    return normal!;
                }
                normalReads = 0;
                if (Take(Priority.Maintenance, out var job) || Take(Priority.Normal, out job)
                    || Take(Priority.Live, out job)) return job!;
            }
            await wake.Reader.ReadAsync(cancellation).ConfigureAwait(false);
        }
    }
}
