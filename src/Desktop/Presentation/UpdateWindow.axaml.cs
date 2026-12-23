using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using DotFileExplorer.Updates;

namespace DotFileExplorer.Presentation;

public sealed partial class UpdateWindow : Window, IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private UpdateService? service;
    private BrowserViewModel? browser;
    private IClassicDesktopStyleApplicationLifetime? lifetime;
    private UpdateRelease? release;
    private Action<UpdateRelease?>? updateNotice;
    private bool closed;

    public UpdateWindow()
    {
        InitializeComponent();
        CurrentVersionText.Text = $"Kurulu sürüm {UpdateService.CurrentVersion}";
        Closed += (_, _) =>
        {
            closed = true;
            cancellation.Cancel();
        };
    }

    public UpdateWindow(UpdateService service, BrowserViewModel browser, IClassicDesktopStyleApplicationLifetime lifetime,
        UpdateRelease? knownRelease, Action<UpdateRelease?> updateNotice) : this()
    {
        this.service = service;
        this.browser = browser;
        this.lifetime = lifetime;
        this.updateNotice = updateNotice;
        Opened += async (_, _) => await CheckAsync(knownRelease);
    }

    private async Task CheckAsync(UpdateRelease? knownRelease)
    {
        if (UpdateService.PlatformAssetName is not { } asset)
        {
            StatusText.Text = "Bu işletim sistemi veya mimari için güncelleme paketi bulunmuyor.";
            return;
        }
        StatusText.Text = "Güncellemeler kontrol ediliyor…";
        Progress.IsVisible = true;
        Progress.IsIndeterminate = true;
        try
        {
            var result = knownRelease is null
                ? await service!.CheckAsync(UpdateService.CurrentVersion, asset,
                    browser!.Settings.IncludePrereleaseUpdates, cancellation.Token)
                : new UpdateCheck(knownRelease, false);
            if (closed)
            {
                return;
            }
            release = result.Release;
            updateNotice?.Invoke(release);
            if (release is null)
            {
                StatusText.Text = result.Pending
                    ? "Yeni sürüm yayımlandı. Güncelleme paketleri henüz hazır değil."
                    : "Uygulamanız güncel.";
                return;
            }
            StatusText.Text = $"Yeni sürüm {release.Tag}";
            NotesText.Text = string.IsNullOrWhiteSpace(release.Notes) ? "Sürüm notu bulunmuyor." : release.Notes;
            NotesScroll.IsVisible = true;
            UpdateButton.IsVisible = true;
        }
        catch (Exception ex) when (UpdateProcess.IsUpdateFailure(ex))
        {
            if (!closed)
            {
                StatusText.Text = $"Güncelleme kontrolü başarısız. Bağlantınızı kontrol edip tekrar deneyin. {ex.Message}";
            }
        }
        finally
        {
            Progress.IsVisible = false;
        }
    }

    private async void OnUpdateClick(object? sender, RoutedEventArgs args)
    {
        if (release is null || browser is null || lifetime is null || service is null)
        {
            return;
        }
        if (!UpdateProcess.CanApplyUpdates ||
            UpdateInstallation.Locate(Environment.ProcessPath) is not { } installation)
        {
            StatusText.Text = "Bu kurulum otomatik olarak değiştirilemiyor. GitHub Releases üzerinden paketi kurun.";
            return;
        }
        if (!browser.CanApplySettings)
        {
            StatusText.Text = "Klasör işlemleri devam ediyor. İşlemler tamamlandığında güncellemeyi başlatın.";
            return;
        }
        UpdateButton.IsEnabled = false;
        Progress.IsVisible = true;
        Progress.IsIndeterminate = false;
        Progress.Value = 0;
        StatusText.Text = "Güncelleme indiriliyor…";
        string? work = null;
        var started = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                MacBundle.EnsureWritableVolume(installation.Target);
            }
            work = UpdateProcess.CreateWork();
            var progress = new Progress<double>(value =>
            {
                if (!closed)
                {
                    Progress.Value = value * 100;
                }
            });
            var package = await service.DownloadAsync(release, work, progress, timeout.Token);
            StatusText.Text = "Güncelleme doğrulandı, kurulum hazırlanıyor…";
            Progress.IsIndeterminate = true;
            await UpdateProcess.PrepareAndStartAsync(installation, package, work,
                () => !closed && browser.CanApplySettings, timeout.Token);
            started = true;
            lifetime.Shutdown();
        }
        catch (Exception ex) when (UpdateProcess.IsUpdateFailure(ex))
        {
            if (!closed)
            {
                StatusText.Text = ex is OperationCanceledException
                    ? "Güncelleme zaman aşımına uğradı. Tekrar deneyin."
                    : $"Güncelleme başarısız. {ex.Message}";
            }
        }
        finally
        {
            if (!started && work is not null)
            {
                UpdateProcess.TryDeleteDirectory(work);
            }
            if (!closed && !started)
            {
                Progress.IsVisible = false;
                UpdateButton.IsEnabled = true;
            }
        }
    }

    private void OnClose(object? sender, RoutedEventArgs args) => Close();

    public void Dispose() => cancellation.Dispose();
}
