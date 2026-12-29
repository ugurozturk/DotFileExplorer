using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Presentation;
using DotFileExplorer.Updates;
using Microsoft.Extensions.DependencyInjection;
using UO.Mediator;

namespace DotFileExplorer;

public sealed partial class App : Application
{
    private UpdateService? updates;
    private bool updateWindowOpen;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    private async void OnAboutClick(object? sender, EventArgs args)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.MainWindow is { } main)
        {
            var owner = desktop.Windows.FirstOrDefault(window => window.IsActive) ?? main;
            if (owner is not AboutWindow)
            {
                await new AboutWindow().ShowDialog(owner);
            }
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new ServiceCollection();
            services.AddUOMediator(typeof(ListDirectoryHandler).Assembly);
            services.AddSingleton<ISettingsService>(new JsonSettingsService(Indexing.IndexManager.Data));
            services.AddScoped<BrowserViewModel>();

            var provider = services.BuildServiceProvider(validateScopes: true);
            var windowScope = provider.CreateScope();
            var browser = windowScope.ServiceProvider.GetRequiredService<BrowserViewModel>();
            var main = new MainWindow
            {
                DataContext = browser
            };
            desktop.MainWindow = main;
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DotFileExplorer/" + UpdateService.CurrentVersion);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            updates = new UpdateService(http);
            var includesPrereleases = browser.Settings.IncludePrereleaseUpdates;
            browser.PropertyChanged += async (_, _) =>
            {
                if (includesPrereleases != browser.Settings.IncludePrereleaseUpdates)
                {
                    includesPrereleases = browser.Settings.IncludePrereleaseUpdates;
                    main.ClearAvailableUpdateNotice();
                    await CheckOnStartupAsync(main, browser, desktop);
                }
            };
            main.Opened += async (_, _) =>
            {
                UpdateProcess.MarkReady();
                try { await Indexing.IndexManager.EnsureAsync(browser.Settings.Index); }
                catch (Exception e) when (Indexing.IndexManager.IsFailure(e))
                {
                    main.ShowUpdateNotice(Strings.IndexStartupFailed, false);
                }
                if (UpdateProcess.StartupResult is { } result)
                {
                    main.ShowUpdateNotice(result, available: false);
                }
                else
                {
                    await CheckOnStartupAsync(main, browser, desktop);
                }
            };
            desktop.Exit += (_, _) =>
            {
                http.Dispose();
                windowScope.Dispose();
                provider.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    public async Task ShowUpdatesAsync(Window owner, UpdateRelease? release = null)
    {
        if (updateWindowOpen || updates is null ||
            ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow is not MainWindow { DataContext: BrowserViewModel browser } main)
        {
            return;
        }
        updateWindowOpen = true;
        try
        {
            using var window = new UpdateWindow(updates, browser, desktop, release, available =>
            {
                if (available is null)
                {
                    main.ClearAvailableUpdateNotice();
                }
                else
                {
                    main.ShowUpdateNotice(TextFormat.Format(Strings.UpdateAvailable, available.Tag), available: true);
                }
            });
            await window.ShowDialog(owner);
        }
        finally
        {
            updateWindowOpen = false;
        }
    }

    private async Task CheckOnStartupAsync(MainWindow main, BrowserViewModel browser,
        IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (!browser.Settings.CheckForUpdatesOnStartup || updates is null ||
            !UpdateProcess.CanApplyUpdates || UpdateService.PlatformAssetName is not { } asset ||
            UpdateInstallation.Locate(Environment.ProcessPath) is null)
        {
            return;
        }
        try
        {
            var includePrereleases = browser.Settings.IncludePrereleaseUpdates;
            var result = await updates.CheckAsync(UpdateService.CurrentVersion, asset, includePrereleases);
            if (!main.IsVisible || !browser.Settings.CheckForUpdatesOnStartup ||
                includePrereleases != browser.Settings.IncludePrereleaseUpdates ||
                result.Release is not { } release)
            {
                return;
            }
            main.ShowUpdateNotice(TextFormat.Format(Strings.UpdateAvailable, release.Tag), available: true);
            if (main.IsActive && browser.CanApplySettings && desktop.Windows.Count == 1)
            {
                await ShowUpdatesAsync(main, release);
            }
        }
        catch (Exception ex) when (UpdateProcess.IsUpdateFailure(ex))
        {
            // Manual checks display the reason; startup should remain usable while offline.
        }
    }
}
