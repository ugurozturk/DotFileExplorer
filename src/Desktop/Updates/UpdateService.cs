using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace DotFileExplorer.Updates;

public sealed record UpdateRelease(string Tag, string Notes, string AssetName, long Size);
public sealed record UpdateCheck(UpdateRelease? Release, bool Pending);

public sealed class UpdateService
{
    private const string Repository = "ugurozturk/DotFileExplorer";
    private const string Checksums = "SHA256SUMS.txt";
    private readonly HttpClient client;

    public UpdateService(HttpClient client) => this.client = client;

    public static string CurrentVersion { get; } =
        typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(UpdateService).Assembly.GetName().Version!.ToString(3);

    public static string? AssetName(OSPlatform platform, Architecture architecture) =>
        (platform, architecture) switch
        {
            (var os, Architecture.X64) when os == OSPlatform.Windows => "DotFileExplorer-win-x64.exe",
            (var os, Architecture.Arm64) when os == OSPlatform.OSX => "DotFileExplorer-osx-arm64.dmg",
            (var os, Architecture.X64) when os == OSPlatform.OSX => "DotFileExplorer-osx-x64.dmg",
            (var os, Architecture.X64) when os == OSPlatform.Linux => "DotFileExplorer-linux-x64.tar.gz",
            _ => null
        };

    public static string? PlatformAssetName => AssetName(
        OperatingSystem.IsWindows() ? OSPlatform.Windows
        : OperatingSystem.IsMacOS() ? OSPlatform.OSX
        : OperatingSystem.IsLinux() ? OSPlatform.Linux : OSPlatform.Create("Unsupported"),
        RuntimeInformation.ProcessArchitecture);

    public async Task<UpdateCheck> CheckAsync(string currentVersion, string assetName, bool includePrereleases,
        CancellationToken cancellationToken = default)
    {
        var current = ReleaseVersion.Parse(currentVersion)
            ?? throw new InvalidOperationException("Kurulu sürüm numarası okunamadı.");
        ReleaseVersion best = current;
        UpdateRelease? update = null;
        var pending = false;
        for (var page = 1; ; page++)
        {
            var releases = await client.GetFromJsonAsync<GitHubRelease[]>(
                $"https://api.github.com/repos/{Repository}/releases?per_page=100&page={page}", cancellationToken)
                .ConfigureAwait(false) ?? throw new InvalidDataException("Sürüm bilgisi okunamadı.");
            foreach (var release in releases)
            {
                var version = ReleaseVersion.Parse(release.Tag);
                if (release.Draft || version is null || version.CompareTo(current) <= 0 ||
                    (!includePrereleases && (release.Prerelease || version.IsPrerelease)))
                {
                    continue;
                }
                var asset = release.Assets?.FirstOrDefault(item => item.Name == assetName && item.Uploaded);
                if (asset is null || release.Assets?.Any(item => item.Name == Checksums && item.Uploaded) != true)
                {
                    pending = true;
                    continue;
                }
                if (version.CompareTo(best) > 0)
                {
                    best = version;
                    update = new(release.Tag!, release.Body ?? "", assetName, asset.Size);
                }
            }
            if (releases.Length < 100)
            {
                break;
            }
        }
        return new(update, pending && update is null);
    }

    public async Task<string> DownloadAsync(UpdateRelease release, string directory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (ReleaseVersion.Parse(release.Tag) is null ||
            !KnownAssetNames.Contains(release.AssetName, StringComparer.Ordinal) || release.Size <= 0)
        {
            throw new InvalidDataException("Güncelleme paketi geçersiz.");
        }
        var baseUrl = $"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(release.Tag)}/";
        var checksumText = await client.GetStringAsync(baseUrl + Checksums, cancellationToken).ConfigureAwait(false);
        var expected = ReadChecksum(checksumText, release.AssetName);
        var path = Path.Combine(directory, release.AssetName);
        var complete = false;
        var created = false;
        try
        {
            using var response = await client.GetAsync(baseUrl + release.AssetName, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            created = true;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long received = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                received += count;
                if (received > release.Size)
                {
                    throw new InvalidDataException("İndirilen paketin boyutu geçersiz.");
                }
                await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, count);
                progress?.Report((double)received / release.Size);
            }
            if (received != release.Size ||
                !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Güncelleme paketinin SHA-256 doğrulaması başarısız.");
            }
            complete = true;
            return path;
        }
        finally
        {
            if (created && !complete)
            {
                File.Delete(path);
            }
        }
    }

    private static readonly string[] KnownAssetNames =
    [
        "DotFileExplorer-win-x64.exe", "DotFileExplorer-osx-arm64.dmg",
        "DotFileExplorer-osx-x64.dmg", "DotFileExplorer-linux-x64.tar.gz"
    ];

    private static string ReadChecksum(string text, string asset)
    {
        var matches = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].TrimStart(' ', '*') == asset)
            .Select(parts => parts[0]).ToArray();
        if (matches.Length != 1 || matches[0].Length != 64 || !matches[0].All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("Güncelleme paketinin SHA-256 bilgisi bulunamadı.");
        }
        return matches[0];
    }

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease,
        [property: JsonPropertyName("assets")] GitHubAsset[]? Assets);

    private sealed record GitHubAsset(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("size")] long Size)
    {
        public bool Uploaded => State == "uploaded" && Size > 0;
    }
}
