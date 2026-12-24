using Avalonia.Input;
using DotFileExplorer.Presentation;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class FileCommandTests
{
    [Theory]
    [InlineData(KeyModifiers.Control, false)]
    [InlineData(KeyModifiers.Control, true)]
    [InlineData(KeyModifiers.Meta, true)]
    public void PrimaryModifierSupportsFileCommands(KeyModifiers modifier, bool mac)
    {
        foreach (var key in new[] { Key.C, Key.X, Key.V, Key.Z })
            Assert.Equal(key, MainWindow.FileCommand(key, modifier, mac));
        Assert.Equal(Key.Y, MainWindow.FileCommand(Key.Z, modifier | KeyModifiers.Shift, mac));
        Assert.Equal(Key.Y, MainWindow.FileCommand(Key.Y, KeyModifiers.Control, mac));
        Assert.Null(MainWindow.FileCommand(Key.V, modifier | KeyModifiers.Shift, mac));
        Assert.Null(MainWindow.FileCommand(Key.C, modifier | KeyModifiers.Alt, mac));
        Assert.Null(MainWindow.FileCommand(Key.V, KeyModifiers.None, mac));
        Assert.Null(MainWindow.FileCommand(Key.C, KeyModifiers.Meta, false));
    }

    [Fact]
    public void CutRequiresOriginalClipboardAndOnlyRetainsUnmovedItems()
    {
        using var original = new DataTransfer();
        using var replacement = new DataTransfer();
        var cut = new MainWindow.CutSelection(original, ["a", "b"]);
        Assert.Null(cut.Remaining(replacement, []));
        Assert.Null(cut.Remaining(null, []));
        Assert.Null(cut.Remaining(original, ["a", "b"]));
        Assert.Equal("b", Assert.Single(cut.Remaining(original, ["a"])!.Paths));
    }
}
