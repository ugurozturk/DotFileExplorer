using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using DotFileExplorer.Presentation;
using Xunit;

namespace DotFileExplorer.Tests;

public sealed class LocalizationTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData("system", "tr-TR", "tr")]
    [InlineData("system", "tr-CY", "tr")]
    [InlineData("system", "en-GB", "en")]
    [InlineData("system", "fr-FR", "en")]
    [InlineData("tr", "en-US", "tr")]
    [InlineData("en", "tr-TR", "en")]
    public void ResolvesLanguageAtStartup(string preference, string system, string expected)
    {
        Assert.Equal(expected, Program.ResolveLanguage(preference, CultureInfo.GetCultureInfo(system)).Name);
    }

    [Theory]
    [InlineData("tr", "Ayarlar", "Yeni klasör", "1 öğe", "2 öğe")]
    [InlineData("en", "Settings", "New folder", "1 item", "2 items")]
    public void LanguageAppliesToBothAssembliesOnReopen(string code, string settings, string folder,
        string singular, string plural)
    {
        var store = new JsonSettingsService(root.FullName);
        Assert.Equal("system", store.Load().Language);
        var initial = CultureInfo.CurrentUICulture;
        store.Save(new() { Language = code, VerifyTransferHash = true });
        Assert.Equal(initial, CultureInfo.CurrentUICulture);

        var saved = new JsonSettingsService(root.FullName).Load();
        Assert.Equal(code, saved.Language);
        Assert.True(saved.VerifyTransferHash);
        var draft = new SettingsViewModel(saved);
        draft.Reset();
        Assert.Equal("system", draft.Draft.Language);
        Assert.Equal(code, store.Load().Language);

        CultureInfo.CurrentUICulture = Program.ResolveLanguage(saved.Language, initial);
        Assert.Equal(settings, Strings.Settings);
        Assert.Equal(folder, Core.Strings.NewFolder);
        Assert.Equal(singular, TextFormat.Count(Strings.ItemsOne, Strings.Items, 1));
        Assert.Equal(plural, TextFormat.Count(Strings.ItemsOne, Strings.Items, 2));
    }

    [Theory]
    [InlineData("""{"VerifyTransferHash":true}""")]
    [InlineData("""{"Language":"xx","VerifyTransferHash":true}""")]
    [InlineData("""{"Language":null,"VerifyTransferHash":true}""")]
    public void OlderOrUnknownLanguagePreservesOtherPreferences(string json)
    {
        File.WriteAllText(Path.Combine(root.FullName, "settings.json"), json);
        var settings = new JsonSettingsService(root.FullName).Load();
        Assert.Equal("system", settings.Language);
        Assert.True(settings.VerifyTransferHash);
    }

    [Fact]
    public void TurkishResourcesCoverAllEnglishKeysAndArguments()
    {
        CheckResources(Strings.ResourceManager);
        CheckResources(Core.Strings.ResourceManager);
    }

    private static void CheckResources(ResourceManager manager)
    {
        var english = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var turkish = manager.GetResourceSet(CultureInfo.GetCultureInfo("tr"), true, false)!;
        Assert.Equal(english.Cast<DictionaryEntry>().Count(), turkish.Cast<DictionaryEntry>().Count());
        foreach (DictionaryEntry entry in english)
        {
            var key = (string)entry.Key;
            var translation = turkish.GetString(key);
            Assert.False(string.IsNullOrWhiteSpace(translation), key);
            Assert.Equal(CompositeFormat.Parse((string)entry.Value!).MinimumArgumentCount,
                CompositeFormat.Parse(translation).MinimumArgumentCount);
        }
    }
}
