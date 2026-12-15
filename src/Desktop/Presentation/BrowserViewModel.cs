using System.ComponentModel;
using DotFileExplorer.Core.Browsing;
using UO.Mediator.Dispatching;

namespace DotFileExplorer.Presentation;

public sealed class BrowserViewModel(IRequestDispatcher dispatcher, ISettingsService? store = null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string CurrentPath { get; private set; } = string.Empty;
    public bool IsHome => CurrentPath.Length == 0;
    public string Location => IsHome ? "Başlangıç" : CurrentPath;
    public string FolderName => IsHome ? "Başlangıç" : Path.GetFileName(Path.TrimEndingDirectorySeparator(CurrentPath)) is { Length: > 0 } name
        ? name
        : CurrentPath;

    public IReadOnlyList<DirectoryEntry> Entries { get; private set; } = [];
    public string Status { get; private set; } = string.Empty;
    public bool IsBusy { get; private set; }
    public bool CanGoUp => !IsBusy && CurrentPath.Length > 0 && Directory.GetParent(CurrentPath) is not null;

    public ExplorerSettings Settings { get; private set; } = store?.Load() ?? new();

    public async Task InitializeAsync()
    {
        if (Settings.ResolvePath() is { Length: > 0 } path && Path.IsPathFullyQualified(path))
        {
            await OpenDirectoryAsync(path);
        }
    }

    public Task RefreshAsync() => IsHome ? Task.CompletedTask : OpenDirectoryAsync(CurrentPath);

    public async Task ApplySettingsAsync(ExplorerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Startup == StartupLocation.LastFolder && !IsHome)
        {
            settings = settings with { LastPath = CurrentPath };
        }
        store?.Save(settings);
        Settings = settings;
        await RefreshAsync();
    }

    public void Report(string message)
    {
        Status = message;
        NotifyStateChanged();
    }

    public async Task<string?> CreateAsync(string name, bool folder)
    {
        if (IsHome || IsBusy)
        {
            return null;
        }
        IsBusy = true;
        NotifyStateChanged();
        string path;
        try
        {
            path = folder
                ? await dispatcher.DispatchAsync(new CreateDirectoryRequest(CurrentPath, name))
                : await dispatcher.DispatchAsync(new CreateTextFileRequest(CurrentPath, name));
        }
        finally
        {
            IsBusy = false;
            NotifyStateChanged();
        }
        await RefreshAsync();
        return path;
    }

    public void ShowHome()
    {
        if (IsBusy)
        {
            return;
        }

        CurrentPath = string.Empty;
        Entries = [];
        Status = string.Empty;
        NotifyStateChanged();
    }

    public Task GoUpAsync() => CanGoUp
        ? OpenDirectoryAsync(Directory.GetParent(CurrentPath)!.FullName)
        : Task.CompletedTask;

    public async Task OpenDirectoryAsync(string path)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Status = "Klasör okunuyor…";
        NotifyStateChanged();
        try
        {
            var entries = await dispatcher.DispatchAsync(new ListDirectoryRequest(path, Settings.Listing));
            CurrentPath = path;
            Entries = entries;
            Status = entries.Count == 0 ? "Bu klasör boş." : $"{entries.Count} öğe";
            if (Settings.Startup == StartupLocation.LastFolder && Settings.LastPath != path)
            {
                Settings = Settings with { LastPath = path };
                try
                {
                    store?.Save(Settings);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Status = "Son klasör kaydedilemedi.";
                }
            }
        }
        catch (ArgumentException)
        {
            Status = "Klasör yolu geçersiz.";
        }
        catch (UnauthorizedAccessException)
        {
            Status = "Klasöre erişim izni yok.";
        }
        catch (DirectoryNotFoundException)
        {
            Status = "Klasör bulunamadı.";
        }
        catch (IOException)
        {
            Status = "Klasör okunamadı.";
        }
        finally
        {
            IsBusy = false;
            NotifyStateChanged();
        }
    }

    private void NotifyStateChanged() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
