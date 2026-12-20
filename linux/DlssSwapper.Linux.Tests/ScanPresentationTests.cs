using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ScanPresentationTests
{
    [Fact]
    public void ScanPresentation_DistinguishesEmptyUnavailableAndWarningStates()
    {
        var empty = new ScanResult(new SelectedGame("Game", "fixture", null), [], []);
        var failed = empty with { Warnings = ["Access denied: fixture"] };
        Assert.Null(ScanPresentation.Problem(empty, true));
        Assert.Equal("Scan has warnings", ScanPresentation.Problem(failed, true));
        Assert.Equal("Game folder unavailable", ScanPresentation.Problem(empty, false));
        Assert.Contains("Access denied: fixture", ScanPresentation.Detail(failed), StringComparison.Ordinal);
    }
}
