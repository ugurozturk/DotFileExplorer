using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Presentation;
using Microsoft.Extensions.DependencyInjection;
using UO.Mediator;

namespace DotFileExplorer;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new ServiceCollection();
            services.AddUOMediator(typeof(ListDirectoryHandler).Assembly);
            services.AddSingleton<ISettingsService>(new JsonSettingsService(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DotFileExplorer")));
            services.AddScoped<BrowserViewModel>();

            var provider = services.BuildServiceProvider(validateScopes: true);
            var windowScope = provider.CreateScope();
            desktop.MainWindow = new MainWindow
            {
                DataContext = windowScope.ServiceProvider.GetRequiredService<BrowserViewModel>()
            };
            desktop.Exit += (_, _) =>
            {
                windowScope.Dispose();
                provider.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
