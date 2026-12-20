using System.Globalization;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

[Collection("ProcessState")]
public sealed class TranslationsTests
{
    [Fact]
    public void Translations_AllBundlesFallbackRtlAndSavedLanguage()
    {
        Assert.Equal(25, Translations.Languages.Count);
        foreach (var language in Translations.Languages)
        {
            var text = new Translations(language);
            Assert.NotEqual("missing", text.Get("General_Cancel", "missing"));
            Assert.NotEmpty(text.Values);
            Assert.Contains(text.Values.Keys, key => key.StartsWith("Linux_", StringComparison.Ordinal));
            Assert.Equal(language is "ar-SA" or "ar-SY" or "fa-IR" or "he-IL", text.RightToLeft);
        }

        var fallback = new Translations("unsupported");
        var hostCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("1,5 MiB", new Translations("fr-FR").Format("Linux_LibrarySize", "missing", 1.5));
            Assert.Equal("1.5 MiB", new Translations("en-US").Format("Linux_LibrarySize", "missing", 1.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = hostCulture;
        }

        var fixture = new Translations("en-US");
        Assert.Equal("Add\nGames", fixture.Get("Linux_Xaml_30", ""));
        Assert.Equal("Deep\nScan", fixture.Get("Linux_Xaml_33", ""));
        var fixtureValues = (Dictionary<string, string>)fixture.Values;
        fixtureValues["Linux_ImportSummary"] = "accepted={0}; rejected={1}\n";
        fixtureValues["Linux_NotImported"] = "REJECTED";
        fixtureValues["Linux_NoDownloads"] = "NOTHING ACQUIRED";
        fixtureValues["Linux_NoResults"] = "EMPTY REPORT";
        var import = DllImportSources.Describe([new("fixture.dll", false, "failure detail")], fixture);
        Assert.Equal("accepted=0; rejected=1\nREJECTED: fixture.dll: failure detail", import);
        Assert.StartsWith("NOTHING ACQUIRED", LibraryDownloadWorkflow.Describe([], translations: fixture), StringComparison.Ordinal);
        Assert.Equal("EMPTY REPORT", OperationReport.Describe([], fixture));
        Assert.Equal("No operation results.", OperationReport.Describe([]));
        Assert.Equal("7 selected", fallback.Format("GamesPage_SelectionMode_CountTemplate", "{0} selected", 7));
        Assert.Equal("Readable fallback", fallback.Format("GamesPage_SelectionMode_CountTemplate", "Readable fallback"));
        Assert.Equal("en-US", fallback.Language);
        Assert.Equal("Cancel", fallback.Get("General_Cancel", "missing"));
        Assert.Equal("Readable fallback", fallback.Get("missing-key", "Readable fallback"));
        var root = Directory.CreateTempSubdirectory("lle-translations-");
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(root.FullName));
            foreach (var language in new[] { "ar-SA", "he-IL" })
            {
                library.UpdateState(state => state.Language = language);
                Assert.Equal(language, new PersistentLibrary(new LibraryStateStore(root.FullName)).State.Language);
            }
        }
        finally
        {
            root.Delete(true);
        }
    }
}
