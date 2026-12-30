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

    [Fact]
    public void LatestSelection_UsesFsr31InternalNameOrdering()
    {
        var dx12Older = new DllCatalogEntry(
            DllType.Fsr31Dx12, "1.0.2.38022", 281474976879750UL, new string('1', 32), new string('2', 32),
            new Uri("https://example.invalid/fsr312.zip"), 1, 1, true, false, InternalName: "3.1.2");
        var dx12Newer = new DllCatalogEntry(
            DllType.Fsr31Dx12, "1.0.1.41314", 281474976817506UL, new string('3', 32), new string('4', 32),
            new Uri("https://example.invalid/fsr314.zip"), 1, 1, true, false, InternalName: "3.1.4");
        var vkOlder = dx12Older with { Type = DllType.Fsr31Vulkan, Md5 = new string('5', 32), ZipMd5 = new string('6', 32) };
        var vkNewer = dx12Newer with { Type = DllType.Fsr31Vulkan, Md5 = new string('7', 32), ZipMd5 = new string('8', 32) };

        var selected = LibraryDownloadWorkflow.SelectLatestEligible([dx12Older, dx12Newer, vkOlder, vkNewer]);
        Assert.Equal(2, selected.Count);
        Assert.Contains(dx12Newer, selected);
        Assert.Contains(vkNewer, selected);
    }
}
