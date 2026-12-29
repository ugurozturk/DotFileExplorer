using DotFileExplorer.Core.Browsing;
using UO.Mediator.Dispatching;

namespace DotFileExplorer.Presentation;

internal sealed class FileOperationHistory
{
    private const int Limit = 50;
    private readonly List<List<TransferReceipt>> undo = [];
    private readonly List<List<TransferReceipt>> redo = [];

    public bool CanUndo => undo.Count != 0;
    public bool CanRedo => redo.Count != 0;
    public EntryTransferOperation? LastOperation(bool repeat) => (repeat ? redo : undo).LastOrDefault()?[0].Operation;

    public void InvalidateRedo() => redo.Clear();

    public void Record(List<TransferReceipt> batch, IReadOnlyList<string> overwritten)
    {
        redo.Clear();
        // A later replacement can invalidate even a byte-identical destination from a previous batch.
        foreach (var path in overwritten)
        {
            bool Affected(TransferReceipt entry) => TransferPaths.Contains(path, entry.Destination) ||
                TransferPaths.Contains(entry.Destination, path);
            foreach (var group in undo) group.RemoveAll(Affected);
            undo.RemoveAll(group => group.Count == 0);
        }
        if (batch.Count == 0) return;
        undo.Add(batch);
        if (undo.Count > Limit) undo.RemoveAt(0);
    }

    public async Task<(IReadOnlyList<TransferReceipt> Completed, string? Error)> ReplayAsync(bool repeat, IRequestDispatcher dispatcher,
        bool verify, Action<string, string> relocate)
    {
        var from = repeat ? redo : undo;
        var to = repeat ? undo : redo;
        var batch = from[^1];
        var completed = new List<TransferReceipt>();
        string? error = null;
        try
        {
            // Check the whole selection before changing any of its members.
            await Task.Run(() =>
            {
                foreach (var entry in batch)
                {
                    // RemoveCopy already validates the whole tree before deleting anything.
                    if (batch.Count > 1 || repeat || entry.Operation == EntryTransferOperation.Move)
                        entry.Validate(repeat);
                }
            });
            while (batch.Count > 0)
            {
                var entry = batch[^1];
                if (!repeat && entry.Operation == EntryTransferOperation.Copy)
                {
                    await Task.Run(entry.RemoveCopy);
                }
                else
                {
                    var request = entry.ReplayRequest(repeat, verify);
                    var result = await dispatcher.DispatchAsync(request);
                    if (result.Status != EntryTransferStatus.Completed)
                        throw new IOException(TextFormat.Format(Strings.DestinationUnavailable, result.DestinationPath));
                    if (entry.IsDirectory && entry.Operation == EntryTransferOperation.Move)
                        relocate(request.SourcePath, result.DestinationPath);
                }
                batch.RemoveAt(batch.Count - 1);
                completed.Add(entry);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.Cryptography.CryptographicException)
        {
            error = ex.Message;
        }
        if (batch.Count == 0) from.RemoveAt(from.Count - 1);
        if (completed.Count != 0) to.Add(completed);
        return (completed, error);
    }

    public string[] AffectedPaths(bool repeat) => (repeat ? redo : undo)[^1]
        .SelectMany(entry => new[] { entry.Source, entry.Destination }).ToArray();
}
