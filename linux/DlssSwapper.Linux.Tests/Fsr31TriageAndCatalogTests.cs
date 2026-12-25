using System.Text.Json.Nodes;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class Fsr31TriageAndCatalogTests
{
    [Fact]
    public void DllCatalog_And_GameTriageFilter_OrderFsr31ByInternalNameAndMatchDlssV1Line()
    {
        using var temporary = new TemporaryDirectory();
        var path = TestSupport.WriteManifest(temporary.Path, "fsr31-ordering-fixture"u8.ToArray());
        var document = JsonNode.Parse(File.ReadAllText(path))!;

        var fsrSeed = document["fsr_31_dx12"]![0]!;
        var fsr312HigherPe = fsrSeed.DeepClone();
        fsr312HigherPe["version"] = "1.0.2.38022";
        fsr312HigherPe["version_number"] = 281474976879750UL;
        fsr312HigherPe["internal_name"] = "3.1.2";
        fsr312HigherPe["md5_hash"] = new string('1', 32);

        var fsr314OlderBuild = fsrSeed.DeepClone();
        fsr314OlderBuild["version"] = "1.0.1.41314";
        fsr314OlderBuild["version_number"] = 281474976817506UL;
        fsr314OlderBuild["internal_name"] = "3.1.4";
        fsr314OlderBuild["md5_hash"] = new string('2', 32);

        var fsr314NewerBuild = fsrSeed.DeepClone();
        fsr314NewerBuild["version"] = "1.0.1.42386";
        fsr314NewerBuild["version_number"] = 281474976818578UL;
        fsr314NewerBuild["internal_name"] = "3.1.4";
        fsr314NewerBuild["md5_hash"] = new string('3', 32);

        document["fsr_31_dx12"] = new JsonArray(fsr312HigherPe, fsr314OlderBuild, fsr314NewerBuild);

        var dlssSeed = document["dlss"]![0]!;
        var dlss310 = dlssSeed.DeepClone();
        dlss310["version"] = "310.9.16.0";
        dlss310["version_number"] = 8725724278042869760UL;
        dlss310["md5_hash"] = new string('4', 32);
        document["dlss"] = new JsonArray(dlss310);

        File.WriteAllText(path, document.ToJsonString());
        var catalog = DllCatalog.Load(path);

        var ordered = catalog.GetEntries(DllType.Fsr31Dx12);
        Assert.Equal(3, ordered.Count);
        Assert.Equal("1.0.1.42386", ordered[0].Version);
        Assert.Equal("3.1.4", ordered[0].InternalName);
        Assert.Equal("1.0.1.41314", ordered[1].Version);
        Assert.Equal("1.0.2.38022", ordered[2].Version);
        Assert.Equal("1.0.1.42386", catalog.GetLatest(DllType.Fsr31Dx12).Version);

        var game = new SelectedGame("Fixture", temporary.Path, null);
        var dllPath = Path.Combine(temporary.Path, "amd_fidelityfx_dx12.dll");

        // Exact latest FSR 3.1.4 (1.0.1.42386) is up to date both hashed and unhashed (fast scan).
        var latestHashed = new ScanResult(game, [new DetectedDll(DllType.Fsr31Dx12, dllPath, "amd_fidelityfx_dx12.dll", new string('3', 32), "1.0.1.42386")], []);
        var latestUnhashed = new ScanResult(game, [new DetectedDll(DllType.Fsr31Dx12, dllPath, "amd_fidelityfx_dx12.dll", string.Empty, "1.0.1.42386")], []);
        Assert.False(GameTriageFilter.HasUpdatesAvailable(latestHashed, catalog));
        Assert.False(GameTriageFilter.HasUpdatesAvailable(latestUnhashed, catalog));

        // Older FSR 3.1.2 (even with higher PE version 1.0.2.38022) IS outdated relative to 3.1.4.
        var fsr312Hashed = new ScanResult(game, [new DetectedDll(DllType.Fsr31Dx12, dllPath, "amd_fidelityfx_dx12.dll", new string('1', 32), "1.0.2.38022")], []);
        var fsr312Unhashed = new ScanResult(game, [new DetectedDll(DllType.Fsr31Dx12, dllPath, "amd_fidelityfx_dx12.dll", string.Empty, "1.0.2.38022")], []);
        Assert.True(GameTriageFilter.HasUpdatesAvailable(fsr312Hashed, catalog));
        Assert.True(GameTriageFilter.HasUpdatesAvailable(fsr312Unhashed, catalog));

        // Earlier FSR 3.1.4 build (1.0.1.41314) is outdated relative to newer 3.1.4 build (1.0.1.42386).
        var fsr314Older = new ScanResult(game, [new DetectedDll(DllType.Fsr31Dx12, dllPath, "amd_fidelityfx_dx12.dll", new string('2', 32), "1.0.1.41314")], []);
        Assert.True(GameTriageFilter.HasUpdatesAvailable(fsr314Older, catalog));

        // DLSS v1 (1.0.10.0) must not be flagged outdated against a DLSS v3-only catalog.
        var dlssV1Scan = new ScanResult(game, [new DetectedDll(DllType.Dlss, Path.Combine(temporary.Path, "nvngx_dlss.dll"), "nvngx_dlss.dll", new string('5', 32), "1.0.10.0")], []);
        Assert.False(GameTriageFilter.HasUpdatesAvailable(dlssV1Scan, catalog));
    }
}
