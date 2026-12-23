using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotFileExplorer.Presentation;
using DotFileExplorer.Updates;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("dotfileexplorer-tests-").FullName;
    private const string Asset = "DotFileExplorer-win-x64.exe";

    [Fact]
    public void MacTranslocationUsesOnlyTheMountedOriginalBundle()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }
        var source = Path.Combine(directory, "My Apps", "DotFileExplorer.app");
        var binaries = Directory.CreateDirectory(Path.Combine(source, "Contents", "MacOS"));
        var mount = Path.Combine(directory, "AppTranslocation", Guid.NewGuid().ToString());
        var bundle = Path.Combine(mount, "d", "DotFileExplorer.app");
        File.WriteAllText(Path.Combine(source, "Contents", "Info.plist"), "");
        Assert.Equal(bundle, MacBundle.ResolveSource(bundle, "nullfs", mount, source));
        File.WriteAllText(Path.Combine(binaries.FullName, "DotFileExplorer"), "");
        Assert.Equal(source, MacBundle.ResolveSource(bundle, "nullfs", mount, source));
        Assert.Equal(bundle, MacBundle.ResolveSource(bundle, "apfs", mount, source));
        Assert.Equal(bundle, MacBundle.ResolveSource(bundle, "nullfs", mount + "-other", source));
        Assert.Equal(source, MacBundle.Resolve(source));
        MacBundle.EnsureWritableVolume(source);
        Assert.Equal(bundle, MacBundle.Resolve(bundle));
    }

    [Theory]
    [InlineData("v1.10.0", "1.9.9")]
    [InlineData("1.0.0", "1.0.0-rc.9")]
    [InlineData("1.0.0-beta.10", "1.0.0-beta.2")]
    [InlineData("1.0.0-alpha.beta", "1.0.0-alpha.1")]
    [InlineData("1.0.0-beta", "1.0.0-Beta")]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha")]
    public void SemanticVersionsCompareInReleaseOrder(string newer, string older)
    {
        Assert.True(ReleaseVersion.Parse(newer)!.CompareTo(ReleaseVersion.Parse(older)) > 0);
    }

    [Theory]
    [InlineData("1.0.0-01")]
    [InlineData("1.00.0")]
    [InlineData("1.0")]
    [InlineData("1.0.0-")]
    [InlineData("../1.0.0")]
    public void InvalidVersionsAreRejected(string version) => Assert.Null(ReleaseVersion.Parse(version));

    [Fact]
    public void BuildMetadataDoesNotTriggerAnUpdate() =>
        Assert.Equal(0, ReleaseVersion.Parse("v1.0.0+abc")!.CompareTo(ReleaseVersion.Parse("1.0.0+def")));

    [Fact]
    public void SelectsExactPlatformPackage()
    {
        Assert.Equal(Asset, UpdateService.AssetName(OSPlatform.Windows, Architecture.X64));
        Assert.Equal("DotFileExplorer-osx-arm64.dmg", UpdateService.AssetName(OSPlatform.OSX, Architecture.Arm64));
        Assert.Equal("DotFileExplorer-osx-x64.dmg", UpdateService.AssetName(OSPlatform.OSX, Architecture.X64));
        Assert.Equal("DotFileExplorer-linux-x64.tar.gz", UpdateService.AssetName(OSPlatform.Linux, Architecture.X64));
        Assert.Null(UpdateService.AssetName(OSPlatform.Windows, Architecture.Arm64));
        Assert.Null(UpdateService.AssetName(OSPlatform.Linux, Architecture.Arm64));
    }

    [Theory]
    [InlineData(true, "v2.0.0-rc.10")]
    [InlineData(false, "v1.10.0")]
    public async Task SelectsNewestEligibleCompleteRelease(bool prereleases, string expected)
    {
        using var client = ClientReturning(JsonSerializer.Serialize(new[]
        {
            Release("v3.0.0", draft: true),
            Release("v2.1.0", complete: false),
            Release("v2.0.0-rc.2", prerelease: true),
            Release("v1.10.0"),
            Release("v1.9.0"),
            Release("v2.0.0-rc.10", prerelease: true),
            Release("v2.0.0", prerelease: true, complete: false),
            Release("invalid")
        }));
        var result = await new UpdateService(client).CheckAsync("1.8.0", Asset, prereleases);
        Assert.Equal(expected, result.Release?.Tag);
        Assert.False(result.Pending);
    }

    [Fact]
    public async Task NumericTagFlaggedAsPrereleaseRespectsPreference()
    {
        using var client = ClientReturning(JsonSerializer.Serialize(new[] { Release("v1.1.0", prerelease: true) }));
        var service = new UpdateService(client);
        Assert.Equal("v1.1.0", (await service.CheckAsync("1.0.0", Asset, true)).Release?.Tag);
        Assert.Null((await service.CheckAsync("1.0.0", Asset, false)).Release);
    }

    [Fact]
    public async Task PendingReleaseDoesNotHideEqualOrOlderVersionStatus()
    {
        using var client = ClientReturning(JsonSerializer.Serialize(new[]
        {
            Release("v1.1.0", complete: false),
            Release("v1.0.0"),
            Release("v0.9.0")
        }));
        var result = await new UpdateService(client).CheckAsync("1.0.0", Asset, true);
        Assert.Null(result.Release);
        Assert.True(result.Pending);
    }

    [Fact]
    public async Task NetworkErrorsAreReported()
    {
        using var client = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        await Assert.ThrowsAsync<HttpRequestException>(() => new UpdateService(client).CheckAsync("1.0.0", Asset, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackageDownloadVerifiesHashAndRemovesInvalidFiles(bool correct)
    {
        var bytes = Encoding.UTF8.GetBytes("test package");
        var checksum = Convert.ToHexString(SHA256.HashData(correct ? bytes : [1, 2, 3]));
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal("github.com", request.RequestUri!.Host);
            Assert.Contains("/ugurozturk/DotFileExplorer/releases/download/v1.1.0/", request.RequestUri.AbsolutePath,
                StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                    ? new StringContent($"{checksum}  {Asset}\n")
                    : new ByteArrayContent(bytes)
            };
        }));
        var service = new UpdateService(client);
        var release = new UpdateRelease("v1.1.0", "", Asset, bytes.Length);
        if (correct)
        {
            var path = await service.DownloadAsync(release, directory);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release, directory));
            Assert.False(File.Exists(Path.Combine(directory, Asset)));
        }
    }

    [Fact]
    public void OldSettingsDefaultToManualUpdateChecksAndIncludingPrereleases()
    {
        File.WriteAllText(Path.Combine(directory, "settings.json"), """{"Startup":0,"Listing":{}}""");
        var store = new JsonSettingsService(directory);
        Assert.True(store.Load().IncludePrereleaseUpdates);
        Assert.False(store.Load().CheckForUpdatesOnStartup);
        store.Save(store.Load() with { IncludePrereleaseUpdates = false, CheckForUpdatesOnStartup = true });
        Assert.False(store.Load().IncludePrereleaseUpdates);
        Assert.True(store.Load().CheckForUpdatesOnStartup);

        var settings = new SettingsViewModel(store.Load());
        settings.Reset();
        Assert.False(settings.Draft.CheckForUpdatesOnStartup);
        Assert.True(settings.Draft.IncludePrereleaseUpdates);
    }

    [Fact]
    public void LinuxArchiveCannotEscapePackageDirectory()
    {
        var package = Path.Combine(directory, "package.tar.gz");
        using (var stream = File.Create(package))
        using (var gzip = new GZipStream(stream, CompressionMode.Compress))
        using (var writer = new TarWriter(gzip))
        {
            using var data = new MemoryStream([1, 2, 3]);
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "DotFileExplorer-linux-x64/../../outside.txt")
            {
                DataStream = data
            });
        }
        var destination = Directory.CreateDirectory(Path.Combine(directory, "extract")).FullName;
        Assert.Throws<InvalidDataException>(() => UpdateInstallation.ExtractLinuxPackage(package, destination, default));
        Assert.False(File.Exists(Path.Combine(directory, "outside.txt")));
    }

    [Fact]
    public void LinuxArchivePreservesExecutableAndManifest()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var package = Path.Combine(directory, "package.tar.gz");
        using (var stream = File.Create(package))
        using (var gzip = new GZipStream(stream, CompressionMode.Compress))
        using (var writer = new TarWriter(gzip))
        {
            const string root = "DotFileExplorer-linux-x64/";
            using var binary = new MemoryStream([1, 2, 3]);
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, root + "DotFileExplorer")
            {
                DataStream = binary,
                Mode = UnixFileMode.UserRead | UnixFileMode.UserExecute
            });
            using var manifest = new MemoryStream(Encoding.UTF8.GetBytes("./DotFileExplorer\n./.dotfileexplorer-install\n"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, root + UpdateInstallation.LinuxManifest)
            {
                DataStream = manifest
            });
        }
        var destination = Directory.CreateDirectory(Path.Combine(directory, "extract")).FullName;
        UpdateInstallation.ExtractLinuxPackage(package, destination, default);
        var extracted = Path.Combine(destination, "DotFileExplorer-linux-x64");
        UpdateInstallation.ValidateLinuxDirectory(extracted);
        Assert.True(File.GetUnixFileMode(Path.Combine(extracted, "DotFileExplorer")).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void LinuxManifestProtectsUnrelatedFiles()
    {
        File.WriteAllText(Path.Combine(directory, "DotFileExplorer"), "");
        File.WriteAllLines(Path.Combine(directory, UpdateInstallation.LinuxManifest),
            ["./DotFileExplorer", "./.dotfileexplorer-install"]);
        UpdateInstallation.ValidateLinuxDirectory(directory);
        var extra = Path.Combine(directory, "documents.txt");
        File.WriteAllText(extra, "keep");
        Assert.Throws<InvalidOperationException>(() => UpdateInstallation.ValidateLinuxDirectory(directory));
        Assert.Equal("keep", File.ReadAllText(extra));
    }

    [Fact]
    public void SharedInstallationLeaseBlocksReplacement()
    {
        var installation = new UpdateInstallation(Path.Combine(directory, "app"), "");
        using (installation.AcquireLease(exclusive: false, directory))
        using (installation.AcquireLease(exclusive: false, directory))
        {
            Assert.Throws<IOException>(() => installation.AcquireLease(exclusive: true, directory));
        }
        using var exclusive = installation.AcquireLease(exclusive: true, directory);
        var conflict = Assert.Throws<IOException>(() => installation.AcquireLease(exclusive: false, directory));
        Assert.True(UpdateInstallation.IsLeaseConflict(conflict), $"HResult: {conflict.HResult}");
    }

    [Fact]
    public void InvalidLeaseDirectoryIsNotAConflict()
    {
        var installation = new UpdateInstallation(Path.Combine(directory, "app"), "");
        var updates = Path.Combine(directory, "Updates");
        File.WriteAllText(updates, "");
        var error = Assert.Throws<IOException>(() => installation.AcquireLease(exclusive: false, updates));
        Assert.False(UpdateInstallation.IsLeaseConflict(error));
    }

    [Fact]
    public void UpdateDirectoryRequiresAnAbsoluteRoot()
    {
        Assert.Throws<IOException>(() => UpdateInstallation.ResolveDataDirectory(""));
        Assert.Throws<IOException>(() => UpdateInstallation.ResolveDataDirectory("relative"));
        Assert.Equal(Path.Combine(directory, "DotFileExplorer", "Updates"),
            UpdateInstallation.ResolveDataDirectory(Path.Combine(directory, ".")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedReplacementRestoresMissingTargetOrPreservesBackup(bool targetExists)
    {
        var backup = Path.Combine(directory, "previous.exe");
        var target = Path.Combine(directory, "app.exe");
        File.WriteAllText(backup, "original");
        if (targetExists)
        {
            File.WriteAllText(target, "other");
            Assert.Throws<IOException>(() => UpdateProcess.RecoverFailedReplacement(target, backup));
            Assert.Equal("other", File.ReadAllText(target));
            Assert.Equal("original", File.ReadAllText(backup));
        }
        else
        {
            UpdateProcess.RecoverFailedReplacement(target, backup);
            Assert.Equal("original", File.ReadAllText(target));
        }
    }

    [Fact]
    public void ReadySignalSurvivesProcessExit()
    {
        var ready = Path.Combine(directory, "ready");
        using var process = Process.Start(new ProcessStartInfo("dotnet", "--version") { UseShellExecute = false })!;
        File.WriteAllText(ready, "");
        process.WaitForExit();
        Assert.True(UpdateProcess.WaitUntilReady(process, ready));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HelperCommitsHealthyUpdateOrRestoresOldInstallation(bool healthy)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            return;
        }
        var target = Directory.CreateDirectory(Path.Combine(directory, "old")).FullName;
        var stage = Directory.CreateDirectory(Path.Combine(directory, "stage")).FullName;
        var staged = Directory.CreateDirectory(Path.Combine(stage, "old")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(directory, "work")).FullName;
        var relative = OperatingSystem.IsMacOS() ? "Contents/MacOS/DotFileExplorer" : "DotFileExplorer";
        WriteExecutable(target, relative, "#!/bin/sh\nexit 0\n");
        WriteExecutable(staged, relative, healthy
            ? "#!/bin/sh\n: > \"$DOTFILEEXPLORER_UPDATE_READY\"\nsleep 1\n"
            : "#!/bin/sh\nexit 7\n");
        var expected = File.ReadAllText(Path.Combine(healthy ? staged : target, relative));
        var request = new UpdateRequest(new(target, relative), stage, staged, work, int.MaxValue);
        Assert.Equal(healthy ? 0 : 1, UpdateProcess.ApplyRequest(request, directory));
        Assert.Equal(expected, File.ReadAllText(Path.Combine(target, relative)));
        Assert.False(Directory.Exists(stage));
        Assert.True(File.Exists(Path.Combine(work, "finished")));
    }

    private static void WriteExecutable(string root, string relative, string contents)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        if (OperatingSystem.IsLinux())
        {
            File.WriteAllLines(Path.Combine(root, UpdateInstallation.LinuxManifest), [relative, UpdateInstallation.LinuxManifest]);
        }
    }

    private static object Release(string tag, bool prerelease = false, bool draft = false, bool complete = true) => new
    {
        tag_name = tag,
        body = "notes",
        prerelease,
        draft,
        assets = complete ? new[]
        {
            new { name = Asset, size = 12, state = "uploaded" },
            new { name = "SHA256SUMS.txt", size = 12, state = "uploaded" }
        } : []
    };

    private static HttpClient ClientReturning(string json) => new(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    }));

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
