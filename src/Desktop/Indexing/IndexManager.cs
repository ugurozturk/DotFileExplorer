using System.ComponentModel;
using System.Diagnostics;
using DotFileExplorer.Core.Indexing;
using DotFileExplorer.Indexer;
using DotFileExplorer.Presentation;
using Microsoft.Data.Sqlite;

namespace DotFileExplorer.Indexing;

internal static class IndexManager
{
    internal static string ErrorMessage(string error) => error switch
    {
        IndexStatus.MonitorUnavailable or "Bazı klasörler izlenemiyor. Periyodik tarama kullanılacak." => Strings.MonitorUnavailable,
        _ => error
    };

    internal static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "DotFileExplorer");

    internal static IndexPaths Paths(IndexOptions options) => new(Path.Combine(Data, "Index"), options.Roots);
    internal static IndexerHost Client { get; } = new(Paths(new()));

    internal static bool IsFailure(Exception e) => e is IOException or UnauthorizedAccessException
        or InvalidOperationException or TimeoutException or Win32Exception or SqliteException or NotSupportedException;

    internal static int Run(bool prune)
    {
        try
        {
            var settings = new JsonSettingsService(Data).Load();
            var host = new IndexerHost(Paths(settings.Index));
            if (prune) host.Prune();
            else if (settings.Index.Active) host.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception e) when (IsFailure(e)) { return 1; }
    }

    private static Process Start(string argument = "--indexer") => Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, CreateNoWindow = true, ArgumentList = { argument }
    }) ?? throw new IOException(Strings.ServiceStartFailed);

    internal static async Task EnsureAsync(IndexOptions options)
    {
        if (!options.Active || await Client.SendAsync(IndexCommand.Status) != null) return;
        using var process = Start();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (await Client.SendAsync(IndexCommand.Status) != null) return;
            await Task.Delay(100);
        }
        throw new IOException(Strings.ServiceStartFailed);
    }

    internal static async Task ConfigureAsync(IndexOptions options)
    {
        await Client.StopAsync();
        if (!options.Active && File.Exists(Paths(options).Database))
        {
            using var cleanup = Start("--prune-index");
            await cleanup.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if (cleanup.ExitCode != 0) throw new IOException(Strings.PruneFailed);
        }
        else await EnsureAsync(options);
        await LoginRegistration.SetAsync(options.Active && options.StartAtLogin, Environment.ProcessPath!);
    }
}
