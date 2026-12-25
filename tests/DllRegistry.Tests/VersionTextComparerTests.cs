using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class VersionTextComparerTests
{
    [Fact]
    public void Compare_OrdersAsciiNumericVersionsAndHandlesNonAsciiUnicodeDigitsWithoutThrowing()
    {
        var comparer = VersionTextComparer.Instance;

        Assert.True(comparer.Compare("3.1.4", "3.1.2") > 0);
        Assert.True(comparer.Compare("310.9.16.0", "3.10.0.0") > 0);
        Assert.Equal(0, comparer.Compare("v3.1.4", "3.1.4.0"));

        // Non-ASCII Unicode digits (Arabic-Indic, fullwidth) must never throw FormatException in BigInteger.Parse.
        Assert.Equal(0, comparer.Compare("١٢٣", "١٢٣"));
        Assert.Equal(0, comparer.Compare("１２３", "１２３"));
        Assert.True(comparer.Compare("3.1.4", "١٢٣") > 0);
        Assert.True(comparer.Compare("3.1.4", "3.١.2") > 0);
        Assert.True(comparer.Compare("3.1.4", "3.１.2") > 0);
    }
}
