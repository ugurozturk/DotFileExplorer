using System.Globalization;
using Avalonia;
using DotFileExplorer.Presentation;
using DotFileExplorer.Updates;

namespace DotFileExplorer;

internal static class Program
{
    internal static CultureInfo ResolveLanguage(string preference, CultureInfo systemLanguage)
    {
        var code = preference is "tr" or "en" ? preference : systemLanguage.TwoLetterISOLanguageName;
        return CultureInfo.GetCultureInfo(code == "tr" ? "tr" : "en");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var settings = new JsonSettingsService(Indexing.IndexManager.Data).Load();
        var culture = ResolveLanguage(settings.Language, CultureInfo.CurrentUICulture);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        if (args is ["--indexer"]) return Indexing.IndexManager.Run(prune: false);
        if (args is ["--prune-index"]) return Indexing.IndexManager.Run(prune: true);
        if (args is [UpdateProcess.ApplyArgument, var request])
        {
            return UpdateProcess.Apply(request);
        }
        UpdateProcess.InitializeStartup();
        FileStream? lease = null;
        try
        {
            lease = UpdateInstallation.Locate(Environment.ProcessPath)?.AcquireLease(exclusive: false);
        }
        catch (IOException ex) when (UpdateInstallation.IsLeaseConflict(ex))
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateProcess.DisableUpdates();
        }
        using var installationLease = lease;
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
