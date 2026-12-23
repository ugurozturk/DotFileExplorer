using DotFileExplorer.Core.Indexing;
using DotFileExplorer.Indexer;
using DotFileExplorer.Indexing;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class IndexingTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory().FullName;
    private readonly IndexPaths paths;
    private readonly string root;
    private readonly FileSearch search;

    public IndexingTests()
    {
        root = Directory.CreateDirectory(Path.Combine(temp, "root")).FullName;
        paths = new IndexPaths(Path.Combine(temp, "data"), [Path.Combine(root, "nested"), root, root]);
        search = new FileSearch(paths);
    }

    public void Dispose() => Directory.Delete(temp, true);

    [Fact]
    public async Task BoundedQueueCoalescesAndRecoversOverflow()
    {
        var jobs = new JobQueue(1);
        jobs.Enqueue(new OptimizeIndexJob());
        var change = new UpsertEntryJob("one");
        jobs.Enqueue(change);
        jobs.Enqueue(change);
        Assert.Equal(2, jobs.Count);
        jobs.Enqueue(new UpsertEntryJob("two"));
        Assert.Equal(change, await jobs.ReadAsync(default));
        Assert.IsType<OptimizeIndexJob>(await jobs.ReadAsync(default));
        Assert.IsType<ReconcileDirectoryJob>(await jobs.ReadAsync(default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await jobs.ReadAsync(cancelled.Token));
    }

    [Fact]
    public async Task PersistentSearchRespectsRootsHiddenNamesAndRanking()
    {
        Assert.Single(paths.Roots);
        Assert.Null(paths.RootFor(root + "-sibling"));
        Assert.Null(paths.RootFor(paths.Database));
        using (var store = new SqliteIndex(paths))
        {
            store.Initialize();
            var names = new[] { "KİTAP", "kitap.txt", "bir-kıtap", "e\u0301cole", ".kitap", "100%[a]" };
            store.ReplaceChildren(root, names.Select(n => new Item(Path.Combine(root, n), root, false,
                n.StartsWith('.'))).ToList(), default);
        }
        Assert.Equal(["KİTAP", "kitap.txt", "bir-kıtap"],
            (await search.SearchAsync("kitap", false, default)).Select(e => e.Name));
        Assert.Equal(4, (await search.SearchAsync("İTA", true, default)).Count);
        Assert.Equal(2, (await search.SearchAsync("ki", true, default)).Count);
        Assert.Single(await search.SearchAsync("éco", false, default));
        Assert.Single(await search.SearchAsync("%[a", false, default));
        var other = new IndexPaths(paths.DirectoryPath, [temp]);
        Assert.Empty(await new FileSearch(other).SearchAsync("kitap", true, default));
        using var cleared = new SqliteIndex(other);
        cleared.Initialize();
        Assert.Equal(0, cleared.Count);
    }

    [Fact]
    public async Task LargeIndexLimitsAndRanksResults()
    {
        using var store = new SqliteIndex(paths);
        store.Initialize();
        var items = Enumerable.Range(0, 100_000)
            .Select(i => new Item(Path.Combine(root, $"proje-{i:D6}.txt"), root, false, false)).ToArray();
        store.ReplaceChildren(root, items, default);
        Assert.Equal(100_000, store.Count);
        foreach (var term in new[] { "proje", "je-043", "pr", "043210" })
        {
            var first = await search.SearchAsync(term, false, default);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var hits = await search.SearchAsync(term, false, default);
            timer.Stop();
            Console.WriteLine($"Warm search {term}: {timer.Elapsed.TotalMilliseconds:F2} ms");
            Assert.Equal(first, hits);
            Assert.Equal(term == "043210" ? 1 : 100, hits.Count);
        }
    }

    [Fact]
    public async Task MaintenanceMakesProgressDuringContinuousEvents()
    {
        var jobs = new JobQueue();
        jobs.Enqueue(new ReconcileDirectoryJob());
        for (var i = 0; i < 50; i++)
        {
            jobs.Enqueue(new UpsertEntryJob($"file-{i}"));
            jobs.Enqueue(new ScanDirectoryJob($"folder-{i}", root, false));
            if (await jobs.ReadAsync(default) is ReconcileDirectoryJob) return;
        }
        Assert.Fail("Maintenance was starved.");
    }

    [Fact]
    public async Task LateDeleteKeepsRecreatedFileAndRemovalPreservesSibling()
    {
        using var store = new SqliteIndex(paths);
        store.Initialize();
        var handler = new EntryHandler(new Scanner(paths), store, paths);
        var first = Path.Combine(root, "data");
        var sibling = Path.Combine(root, "data-long");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(sibling);
        var file = Path.Combine(first, "child.txt");
        var other = Path.Combine(sibling, "child.txt");
        File.WriteAllText(file, "");
        File.WriteAllText(other, "");
        handler.Handle(new DeleteEntryJob(file), default);
        handler.Handle(new UpsertEntryJob(other), default);
        Assert.Equal(2, store.Count);
        Directory.Delete(first, true);
        handler.Handle(new DeleteEntryJob(first), default);
        Assert.Equal(other, Assert.Single(await search.SearchAsync("child", true, default)).FullPath);
    }

    [Fact]
    public void WindowsLoginTaskUsesInteractiveAccountAndEscapesPath()
    {
        const string path = @"C:\Files & Tools\DotFileExplorer.exe";
        var task = System.Xml.Linq.XDocument.Parse(LoginRegistration.WindowsTask("test-user", path));
        string Value(string field) => task.Descendants().Single(e => e.Name.LocalName == field).Value;
        Assert.Equal(path, Value("Command"));
        Assert.Equal("--indexer", Value("Arguments"));
        Assert.Equal("InteractiveToken", Value("LogonType"));
        Assert.Equal("LeastPrivilege", Value("RunLevel"));
        Assert.Equal("PT0S", Value("ExecutionTimeLimit"));
    }

    [Fact]
    public async Task InaccessibleRootKeepsPreviousIndex()
    {
        using (var store = new SqliteIndex(paths))
        {
            store.Initialize();
            store.Apply(root, new Item(Path.Combine(root, "cached.txt"), root, false, false));
        }
        Directory.Delete(root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var host = new IndexerHost(paths);
        var task = host.RunAsync(timeout.Token);
        try
        {
            await UntilAsync(async () => (await host.SendAsync(IndexCommand.Status, timeout.Token)) is
                { Pending: 0, Error: not null, Verified: null }, timeout.Token);
            Assert.Single(await search.SearchAsync("cached", false, timeout.Token));
        }
        finally
        {
            await timeout.CancelAsync();
            await task;
        }
    }

    private static async Task UntilAsync(Func<Task<bool>> ready, CancellationToken token)
    {
        while (!await ready()) await Task.Delay(50, token);
    }

    [Fact]
    public async Task HostTracksChangesWithoutDesktopAndHandlesPauseRebuildAndRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var folder = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        File.WriteAllText(Path.Combine(folder, "original.txt"), "");
        var hidden = Directory.CreateDirectory(Path.Combine(root, ".hidden")).FullName;
        File.WriteAllText(Path.Combine(hidden, "secret.txt"), "");
        var host = new IndexerHost(paths);
        var task = host.RunAsync(token);
        try
        {
            await UntilAsync(async () => (await host.SendAsync(IndexCommand.Status, token))?.Verified != null, token);
            await host.RunAsync(token).WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.Empty(await search.SearchAsync("secret", false, token));
            Assert.Single(await search.SearchAsync("secret", true, token));
            Assert.True((await host.SendAsync(IndexCommand.Pause, token))?.Paused);
            var renamed = Path.Combine(root, "new-name");
            Directory.Move(folder, renamed);
            Assert.False((await host.SendAsync(IndexCommand.Resume, token))?.Paused);
            var file = Path.Combine(renamed, "original.txt");
            await UntilAsync(async () => (await search.SearchAsync("original", true, token)) is [var entry]
                && entry.FullPath == file, token);
            File.Delete(file);
            await UntilAsync(async () => (await search.SearchAsync("original", true, token)).Count == 0, token);
            File.WriteAllText(Path.Combine(root, "added.txt"), "");
            await UntilAsync(async () => (await search.SearchAsync("added", true, token)).Count == 1, token);
            await host.SendAsync(IndexCommand.Rebuild, token);
            await UntilAsync(async () => (await host.SendAsync(IndexCommand.Status, token)) is
                { Count: 4, Pending: 0, Error: null }, token);
            await host.StopAsync();
            await task;
            File.Delete(Path.Combine(root, "added.txt"));
            Assert.Single(await search.SearchAsync("added", true, token));
            task = host.RunAsync(token);
            await UntilAsync(async () => (await search.SearchAsync("added", true, token)).Count == 0, token);
        }
        finally
        {
            await timeout.CancelAsync();
            await task;
        }
    }
}
