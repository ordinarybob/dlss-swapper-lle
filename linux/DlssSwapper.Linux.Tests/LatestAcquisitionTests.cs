using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class LatestAcquisitionTests
{
    [Fact]
    public void LatestSelection_KeepsRegularAndDebugTracksAndTruthfulSummaries()
    {
        var regular = new DllCatalogEntry(DllType.Dlss, "3.10", 310, new string('a', 32), new string('b', 32),
            new Uri("https://example.invalid/fixture.zip"), 1, 1, true, false);
        var debug = regular with { VersionNumber = 309, Version = "3.9", IsDevFile = true, Md5 = new string('c', 32) };
        Assert.Equal("v2.5 (preview)", DllReleaseDisplay.Name(regular with { Version = "2.5.0.0", AdditionalLabel = "preview" }));
        Assert.Equal("v3.9 (Debug) (Untrusted)", DllReleaseDisplay.Name(debug with { IsSignatureValid = false }));
        Assert.Equal("v3.1.4 (v1.0.1.41314)", DllReleaseDisplay.Name(regular with { Type = DllType.Fsr31Dx12, Version = "1.0.1.41314", InternalName = "3.1.4" }));
        Assert.Equal("v1.0", DllReleaseDisplay.Name(regular with { Version = "1.0.0.0" }));
        var old = regular with { VersionNumber = 308 };
        var imported = regular with { VersionNumber = 999, IsImported = true };
        var selected = LibraryDownloadWorkflow.SelectLatestEligible([old, debug, regular, imported]);
        Assert.Equal(2, selected.Count);
        Assert.Contains(regular, selected);
        Assert.Contains(debug, selected);
        Assert.Equal(regular, Assert.Single(LibraryDownloadWorkflow.SelectLatestEligible([regular, old])));
        var summary = LibraryDownloadWorkflow.Describe([
            new(regular, LibraryDownloadStatus.Cached),
            new(debug, LibraryDownloadStatus.Downloaded),
        ]);
        Assert.DoesNotContain(regular.Md5[..8], summary, StringComparison.Ordinal);
        Assert.Contains("(Debug)", summary, StringComparison.Ordinal);
        Assert.Contains(debug.Md5[..8], summary, StringComparison.Ordinal);
        Assert.StartsWith("No new files", LibraryDownloadWorkflow.Describe([new(debug, LibraryDownloadStatus.Cached)]), StringComparison.Ordinal);
    }
}
