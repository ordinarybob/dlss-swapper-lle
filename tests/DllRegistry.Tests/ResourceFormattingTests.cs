using System.Globalization;
using DLSS_Swapper.Helpers;
using Xunit;

namespace DllRegistry.Tests;

public sealed class ResourceFormattingTests
{
    [Fact]
    public void FormatWithFallback_HandlesLocalizedBrokenMissingThrowingAndCultureFormatting()
    {
        var errors = 0;
        string Format(string text, string fallback, params object[] args) =>
            ResourceHelper.FormatWithFallback(() => text, () => fallback, _ => errors++, args);

        Assert.Equal("Localized path", Format("Localized {0}", "English {0}", "path"));
        Assert.Equal("Could not save path", Format("Broken {", "Could not save {0}", "path"));
        Assert.Equal("Could not save path: disk full", Format("{9}", "Could not save {0}: {1}", "path", "disk full"));
        Assert.Equal("Fallback path", Format("", "Fallback {0}", "path"));
        Assert.EndsWith("path; disk full", Format("{", "{", "path", "disk full"));
        Assert.Equal("Unable to display this message.", Format("", ""));
        Assert.Equal("Fallback details", ResourceHelper.FormatWithFallback(
            () => throw new InvalidOperationException(),
            () => "Fallback {0}",
            _ => errors++,
            "details"));

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal("1,5", Format("{0:0.0}", "", 1.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        Assert.Equal(5, errors);
    }
}
