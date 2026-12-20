using System.Security.Cryptography;
using System.Text;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class SharedRulesTests
{
    [Fact]
    public void SharedRules_MatchBaselineGridAndScanPatterns()
    {
        foreach (var width in new double[] { double.NaN, double.PositiveInfinity, -1, 0, 0.5, 44, 54, 100, 732, 1000, 1920, 3840 })
        foreach (var padding in new double[] { double.NaN, -1, 0, 10, 100 })
        foreach (var scale in new double[] { double.NaN, 0, 1, 1.25, 1.5, 1.75, 2, 2.5 })
        for (var size = 0; size <= 11; size++)
        {
            var expected = BaselineGridLayout.Calculate(width, padding, size, scale);
            var actual = DlssSwapper.Shared.ResponsiveGridLayout.Calculate(width, padding, size, scale);
            Assert.Equal(expected.ColumnCount, actual.ColumnCount);
            Assert.Equal(expected.CellWidth, actual.CellWidth);
            Assert.Equal(expected.CardWidth, actual.CardWidth);
            Assert.Equal(expected.CardHeight, actual.CardHeight);
            Assert.Equal(expected.CellHeight, actual.CellHeight);
            if (padding == 0)
            {
                var linux = DlssSwapper.Linux.Cli.Core.ResponsiveGridLayout.Calculate(width, size, scale);
                Assert.Equal(actual.CellWidth, linux.CellWidth);
                Assert.Equal(actual.CardHeight, linux.CardHeight);
            }
        }

        Assert.Equal(82, ScanPatternRules.BuiltInPatterns.Count);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', ScanPatternRules.BuiltInPatterns))));
        Assert.Equal("079034F26AB15CA1EBF03D508DC2BF27EC47A69DABC8A66595C2B32FB4809A67", fingerprint);
        var patterns = new[] { "*/binaries/*", "Game/binaries/win64", "*/binaries/*", "*/custom/deep/bin", "Other/custom/deep/bin", "../escape", "C:/root", "*/CUSTOM/deep/bin" };
        var custom = FastScanPatternIndex.NormalizeCustomPatterns(patterns);
        Assert.Equal(new[] { "*/custom/deep/bin" }, custom);
        var retained = ScanPatternRules.RemoveSubsumed(["", "*", "*/*", "*/custom/deep", "name/custom/deep", "name/custom/deep/extra"], p => p, '/');
        Assert.Equal(new[] { "", "*", "*/*", "*/custom/deep", "name/custom/deep/extra" }, retained);
        var reduced = ScanPatternRules.RemoveSubsumed(ScanPatternRules.BuiltInPatterns, p => p, '/');
        foreach (var pattern in ScanPatternRules.BuiltInPatterns)
        {
            Assert.Contains(pattern, reduced);
        }

        Assert.False(ScanPatternRules.TryCreateAdaptivePattern(Path.Combine("..", "outside"), '/', true, out _));
        Assert.True(ScanPatternRules.TryCreateAdaptivePattern(Path.Combine("Game", "Custom", "Bin"), '/', true, out var adaptive));
        Assert.Equal("*/custom/bin", adaptive);
        Assert.True(ScanPatternRules.TryCreateAdaptivePattern(Path.Combine("Game", "Custom", "Bin"), Path.DirectorySeparatorChar, false, out adaptive));
        Assert.Equal(string.Join(Path.DirectorySeparatorChar, "*", "Custom", "Bin"), adaptive);
    }
}
