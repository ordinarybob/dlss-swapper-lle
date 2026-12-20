using DLSS_Swapper.Data;
using Xunit;

namespace DllRegistry.Tests;

public sealed class DiscoveryMetadataTests
{
    [Fact]
    public void DiscoveryMetadata_HandlesMissingStateFallbacksThumbnailsAndSteamRemovalPolicy()
    {
        Assert.False(DiscoveryMetadata.HasBattleNetInstallationState(null, "game"));
        Assert.False(DiscoveryMetadata.HasBattleNetInstallationState(true, null));
        Assert.True(DiscoveryMetadata.HasBattleNetInstallationState(false, "game"));

        Assert.Equal("Known", DiscoveryMetadata.BattleNetTitle("Known", "Aggregate", "folder"));
        Assert.Equal("Aggregate", DiscoveryMetadata.BattleNetTitle("", "Aggregate", "folder"));
        Assert.Equal("folder", DiscoveryMetadata.BattleNetTitle(null, null, "folder"));

        Assert.Equal(string.Empty, DiscoveryMetadata.UbisoftThumbnail(null, null));
        Assert.Equal(string.Empty, DiscoveryMetadata.UbisoftThumbnail("missing", null));
        Assert.EndsWith("/cover.PNG", DiscoveryMetadata.UbisoftThumbnail("cover.PNG", null));

        var translations = new Dictionary<string, Dictionary<string, string>>
        {
            ["default"] = new() { ["thumbnail"] = "cover.jpg" },
        };
        Assert.EndsWith("/cover.jpg", DiscoveryMetadata.UbisoftThumbnail("thumbnail", translations));

        var source = Path.GetFullPath(Path.Combine("fixtures", "steamapps"));
        var game = Path.Combine(source, "common", "Game");
        Assert.False(DiscoveryMetadata.CanRemoveSteamCache(game, false, [source]));
        Assert.False(DiscoveryMetadata.CanRemoveSteamCache(game, true, []));
        Assert.False(DiscoveryMetadata.CanRemoveSteamCache(game, true, [source + "-other"]));
        Assert.False(DiscoveryMetadata.CanRemoveSteamCache(Path.Combine(source, "common-other", "Game"), true, [source]));
        Assert.True(DiscoveryMetadata.CanRemoveSteamCache(game, true, [source]));
    }
}
