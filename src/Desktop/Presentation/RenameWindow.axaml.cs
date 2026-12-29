using System.ComponentModel;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using DotFileExplorer.Core.Browsing;

namespace DotFileExplorer.Presentation;

internal sealed class RenameRow(DirectoryEntry entry, Action changed) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public DirectoryEntry Entry => entry;
    public bool Included
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Included)));
            changed();
        }
    } = true;

    public string Target { get; private set; } = entry.Name;
    public string Status { get; private set; } = "";
    public IBrush Color { get; private set; } = Brushes.Silver;

    public void Update(RenameItem? item)
    {
        Target = item?.Target ?? entry.Name;
        Status = item?.Error ?? (item == null ? Strings.Skipped : item.Changed ? Strings.Ready : Strings.Unchanged);
        Color = item?.Error != null ? Brushes.LightSalmon : item?.Changed == true ? Brushes.LightGreen : Brushes.Silver;
        PropertyChanged?.Invoke(this, new(string.Empty));
    }
}

internal sealed class RenameViewModel(string parent, DirectoryEntry[] entries, Action changed)
{
    public RenameRow[] Rows { get; } = entries.Select(x => new RenameRow(x, changed)).ToArray();
    public RenameEntriesRequest? Request { get; private set; }

    public async Task<string?> PreviewAsync(RenameRule rule, CancellationToken token)
    {
        Request = null;
        var selected = Rows.Where(x => x.Included).Select(x => x.Entry).ToArray();
        var items = await Task.Run(() => rule.Preview(parent, selected, token), token);
        token.ThrowIfCancellationRequested();
        var index = 0;
        foreach (var row in Rows)
        {
            row.Update(row.Included ? items[index++] : null);
        }
        var error = items.FirstOrDefault(x => x.Error != null)?.Error;
        if (error == null && items.Any(x => x.Changed))
        {
            Request = new(parent, items.Where(x => x.Changed).ToArray());
        }
        return error;
    }
}

public sealed partial class RenameWindow : Window
{
    private BrowserViewModel Browser => (BrowserViewModel)DataContext!;
    private readonly RenameViewModel model = new("", [], () => { });
    private readonly bool single;
    private CancellationTokenSource? pending;
    private bool selecting;
    private bool applying;
    internal IReadOnlyList<RenameItem> Changes { get; private set; } = [];

    public RenameWindow() => InitializeComponent();

    public RenameWindow(BrowserViewModel browser, DirectoryEntry[] entries) : this()
    {
        DataContext = browser;
        model = new(browser.CurrentPath, entries, RefreshPreview);
        single = entries.Length == 1;
        Single.IsVisible = single;
        Rules.IsVisible = PreviewPanel.IsVisible = !single;
        if (single)
        {
            Title = Strings.Rename;
            MinWidth = Width = 480;
            MinHeight = 160;
            SizeToContent = SizeToContent.Height;
            Exact.Text = entries[0].Name;
        }
        Rows.ItemsSource = model.Rows;
        foreach (var input in new[] { Exact, Find, Replacement, Addition, Common, SeparatorText })
        {
            input.TextChanging += (_, _) => RefreshPreview();
        }
        foreach (var combo in new[] { Mode, Part, InsertPosition, LetterCase })
        {
            combo.SelectionChanged += (_, _) => RefreshPreview();
        }
        MatchCase.IsCheckedChanged += (_, _) => RefreshPreview();
        UseRegex.IsCheckedChanged += (_, _) => RefreshPreview();
        StartNumber.ValueChanged += (_, _) => RefreshPreview();
        Digits.ValueChanged += (_, _) => RefreshPreview();
        SelectAll.Click += (_, _) =>
        {
            selecting = true;
            foreach (var row in model.Rows)
            {
                row.Included = SelectAll.IsChecked == true;
            }
            selecting = false;
            RefreshPreview();
        };
        Opened += (_, _) =>
        {
            RefreshPreview();
            if (single)
            {
                Exact.Focus();
                var name = entries[0].Name;
                var dot = name.LastIndexOf('.');
                Exact.SelectionStart = 0;
                Exact.SelectionEnd = !entries[0].IsDirectory && dot > 0 ? dot : name.Length;
            }
            else
            {
                Find.Focus();
            }
        };
        Cancel.Click += (_, _) => Close();
        Closing += (_, e) => e.Cancel = applying;
        Closed += (_, _) => pending?.Cancel();
        Apply.Click += async (_, _) => await ApplyAsync();
    }

    private RenameRule ReadRule()
    {
        if (single)
        {
            return new(RenameMode.Exact, RenamePart.Full, Exact.Text ?? "");
        }
        var mode = (RenameMode)Mode.SelectedIndex;
        Find.IsVisible = Replacement.IsVisible = Options.IsVisible = mode == RenameMode.Replace;
        Addition.IsVisible = mode == RenameMode.Add;
        InsertPosition.IsVisible = mode is RenameMode.Add or RenameMode.Number;
        Common.IsVisible = Numbers.IsVisible = mode == RenameMode.Number;
        LetterCase.IsVisible = mode == RenameMode.Case;
        var text = mode switch
        {
            RenameMode.Add => Addition.Text,
            RenameMode.Number => Common.Text,
            _ => Replacement.Text
        };
        return new(mode, (RenamePart)Part.SelectedIndex, text ?? "", Find.Text ?? "",
            MatchCase.IsChecked == true, UseRegex.IsChecked == true, InsertPosition.SelectedIndex == 1,
            (int)(StartNumber.Value ?? 1), (int)(Digits.Value ?? 3), SeparatorText.Text ?? "",
            (RenameCase)LetterCase.SelectedIndex);
    }

    private async void RefreshPreview()
    {
        if (selecting || applying || Changes.Count > 0)
        {
            return;
        }
        pending?.Cancel();
        using var source = new CancellationTokenSource();
        pending = source;
        Apply.IsEnabled = false;
        Message.Text = "";
        Summary.Text = Strings.PreparingPreview;
        try
        {
            var rule = ReadRule();
            await Task.Delay(160, source.Token);
            SelectAll.IsChecked = model.Rows.All(x => x.Included) ? true : model.Rows.Any(x => x.Included) ? null : false;
            var error = await model.PreviewAsync(rule, source.Token);
            source.Token.ThrowIfCancellationRequested();
            Message.Text = error;
            Apply.IsEnabled = model.Request != null;
            Summary.Text = single || error != null ? "" :
                TextFormat.Count(Strings.PreviewCountOne, Strings.PreviewCount, model.Rows.Length, model.Request?.Items.Count ?? 0);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException or IOException or UnauthorizedAccessException)
        {
            if (!source.IsCancellationRequested)
            {
                Summary.Text = "";
                Message.Text = ex switch
                {
                    RegexMatchTimeoutException => Strings.RegexTimeout,
                    RegexParseException => Strings.InvalidRegex + ex.Message,
                    _ => ex.Message
                };
            }
        }
        finally
        {
            if (pending == source)
            {
                pending = null;
            }
        }
    }

    private async Task ApplyAsync()
    {
        if (applying || !Apply.IsEnabled || model.Request is not { } request)
        {
            return;
        }
        applying = true;
        Editor.IsEnabled = PreviewPanel.IsEnabled = Apply.IsEnabled = Cancel.IsEnabled = false;
        Summary.Text = Strings.Renaming;
        try
        {
            var result = await Browser.RenameAsync(request);
            Changes = result.Changes;
            Message.Text = result.Error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Message.Text = ex.Message;
        }
        finally
        {
            applying = false;
            Cancel.IsEnabled = true;
            Summary.Text = "";
        }
        if (string.IsNullOrEmpty(Message.Text))
        {
            Close();
        }
        else if (Changes.Count == 0)
        {
            Editor.IsEnabled = PreviewPanel.IsEnabled = true;
        }
        else
        {
            Cancel.Content = Strings.Close;
        }
    }
}
