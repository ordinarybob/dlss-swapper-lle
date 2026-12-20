using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class GameViewPolicyTests
{
    [Fact]
    public void Policy_PreservesOwnershipHiddenFilterAndSelectAllRules()
    {
        var game = new SelectedGame("Game", "fixture", "10");
        foreach (var pair in new[]
                 {
                     (GameProvider.Epic, "Epic Games Store"),
                     (GameProvider.Gog, "GOG"),
                     (GameProvider.Ubisoft, "Ubisoft Connect"),
                     (GameProvider.Ea, "EA App"),
                     (GameProvider.BattleNet, "Battle.net"),
                     (GameProvider.Xbox, "Xbox App"),
                 })
        {
            Assert.Equal(pair.Item2, GameViewPolicy.LibraryName(game with { ProviderIdentity = new(pair.Item1, "id") }, false));
        }

        Assert.Equal("Manually Added", GameViewPolicy.LibraryName(game, true));
        Assert.Equal("Steam", GameViewPolicy.LibraryName(game, false));
        foreach (var hidden in new[] { false, true })
        foreach (var only in new[] { false, true })
        foreach (var include in new[] { false, true })
        {
            Assert.Equal(only ? hidden : !hidden || include, GameViewPolicy.MatchesHidden(hidden, only, include));
        }

        Assert.True(GameViewPolicy.IsSteam(game, false));
        Assert.False(GameViewPolicy.IsSteam(game, true));
        Assert.False(GameViewPolicy.IsSteam(game with { SteamAppId = null }, false));
        Assert.False(GameViewPolicy.IsSteam(game with { ProviderIdentity = new(GameProvider.Gog, "20") }, false));
        Assert.False(GameViewPolicy.ShouldSelectAll([]));
        Assert.False(GameViewPolicy.ShouldSelectAll([true, true]));
        Assert.True(GameViewPolicy.ShouldSelectAll([false, false]));
        Assert.True(GameViewPolicy.ShouldSelectAll([true, false]));
    }
}
