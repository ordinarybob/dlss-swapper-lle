using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineComponentDescriptionTests
{
    [Fact]
    public void Descriptions_CoverAllSupportedComponentsCaseInsensitively()
    {
        var descriptions = new HashSet<string>(StringComparer.Ordinal);
        var fallback = StreamlineComponentDescriptions.GetDescription("unknown.dll");
        foreach (var fileName in StreamlineComponentSet.FileNames)
        {
            var description = StreamlineComponentDescriptions.GetDescription(fileName);
            Assert.False(string.IsNullOrWhiteSpace(description));
            Assert.NotEqual(fallback, description);
            Assert.True(descriptions.Add(description), $"Duplicate component description: {fileName}.");
            Assert.Equal(description, StreamlineComponentDescriptions.GetDescription(fileName.ToUpperInvariant()));
        }

        Assert.Equal(11, descriptions.Count);
    }
}
