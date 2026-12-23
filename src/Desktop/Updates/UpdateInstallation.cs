using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DotFileExplorer.Updates;

internal sealed record UpdateInstallation(string Target, string ExecutableRelativePath)
{
    internal const string LinuxManifest = ".dotfileexplorer-install";
    public bool IsFile => ExecutableRelativePath.Length == 0;
    public string Executable => IsFile ? Target : Path.Combine(Target, ExecutableRelativePath);

    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty assembly location identifies a single-file Windows release.")]
    public static UpdateInstallation? Locate(string? executable)
    {
        if (string.IsNullOrEmpty(executable))
        {
            return null;
        }
        executable = Path.GetFullPath(executable);
        var directory = Path.GetDirectoryName(executable)!;
        if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(typeof(UpdateInstallation).Assembly.Location) &&
            Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new(executable, "");
        }
        if (OperatingSystem.IsMacOS() && Path.GetFileName(executable) == "DotFileExplorer" &&
            Path.GetFileName(directory) == "MacOS" && Directory.GetParent(directory) is { Name: "Contents" } contents &&
            contents.Parent is { } bundle && bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(contents.FullName, "Info.plist")))
        {
            return new(MacBundle.Resolve(bundle.FullName), "Contents/MacOS/DotFileExplorer");
        }
        if (OperatingSystem.IsLinux() && Path.GetFileName(executable) == "DotFileExplorer" &&
            File.Exists(Path.Combine(directory, LinuxManifest)))
        {
            return new(directory, "DotFileExplorer");
        }
        return null;
    }

    public static string DataDirectory => ResolveDataDirectory(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create));

    internal static string ResolveDataDirectory(string root)
    {
        if (!Path.IsPathFullyQualified(root))
        {
            throw new IOException("Uygulama verisi dizini belirlenemedi.");
        }
        return Path.GetFullPath(Path.Combine(root, "DotFileExplorer", "Updates"));
    }

    internal static bool IsLeaseConflict(IOException error)
    {
        // FileStream reports ERROR_SHARING_VIOLATION on Windows and EWOULDBLOCK on Unix.
        return OperatingSystem.IsWindows() ? error.HResult == unchecked((int)0x80070020)
            : error.HResult == (OperatingSystem.IsMacOS() ? 35 : 11);
    }

    // Normal instances share the lock. The helper must acquire it exclusively before replacing an installation.
    public FileStream AcquireLease(bool exclusive, string? dataDirectory = null)
    {
        var path = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? Target.ToUpperInvariant() : Target;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        dataDirectory ??= DataDirectory;
        Directory.CreateDirectory(dataDirectory);
        var leasePath = Path.Combine(dataDirectory, key + ".lock");
        return new FileStream(leasePath, FileMode.OpenOrCreate, exclusive ? FileAccess.ReadWrite : FileAccess.Read,
            exclusive ? FileShare.None : FileShare.Read);
    }

    public void Validate()
    {
        if (Path.GetDirectoryName(Target) is null || !File.Exists(Executable) ||
            File.GetAttributes(Target).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(Executable).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("Kurulum konumu güncellenemiyor.");
        }
        if (OperatingSystem.IsLinux())
        {
            ValidateLinuxDirectory(Target);
        }
    }

    internal static void ValidateLinuxDirectory(string directory)
    {
        var expected = File.ReadAllLines(Path.Combine(directory, LinuxManifest))
            .Select(path => path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path)
            .ToHashSet(StringComparer.Ordinal);
        // Extra files (including symlinks) must never be removed with the old installation.
        if (!MatchesManifest(directory, expected))
        {
            throw new InvalidOperationException("Kurulum klasöründe paket dışı dosyalar var. Güncellemeyi elle kurun.");
        }
    }

    private static bool MatchesManifest(string directory, HashSet<string> expected)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }
            if (Directory.Exists(path))
            {
                var prefix = Path.GetFileName(path) + "/";
                var children = expected.Where(file => file.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(file => file[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
                if (children.Count == 0 || !MatchesManifest(path, children))
                {
                    return false;
                }
                expected.RemoveWhere(file => file.StartsWith(prefix, StringComparison.Ordinal));
            }
            else if (!expected.Remove(Path.GetFileName(path)))
            {
                return false;
            }
        }
        return expected.Count == 0;
    }

    public async Task<string> StageAsync(string package, string stage, CancellationToken cancellationToken)
    {
        var staged = Path.Combine(stage, Path.GetFileName(Target));
        if (IsFile)
        {
            File.Copy(package, staged);
        }
        else if (OperatingSystem.IsMacOS())
        {
            var mount = Path.Combine(stage, "mount");
            Directory.CreateDirectory(mount);
            await RunToolAsync("/usr/bin/hdiutil", ["attach", "-readonly", "-nobrowse", "-mountpoint", mount, package],
                CancellationToken.None).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RunToolAsync("/usr/bin/ditto", [Path.Combine(mount, "DotFileExplorer.app"), staged],
                    cancellationToken).ConfigureAwait(false);
                await RunToolAsync("/usr/bin/codesign", ["--verify", "--deep", "--strict", staged],
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await RunToolAsync("/usr/bin/hdiutil", ["detach", mount], CancellationToken.None).ConfigureAwait(false);
            }
        }
        else
        {
            var extracted = Path.Combine(stage, "extracted");
            Directory.CreateDirectory(extracted);
            ExtractLinuxPackage(package, extracted, cancellationToken);
            Directory.Move(Path.Combine(extracted, "DotFileExplorer-linux-x64"), staged);
            ValidateLinuxDirectory(staged);
        }
        var executable = IsFile ? staged : Path.Combine(staged, ExecutableRelativePath);
        if (!File.Exists(executable))
        {
            throw new InvalidDataException("Güncelleme paketinde çalıştırılabilir dosya bulunamadı.");
        }
        return staged;
    }

    internal static void ExtractLinuxPackage(string package, string destination, CancellationToken cancellationToken)
    {
        using var file = File.OpenRead(package);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        while (reader.GetNextEntry() is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(Path.Combine(destination, entry.Name));
            if (!path.StartsWith(root + "DotFileExplorer-linux-x64/", StringComparison.Ordinal) &&
                path != root + "DotFileExplorer-linux-x64")
            {
                throw new InvalidDataException("Arşivde geçersiz dosya yolu var.");
            }
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(path);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path, overwrite: false);
            }
            else
            {
                throw new InvalidDataException("Arşivde desteklenmeyen dosya türü var.");
            }
        }
    }

    public async Task<string> CopyHelperAsync(string work, CancellationToken cancellationToken)
    {
        var copy = Path.Combine(work, Path.GetFileName(Target));
        if (IsFile)
        {
            File.Copy(Target, copy);
            return copy;
        }
        await RunToolAsync(OperatingSystem.IsMacOS() ? "/usr/bin/ditto" : "/bin/cp",
            OperatingSystem.IsMacOS() ? [Target, copy] : ["-a", Target, copy], cancellationToken).ConfigureAwait(false);
        return Path.Combine(copy, ExecutableRelativePath);
    }

    private static async Task RunToolAsync(string executable, string[] arguments, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(executable) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        using var process = Process.Start(info) ?? throw new IOException("Güncelleme aracı başlatılamadı.");
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        // Finish mount/copy operations before removing their temporary directories.
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await output.ConfigureAwait(false);
        var error = await errors.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new IOException($"Güncelleme aracı başarısız: {error.Trim()}");
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}

internal static partial class InstallationSwap
{
    public static void ExchangeDirectories(string target, string staged)
    {
        const uint exchange = 2;
        const int atCurrentWorkingDirectory = -100;
        var result = OperatingSystem.IsMacOS()
            ? RenameMac(target, staged, exchange)
            : RenameLinux(atCurrentWorkingDirectory, target, atCurrentWorkingDirectory, staged, exchange);
        if (result != 0)
        {
            throw new IOException("Kurulum değiştirilemedi.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    [LibraryImport("libc", EntryPoint = "renamex_np", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameMac(string first, string second, uint flags);

    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameLinux(int firstDirectory, string first, int secondDirectory, string second, uint flags);
}
