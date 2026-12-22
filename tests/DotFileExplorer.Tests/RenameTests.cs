using System.Globalization;
using System.Text.RegularExpressions;
using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Presentation;
using Microsoft.Extensions.DependencyInjection;
using UO.Mediator;
using UO.Mediator.Dispatching;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class RenameTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();

    private DirectoryEntry Create(string name)
    {
        var path = Path.Combine(root.FullName, name);
        File.WriteAllText(path, name);
        return new(name, path, false);
    }

    [Fact]
    public void RulesPreserveExtensionsAndTreatFoldersAndDotfilesAsNames()
    {
        var folder = root.CreateSubdirectory("a.b");
        DirectoryEntry[] entries = [Create("test.tar.gz"), Create(".env"), Create("README"),
            new(folder.Name, folder.FullName, true)];
        var add = new RenameRule(RenameMode.Add, Text: "-1");
        Assert.Equal(["test.tar-1.gz", ".env-1", "README-1", "a.b-1"],
            add.Preview(root.FullName, entries).Select(x => x.Target));
        var replace = new RenameRule(RenameMode.Replace, RenamePart.Extension, Find: "GZ", Text: "zip");
        Assert.Equal(["test.tar.zip", ".env", "README", "a.b"],
            replace.Preview(root.FullName, entries).Select(x => x.Target));
        Assert.False((replace with { MatchCase = true }).Preview(root.FullName, entries)[0].Changed);
        Assert.Equal("test.tar", (replace with { Text = "" }).Preview(root.FullName, entries)[0].Target);
        var number = new RenameRule(RenameMode.Number, RenamePart.Extension);
        Assert.Equal([".env", "a.b", "test.tar.gz_001"],
            number.Preview(root.FullName, [entries[1], entries[3], entries[0]]).Select(x => x.Target));
        Assert.All(entries, entry => Assert.True(Path.Exists(entry.FullPath)));
    }

    [Fact]
    public void TurkishCaseAndRegexGroupsRespectTheSelectedPart()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        var entry = Create("ilk ışık-12.jpg");
        var rule = new RenameRule(RenameMode.Case);
        Assert.Equal("İLK IŞIK-12.jpg", rule.Preview(root.FullName, [entry])[0].Target);
        var regex = new RenameRule(RenameMode.Replace, Find: @"(.+)-(\d+)", Text: "$2-$1", UseRegex: true);
        Assert.Equal("12-ilk ışık.jpg", regex.Preview(root.FullName, [entry])[0].Target);
        Assert.Throws<RegexParseException>(() => (regex with { Find = "(" }).Preview(root.FullName, [entry]));
    }

    [Fact]
    public async Task SingleRenameUsesExactNameAndRejectsCancelledPreviews()
    {
        var entry = Create("report.txt");
        var rule = new RenameRule(RenameMode.Exact, RenamePart.Full, "report.md");
        var model = new RenameViewModel(root.FullName, [entry], () => { });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            model.PreviewAsync(rule, new CancellationToken(true)));
        Assert.Null(model.Request);
        Assert.Null(await model.PreviewAsync(rule, default));
        var result = await new RenameEntriesHandler().HandleAsync(model.Request!);
        Assert.Null(result.Error);
        Assert.Equal("report.md", Assert.Single(root.GetFiles()).Name);
    }

    [Fact]
    public async Task PreviewNumbersOnlyCheckedRowsInDisplayOrder()
    {
        var model = new RenameViewModel(root.FullName, [Create("z.jpg"), Create("b.jpg"), Create("a.jpg")], () => { });
        model.Rows[1].Included = false;
        var rule = new RenameRule(RenameMode.Number, Text: "Resim", Start: 9, Prefix: true, Separator: "-");
        Assert.Null(await model.PreviewAsync(rule, default));
        Assert.Equal(["009-Resim.jpg", "b.jpg", "010-Resim.jpg"], model.Rows.Select(x => x.Target));
        Assert.Equal(2, model.Request!.Items.Count);
        Assert.NotNull(await model.PreviewAsync(new(RenameMode.Replace, Find: ".", Text: "x", UseRegex: true), default));
        Assert.Null(model.Request);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("dir\\file")]
    [InlineData("existing")]
    public async Task InvalidTargetPreventsAllChanges(string target)
    {
        Create("one");
        Create("two");
        Create("existing");
        var result = await new RenameEntriesHandler().HandleAsync(new(root.FullName,
            [new("one", "new", false), new("two", target, false)]));
        Assert.NotNull(result.Error);
        Assert.Empty(result.Changes);
        Assert.Equal(["existing", "one", "two"], root.GetFiles().Select(x => x.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RevalidatesMissingSourcesAndNewConflicts()
    {
        var entry = Create("one");
        var items = new RenameRule(RenameMode.Add, Text: "2").Preview(root.FullName, [entry]);
        var conflict = Create("one2");
        var handler = new RenameEntriesHandler();
        Assert.NotNull((await handler.HandleAsync(new(root.FullName, items))).Error);
        Assert.Equal("one2", File.ReadAllText(conflict.FullPath));
        File.Delete(conflict.FullPath);
        File.Delete(entry.FullPath);
        Assert.NotNull((await handler.HandleAsync(new(root.FullName, items))).Error);
    }

    [Fact]
    public async Task SwapsNamesAndChangesCaseWithoutLosingContents()
    {
        var first = Create("one");
        var second = Create("two");
        Create("third");
        var result = await new RenameEntriesHandler().HandleAsync(new(root.FullName,
            [new("one", "two", false), new("two", "one", false), new("third", "THIRD", false)]));
        Assert.Null(result.Error);
        Assert.Equal("two", File.ReadAllText(first.FullPath));
        Assert.Equal("one", File.ReadAllText(second.FullPath));
        Assert.Contains("THIRD", root.GetFiles().Select(x => x.Name));
        Assert.Equal(3, root.GetFiles().Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedCommitRestoresSourcesOrReportsRemainingPaths(bool blockRecovery)
    {
        var first = Create("one");
        var second = Create("two");
        var result = RenameEntriesHandler.Execute(new(root.FullName,
            [new("one", "a", false), new("two", "b", false)]), (from, to, _) =>
        {
            if (Path.GetFileName(to) == "b" || blockRecovery && to == first.FullPath)
            {
                throw new IOException();
            }
            File.Move(from, to);
        });
        Assert.NotNull(result.Error);
        Assert.Equal("two", File.ReadAllText(second.FullPath));
        if (blockRecovery)
        {
            var remaining = Assert.Single(result.Changes);
            Assert.Contains(remaining.Target, result.Error, StringComparison.Ordinal);
            Assert.Equal("one", File.ReadAllText(Path.Combine(root.FullName, remaining.Target)));
        }
        else
        {
            Assert.Empty(result.Changes);
            Assert.Equal("one", File.ReadAllText(first.FullPath));
        }
        Assert.Equal(2, root.GetFiles().Length);
    }

    [Fact]
    public async Task MixedRenameRelocatesTabsHistoryAndPinsOncePerPath()
    {
        var services = new ServiceCollection();
        services.AddUOMediator(typeof(ListDirectoryHandler).Assembly);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var browser = new BrowserViewModel(scope.ServiceProvider.GetRequiredService<IRequestDispatcher>());
        var first = root.CreateSubdirectory("A");
        var child = first.CreateSubdirectory("child");
        var second = root.CreateSubdirectory("B");
        Create("notes");
        await browser.OpenDirectoryAsync(first.FullName);
        await browser.OpenDirectoryAsync(child.FullName);
        var tab = browser.ActiveTab;
        Assert.True(browser.PinFolder(first.FullName));
        await browser.OpenTabAsync(root.FullName);
        var result = await browser.RenameAsync(new(root.FullName,
            [new("A", "B", true), new("B", "A", true), new("notes", "renamed", false)]));
        Assert.Null(result.Error);
        Assert.Equal(Path.Combine(second.FullName, "child"), tab.CurrentPath);
        Assert.True(browser.IsFolderPinned(second.FullName));
        Assert.False(browser.IsFolderPinned(first.FullName));
        Assert.Contains(browser.Entries, x => x.Name == "renamed");
        browser.SelectTab(tab);
        await browser.GoBackAsync();
        Assert.Equal(second.FullName, browser.CurrentPath);
    }

    public void Dispose() => root.Delete(true);
}
