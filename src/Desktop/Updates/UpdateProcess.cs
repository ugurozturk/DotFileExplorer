using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace DotFileExplorer.Updates;

internal sealed record UpdateRequest(UpdateInstallation Installation, string Stage, string Staged, string Work,
    int ParentId);

internal static class UpdateProcess
{
    public const string ApplyArgument = "--apply-update";
    private const string ReadyVariable = "DOTFILEEXPLORER_UPDATE_READY";
    private const string ResultVariable = "DOTFILEEXPLORER_UPDATE_RESULT";
    public static string? StartupResult { get; private set; }
    public static bool CanApplyUpdates { get; private set; } = true;
    private static string? readyFile;

    public static void InitializeStartup()
    {
        readyFile = Environment.GetEnvironmentVariable(ReadyVariable);
        StartupResult = Environment.GetEnvironmentVariable(ResultVariable);
        Environment.SetEnvironmentVariable(ReadyVariable, null);
        Environment.SetEnvironmentVariable(ResultVariable, null);
        try
        {
            CleanupCompleted();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only application data directory must not prevent normal browsing.
        }
    }

    public static void DisableUpdates()
    {
        CanApplyUpdates = false;
        StartupResult = "Güncelleme için gereken uygulama verisi dizinine erişilemiyor.";
    }

    public static void MarkReady()
    {
        if (readyFile is not null)
        {
            File.WriteAllText(readyFile, "");
            readyFile = null;
        }
    }

    public static string CreateWork()
    {
        var root = Directory.CreateDirectory(UpdateInstallation.DataDirectory);
        return CreatePrivateDirectory(Path.Combine(root.FullName, Guid.NewGuid().ToString("N")));
    }

    public static async Task PrepareAndStartAsync(UpdateInstallation installation, string package, string work,
        Func<bool> canRestart, CancellationToken cancellationToken)
    {
        installation.Validate();
        var stage = CreatePrivateDirectory(Path.Combine(Path.GetDirectoryName(installation.Target)!,
            ".DotFileExplorer-update-" + Guid.NewGuid().ToString("N")));
        var started = false;
        try
        {
            var staged = await Task.Run(() => installation.StageAsync(package, stage, cancellationToken), cancellationToken);
            var helper = await Task.Run(() => installation.CopyHelperAsync(
                Directory.CreateDirectory(Path.Combine(work, "helper")).FullName, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!canRestart())
            {
                throw new InvalidOperationException("Klasör işlemleri devam ediyor. İşlemler tamamlandığında tekrar deneyin.");
            }
            var request = new UpdateRequest(installation, stage, staged, work, Environment.ProcessId);
            var requestFile = Path.Combine(work, "request.json");
            await File.WriteAllTextAsync(requestFile, JsonSerializer.Serialize(request), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!canRestart())
            {
                throw new InvalidOperationException("Klasör işlemleri devam ediyor. İşlemler tamamlandığında tekrar deneyin.");
            }
            using var process = Start(helper, work, [ApplyArgument, requestFile]);
            started = true;
        }
        finally
        {
            if (!started)
            {
                TryDeleteDirectory(stage);
            }
        }
    }

    public static int Apply(string requestFile)
    {
        var request = JsonSerializer.Deserialize<UpdateRequest>(File.ReadAllText(requestFile))
            ?? throw new InvalidDataException("Güncelleme isteği okunamadı.");
        if (Path.GetDirectoryName(request.Work) != UpdateInstallation.DataDirectory ||
            requestFile != Path.Combine(request.Work, "request.json") ||
            request.Installation != UpdateInstallation.Locate(request.Installation.Executable) ||
            Path.GetDirectoryName(request.Stage) != Path.GetDirectoryName(request.Installation.Target) ||
            !Path.GetFileName(request.Stage).StartsWith(".DotFileExplorer-update-", StringComparison.Ordinal) ||
            request.Staged != Path.Combine(request.Stage, Path.GetFileName(request.Installation.Target)))
        {
            throw new InvalidDataException("Güncelleme isteğinin kurulum konumu geçersiz.");
        }
        return ApplyRequest(request, UpdateInstallation.DataDirectory, stopIndexer: true);
    }

    internal static int ApplyRequest(UpdateRequest request, string dataDirectory, bool stopIndexer = false)
    {
        var installation = request.Installation;
        var backup = installation.IsFile ? Path.Combine(request.Stage, "previous-" + Guid.NewGuid().ToString("N") + ".exe") : request.Staged;
        var ready = Path.Combine(request.Work, "ready");
        var swapped = false;
        var preserveStage = false;
        var committed = false;
        var restartFailed = false;
        string? error = null;
        try
        {
            WaitForParent(request.ParentId);
            if (stopIndexer) Indexing.IndexManager.Client.StopAsync().GetAwaiter().GetResult();
            using (installation.AcquireLease(exclusive: true, dataDirectory))
            {
                installation.Validate();
                if (installation.IsFile)
                {
                    // ReplaceFile can move the original to backup before failing.
                    preserveStage = true;
                    try
                    {
                        File.Replace(request.Staged, installation.Target, backup);
                    }
                    catch (Exception ex) when (IsUpdateFailure(ex))
                    {
                        RecoverFailedReplacement(installation.Target, backup);
                        preserveStage = false;
                        throw;
                    }
                    preserveStage = false;
                }
                else
                {
                    InstallationSwap.ExchangeDirectories(installation.Target, request.Staged);
                }
                swapped = true;
            }
            using var updated = Start(installation.Executable, Path.GetDirectoryName(installation.Executable)!,
                [], ready, "DotFileExplorer güncellendi.");
            if (!WaitUntilReady(updated, ready))
            {
                throw new InvalidOperationException("Yeni sürüm başlatılamadı.");
            }
            committed = true;
        }
        catch (Exception ex) when (IsUpdateFailure(ex))
        {
            error = ex.Message;
            if (swapped)
            {
                try
                {
                    using var lease = installation.AcquireLease(exclusive: true, dataDirectory);
                    if (installation.IsFile)
                    {
                        File.Replace(backup, installation.Target, null);
                    }
                    else
                    {
                        InstallationSwap.ExchangeDirectories(installation.Target, request.Staged);
                    }
                    swapped = false;
                }
                catch (Exception rollbackError) when (IsUpdateFailure(rollbackError))
                {
                    error += $" Eski kurulum geri yüklenemedi. Yedek: {backup}. {rollbackError.Message}";
                }
            }
        }
        finally
        {
            if (!preserveStage && (committed || !swapped))
            {
                TryDeleteDirectory(request.Stage);
            }
            if (error is not null)
            {
                try
                {
                    using var restarted = Start(installation.Executable, Path.GetDirectoryName(installation.Executable)!,
                        [], result: $"Güncelleme başarısız: {error}");
                }
                catch (Exception ex) when (IsUpdateFailure(ex))
                {
                    File.WriteAllText(Path.Combine(request.Work, "error.txt"), $"{error}\n{ex.Message}");
                    restartFailed = true;
                }
            }
            if (!restartFailed)
            {
                File.WriteAllText(Path.Combine(request.Work, "finished"), "");
            }
        }
        return committed ? 0 : 1;
    }

    internal static void RecoverFailedReplacement(string target, string backup)
    {
        if (!File.Exists(target))
        {
            File.Move(backup, target);
        }
        else if (File.Exists(backup))
        {
            throw new IOException($"Kurulum değiştirilemedi. Yedek korundu: {backup}");
        }
    }

    private static void WaitForParent(int id)
    {
        try
        {
            using var parent = Process.GetProcessById(id);
            if (!parent.WaitForExit(60000))
            {
                throw new IOException("Uygulamanın kapanması beklenirken zaman aşımı oluştu.");
            }
        }
        catch (ArgumentException)
        {
            // The parent has already exited.
        }
    }

    internal static bool WaitUntilReady(Process process, string ready)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (File.Exists(ready))
            {
                return true;
            }
            if (process.WaitForExit(100))
            {
                return File.Exists(ready);
            }
        }
        if (!process.HasExited && !File.Exists(ready))
        {
            process.Kill();
            process.WaitForExit();
            return false;
        }
        return File.Exists(ready);
    }

    private static Process Start(string executable, string directory, string[] arguments, string? ready = null, string? result = null)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        if (ready is not null)
        {
            info.Environment[ReadyVariable] = ready;
        }
        if (result is not null)
        {
            info.Environment[ResultVariable] = result;
        }
        return Process.Start(info) ?? throw new IOException("Uygulama başlatılamadı.");
    }

    public static bool IsUpdateFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidOperationException or
            Win32Exception or HttpRequestException or JsonException or NotSupportedException or EntryPointNotFoundException
            or DllNotFoundException or OperationCanceledException or InvalidDataException;

    private static string CreatePrivateDirectory(string path) => OperatingSystem.IsWindows()
        ? Directory.CreateDirectory(path).FullName
        : Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;

    private static void CleanupCompleted()
    {
        if (!Directory.Exists(UpdateInstallation.DataDirectory))
        {
            return;
        }
        foreach (var directory in Directory.EnumerateDirectories(UpdateInstallation.DataDirectory))
        {
            if (File.Exists(Path.Combine(directory, "finished")))
            {
                TryDeleteDirectory(directory);
            }
        }
    }

    public static void TryDeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporary files can still be held by the updater process on Windows.
        }
    }
}
