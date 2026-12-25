using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class VersionTextTests
{
    [Fact]
    public void VersionTextComparer_SortsNumerically()
    {
        var comparer = VersionTextComparer.Instance;
        foreach (var pair in new[] { ("3.10", "3.9"), ("310.9", "31.10"), ("2,12,0,0", "2.9.0.0"), ("99999999999999999999.1", "99.1"), ("v2.1", "unknown") })
        {
            Assert.True(comparer.Compare(pair.Item1, pair.Item2) > 0, $"Expected {pair.Item1} > {pair.Item2}");
            Assert.True(comparer.Compare(pair.Item2, pair.Item1) < 0, $"Expected {pair.Item2} < {pair.Item1}");
        }

        Assert.Equal(0, comparer.Compare("v2.12", "2.12.0.0"));
        Assert.True(comparer.Compare(null, "1.0") < 0);

        // Non-ASCII Unicode digits (Arabic-Indic / fullwidth) are ignored as separators rather than throwing FormatException.
        Assert.Equal(0, comparer.Compare("١٢٣", "١٢٣"));
        Assert.True(comparer.Compare("3.1.4", "3.١.2") < 0);
        Assert.True(comparer.Compare("3.2.4", "3.١.1") > 0);
        Assert.True(comparer.Compare("3.1.4", "１２３") > 0);
    }
}
