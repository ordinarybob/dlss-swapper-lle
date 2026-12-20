using DLSS_Swapper.UserControls;
using Xunit;

namespace DllRegistry.Tests;

public sealed class GameMetadataTests
{
    [Fact]
    public async Task MetadataCommands_RollbackOnFailureAndPersistOnRetry()
    {
        var model = new GameControlModel { GameTitle = "Draft title" };
        var game = model.Game;
        game.Title = "Saved title";

        await model.SaveTitleCommand.ExecuteAsync(null);
        Assert.Equal("Saved title", game.Title);
        Assert.Equal("Draft title", model.GameTitle);
        Assert.True(model.GameTitleHasChanged);
        Assert.True(game.LastBypassBatch);
        Assert.Single(model.Errors);

        game.SaveResult = true;
        await model.SaveTitleCommand.ExecuteAsync(null);
        Assert.Equal("Draft title", game.Title);
        Assert.False(model.GameTitleHasChanged);

        foreach (var favourite in new[] { true, false })
        {
            game.IsFavourite = favourite;
            game.SaveResult = false;
            await model.FavouriteCommand.ExecuteAsync(null);
            Assert.Equal(favourite, game.IsFavourite);
            Assert.True(game.LastBypassBatch);

            game.SaveResult = true;
            await model.FavouriteCommand.ExecuteAsync(null);
            Assert.Equal(!favourite, game.IsFavourite);
        }

        foreach (bool? hidden in new bool?[] { null, false, true })
        {
            game.IsHidden = hidden;
            game.SaveResult = false;
            await model.ShowHideGameCommand.ExecuteAsync(null);
            Assert.Equal(hidden, game.IsHidden);
            Assert.True(game.LastBypassBatch);

            game.SaveResult = true;
            await model.ShowHideGameCommand.ExecuteAsync(null);
            Assert.Equal(hidden is null ? true : !hidden.Value, game.IsHidden);
        }
    }
}
