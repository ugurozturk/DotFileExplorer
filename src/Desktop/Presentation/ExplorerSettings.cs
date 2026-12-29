using System.Text.Json;
using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Presentation;

public enum StartupLocation { Home, Desktop, Documents, UserProfile, LastFolder, Custom }

public sealed record ExplorerSettings
{
    private readonly string language = "system";
    public string Language
    {
        get => language;
        init => language = value is "en" or "tr" ? value : "system";
    }

    public Core.Indexing.IndexOptions Index { get; init; } = new();
    public StartupLocation Startup { get; init; }
    public string? CustomPath { get; init; }
    public string? LastPath { get; init; }
    public ListingOptions Listing { get; init; } = new();
    public bool VerifyTransferHash { get; init; }
    public bool CheckForUpdatesOnStartup { get; init; }
    public bool IncludePrereleaseUpdates { get; init; } = true;
    public IReadOnlyList<string>? PinnedFolderPaths { get; init; }

    public string? ResolvePath() => Startup switch
    {
        StartupLocation.Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        StartupLocation.Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        StartupLocation.UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        StartupLocation.LastFolder => LastPath,
        StartupLocation.Custom => CustomPath,
        _ => null
    };
}

public interface ISettingsService
{
    ExplorerSettings Load();
    void Save(ExplorerSettings settings);
}

public sealed class JsonSettingsService(string directory) : ISettingsService
{
    private readonly string path = Path.Combine(directory, "settings.json");

    public ExplorerSettings Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<ExplorerSettings>(File.ReadAllText(path));
            return settings?.Index?.Roots != null && settings.Listing != null && Enum.IsDefined(settings.Startup) ? settings : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(ExplorerSettings settings)
    {
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
