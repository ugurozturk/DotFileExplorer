using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotFileExplorer.Core.Indexing;
using DotFileExplorer.Indexing;
using Microsoft.Extensions.DependencyInjection;

namespace DotFileExplorer.Indexer;

public sealed class IndexerHost(IndexPaths paths) : IIndexerClient
{
    private const byte Version = 1;
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private readonly string pipe = "dotfileexplorer-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paths.DirectoryPath)))[..24];
    private readonly string lease = Path.Combine(paths.DirectoryPath, "worker.lock");

    public async Task<IndexStatus?> SendAsync(IndexCommand command, CancellationToken cancellation = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(2000);
        try
        {
            await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, Options);
            await client.ConnectAsync(350, deadline.Token).ConfigureAwait(false);
            await client.WriteAsync(new byte[] { Version, (byte)command }, deadline.Token).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<IndexStatus>(client, cancellationToken: deadline.Token)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or TimeoutException or JsonException or UnauthorizedAccessException ||
            e is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task StopAsync()
    {
        if (!File.Exists(lease)) return;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                using var check = Acquire();
                return;
            }
            catch (IOException)
            {
                if (attempt % 10 == 0) await SendAsync(IndexCommand.Shutdown).ConfigureAwait(false);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        throw new IOException("İndeksleme servisi durdurulamadı.");
    }

    private FileStream Acquire() => File.Open(lease, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public void Prune()
    {
        if (!File.Exists(paths.Database)) return;
        using var owner = Acquire();
        using var services = new ServiceCollection().AddIndexing(paths).BuildServiceProvider();
        services.GetRequiredService<IIndexWorker>().Prune();
    }

    public async Task RunAsync(CancellationToken cancellation = default)
    {
        Directory.CreateDirectory(paths.DirectoryPath);
        FileStream owner;
        try { owner = Acquire(); }
        catch (IOException) { return; }
        using var leaseHandle = owner;
        using var services = new ServiceCollection().AddIndexing(paths).BuildServiceProvider();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var worker = services.GetRequiredService<IIndexWorker>();
        var work = Task.Run(() => worker.RunAsync(lifetime.Token), lifetime.Token);
        var commands = ListenAsync(worker, lifetime.Token);
        await Task.WhenAny(work, commands).ConfigureAwait(false);
        await lifetime.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(work, commands).ConfigureAwait(false); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task ListenAsync(IIndexWorker worker, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            await using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, Options);
            await server.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(2000);
            try
            {
                var request = new byte[2];
                await server.ReadExactlyAsync(request, deadline.Token).ConfigureAwait(false);
                if (request[0] != Version) continue;
                var command = (IndexCommand)request[1];
                await JsonSerializer.SerializeAsync(server, worker.Control(command), cancellationToken: deadline.Token)
                    .ConfigureAwait(false);
                if (command == IndexCommand.Shutdown) return;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // A disconnected client must not terminate the worker.
            }
        }
    }
}
