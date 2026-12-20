using System.Text.Json;
using DLSS_Swapper.Data;
using Xunit;

namespace DllRegistry.Tests;

public sealed class DllRegistryContractTests
{
    static readonly (GameAssetType Type, int Id, int Backup, string File, string Key)[] ExpectedFamilies =
    [
        (GameAssetType.DLSS, 1, 9, "nvngx_dlss.dll", "dlss"),
        (GameAssetType.DLSS_G, 2, 10, "nvngx_dlssg.dll", "dlss_g"),
        (GameAssetType.DLSS_D, 3, 11, "nvngx_dlssd.dll", "dlss_d"),
        (GameAssetType.FSR_31_DX12, 4, 12, "amd_fidelityfx_dx12.dll", "fsr_31_dx12"),
        (GameAssetType.FSR_31_VK, 5, 13, "amd_fidelityfx_vk.dll", "fsr_31_vk"),
        (GameAssetType.XeSS, 6, 14, "libxess.dll", "xess"),
        (GameAssetType.XeSS_FG, 8, 16, "libxess_fg.dll", "xess_fg"),
        (GameAssetType.XeSS_DX11, 17, 18, "libxess_dx11.dll", "xess_dx11"),
        (GameAssetType.XeLL, 7, 15, "libxell.dll", "xell"),
    ];

    [Fact]
    public void NineFamilies_PreserveIdsKeysCollectionsAndCaseSensitivity()
    {
        var manifest = new Manifest();
        var manager = new DLLManager();

        Assert.Equal(9, DllFamilyRegistry.All.Count);
        foreach (var item in ExpectedFamilies)
        {
            var family = DllFamilyRegistry.Get(item.Type);
            Assert.Equal(item.Id, (int)family.Type);
            Assert.Equal(item.Backup, (int)family.BackupType);
            Assert.Equal(item.File, family.FileName);
            Assert.Same(family, DllFamilyRegistry.FindFile(item.File));

            var record = new DLLRecord { VersionNumber = (ulong)item.Id };
            family.ManifestRecords(manifest).Add(record);
            family.Records(manager).Add(record);
            Assert.Same(family.Records(manager), family.Records(manager));
            Assert.Equal("General_Name_" + item.Type, family.NameResourceKey);
        }

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(manifest));
        foreach (var item in ExpectedFamilies)
        {
            Assert.Equal((ulong)item.Id, json.RootElement.GetProperty(item.Key)[0].GetProperty("VersionNumber").GetUInt64());
        }

        Assert.True(json.RootElement.TryGetProperty("known_dlls", out _));
        Assert.Null(DllFamilyRegistry.Find(GameAssetType.Unknown));
        Assert.Null(DllFamilyRegistry.FindFile("NVNGX_DLSS.DLL"));
    }

    [Fact]
    public void DllRecordSelection_AppliesDevFilterTieBreakAndEmptyHandling()
    {
        foreach (var item in ExpectedFamilies)
        {
            foreach (var debug in new[] { false, true })
            {
                var low = new DLLRecord { AssetType = item.Type, IsDevFile = debug, VersionNumber = 1, DisplayVersionVersion = new(3, 1) };
                var high = new DLLRecord { AssetType = item.Type, IsDevFile = debug, VersionNumber = 2, DisplayVersionVersion = new(3, 2) };
                var filtered = new DLLRecord { AssetType = item.Type, IsDevFile = !debug, VersionNumber = 100, DisplayVersionVersion = new(9, 0) };
                Assert.Same(high, DllRecordSelection.FindLatest([low, high, filtered], DllRecordSelectionPolicy.LibraryVersion, debug));
                Assert.Same(high, DllRecordSelection.FindLatest([high, high with { }], DllRecordSelectionPolicy.LibraryVersion, debug));
            }
        }

        Assert.Null(DllRecordSelection.FindLatest([], DllRecordSelectionPolicy.LibraryVersion));
    }

    [Theory]
    [InlineData(GameAssetType.FSR_31_DX12)]
    [InlineData(GameAssetType.FSR_31_VK)]
    [InlineData(GameAssetType.FSR_31_DX12_BACKUP)]
    [InlineData(GameAssetType.FSR_31_VK_BACKUP)]
    public void DllRecordSelection_FsrDisplayPrecedenceAndBatchCompareTo(GameAssetType type)
    {
        var displayNewer = new DLLRecord { AssetType = type, VersionNumber = 1, DisplayVersionVersion = new(3, 2) };
        var fileNewer = new DLLRecord { AssetType = type, VersionNumber = 2, DisplayVersionVersion = new(3, 1) };
        Assert.Same(displayNewer, DllRecordSelection.FindLatest([fileNewer, displayNewer], DllRecordSelectionPolicy.LibraryVersion));
        Assert.Same(fileNewer, DllRecordSelection.FindLatest([displayNewer, fileNewer], DllRecordSelectionPolicy.BatchRecordOrder));
    }
}
