using System.ComponentModel;
using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Presentation;

internal enum NavigationKind { Visit, Initial, Back, Forward }

public sealed class BrowserTab : INotifyPropertyChanged
{
    private readonly List<string?> history = [null];
    private int historyIndex;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CurrentPath => history[historyIndex] ?? string.Empty;
    public bool IsHome => history[historyIndex] is null;
    public string Location => IsHome ? Strings.Home : CurrentPath;
    public string FolderName => IsHome ? Strings.Home : Path.GetFileName(Path.TrimEndingDirectorySeparator(CurrentPath)) is { Length: > 0 } name
        ? name
        : CurrentPath;

    public IReadOnlyList<DirectoryEntry> Entries { get; internal set; } = [];
    public string Status { get; internal set; } = string.Empty;
    public bool IsBusy { get; internal set; }
    internal bool HasBackHistory => historyIndex > 0;
    internal bool HasForwardHistory => historyIndex < history.Count - 1;
    internal string? BackPath => history[historyIndex - 1];
    internal string? ForwardPath => history[historyIndex + 1];

    internal void Navigate(string? path, NavigationKind kind)
    {
        switch (kind)
        {
            case NavigationKind.Initial:
                history.Clear();
                history.Add(path);
                historyIndex = 0;
                break;
            case NavigationKind.Back:
                historyIndex--;
                break;
            case NavigationKind.Forward:
                historyIndex++;
                break;
            case NavigationKind.Visit when history[historyIndex] != path:
                history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
                history.Add(path);
                historyIndex++;
                break;
        }
    }

    internal void NotifyStateChanged() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    internal void Relocate(Func<string, string> relocate)
    {
        for (var i = 0; i < history.Count; i++)
        {
            if (history[i] is { } path)
            {
                history[i] = relocate(path);
            }
        }
        NotifyStateChanged();
    }
}
