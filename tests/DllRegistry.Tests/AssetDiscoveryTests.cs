using DLSS_Swapper.Data;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class AssetDiscoveryTests
{
    [Fact]
    public async Task AssetPathIndex_FindsAllStreamlineComponentsAndMixedNestedDlls()
    {
        var root = Directory.CreateTempSubdirectory("streamline-discovery-tests-").FullName;
        try
        {
            var definitions = GameAssetPathIndex.GetAssetFiles().ToArray()
                .Where(file => file.FileName.StartsWith("sl.", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(11, definitions.Length);

            foreach (var file in definitions)
            {
                File.WriteAllText(Path.Combine(root, file.FileName), "non-executable discovery fixture");
                Assert.True(GameAssetPathIndex.TryGetAssetType(file.FileName.ToUpperInvariant(), out var type));
                Assert.Equal(file.AssetType, type);
            }

            var scan = GameAssetPathIndex.PrepareFind(root);
            var candidates = await scan.ExecuteCandidatesAsync();
            var exhaustive = await scan.ExecuteAsync();
            foreach (var results in new[] { candidates, exhaustive })
            {
                Assert.Equal(11, results.Count);
                Assert.All(definitions, file => Assert.Contains(results, result => result.AssetType == file.AssetType));
            }

            var nested = Directory.CreateDirectory(Path.Combine(root, "unusual", "deep", "location")).FullName;
            File.WriteAllText(Path.Combine(nested, "sl.reflex.dll"), "nested fixture");
            File.WriteAllText(Path.Combine(nested, "nvngx_dlss.dll"), "ordinary fixture");
            File.WriteAllText(Path.Combine(nested, "unrelated.dll"), "ignored fixture");

            exhaustive = await GameAssetPathIndex.PrepareFind(root).ExecuteAsync();
            Assert.Equal(13, exhaustive.Count);
            Assert.Single(exhaustive, asset => asset.AssetType == GameAssetType.DLSS);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CandidatePathIndex_NormalizesCustomPatternsAndDiscoversMatchingDirectory()
    {
        var root = Directory.CreateTempSubdirectory("candidate-path-index-tests-").FullName;
        var previous = DLSS_Swapper.Settings.Instance.CustomGameAssetDirectoryPatterns;
        try
        {
            var customDir = Directory.CreateDirectory(Path.Combine(root, "CustomEngine", "Plugins", "SubDir")).FullName;
            File.WriteAllText(Path.Combine(customDir, "nvngx_dlss.dll"), "fixture");

            var normalized = GameAssetCandidatePathIndex.NormalizeCustomDirectoryPatterns(
                ["CustomEngine/Plugins/SubDir", "./bad", "../escape", "C:drive", "customengine\\plugins\\subdir"]);
            Assert.Single(normalized);

            DLSS_Swapper.Settings.Instance.CustomGameAssetDirectoryPatterns = ["CustomEngine/Plugins/SubDir"];
            var found = GameAssetCandidatePathIndex.EnumerateCandidates(root);
            Assert.Single(found, asset => asset.AssetType == GameAssetType.DLSS);
        }
        finally
        {
            DLSS_Swapper.Settings.Instance.CustomGameAssetDirectoryPatterns = previous;
            Directory.Delete(root, recursive: true);
        }
    }
}
