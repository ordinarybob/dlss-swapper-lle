using DLSS_Swapper.Data;
using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DllRegistry.Tests;

public sealed class StreamlineMetadataTests
{
    [Theory]
    [InlineData("sl.common.dll", GameAssetType.Streamline_Common, 53)]
    [InlineData("sl.deepdvc.dll", GameAssetType.Streamline_DeepDVC, 51)]
    [InlineData("sl.directsr.dll", GameAssetType.Streamline_DirectSR, 49)]
    [InlineData("sl.dlss.dll", GameAssetType.Streamline_DLSS, 47)]
    [InlineData("sl.dlss_d.dll", GameAssetType.Streamline_DLSS_D, 45)]
    [InlineData("sl.dlss_g.dll", GameAssetType.Streamline_DLSS_G, 43)]
    [InlineData("sl.interposer.dll", GameAssetType.Streamline_Interposer, 41)]
    [InlineData("sl.nis.dll", GameAssetType.Streamline_NIS, 39)]
    [InlineData("sl.nvperf.dll", GameAssetType.Streamline_NvPerf, 37)]
    [InlineData("sl.pcl.dll", GameAssetType.Streamline_PCL, 35)]
    [InlineData("sl.reflex.dll", GameAssetType.Streamline_Reflex, 33)]
    public void StreamlineMetadata_MapsAllElevenSdkComponents(string fileName, GameAssetType type, int id)
    {
        var definition = StreamlineAssetMetadata.FindFile(Path.Combine("fixture", fileName.ToUpperInvariant()));
        Assert.NotNull(definition);
        Assert.Equal(type, definition.Type);
        Assert.Equal(id, (int)type);
        Assert.Equal(definition.DisplayName, StreamlineAssetMetadata.GetDisplayName(type));
        Assert.Null(DllFamilyRegistry.Find(type));
        Assert.StartsWith("Streamline ", definition.DisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public void StreamlineMetadata_IgnoresUnrelatedFilesAndTypes()
    {
        Assert.Null(StreamlineAssetMetadata.FindFile("nvngx_dlss.dll"));
        Assert.Null(StreamlineAssetMetadata.FindFile("sl.unknown.dll"));
        Assert.Null(StreamlineAssetMetadata.GetDisplayName(GameAssetType.DLSS));
    }
}
