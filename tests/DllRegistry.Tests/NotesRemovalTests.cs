using DLSS_Swapper.Data;
using DLSS_Swapper.Helpers;
using DLSS_Swapper.UserControls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class NotesRemovalTests
{
    [Fact]
    public async Task EditNotesAndRemoveCommands_RetainDraftsOnFailureAndUpdateOnRetry()
    {
        var previousInteract = EasyContentDialog.Interact;
        var previousRemoved = GameManager.Instance.Removed;
        try
        {
            var model = new GameControlModel();
            model.Game.Notes = "saved notes";
            EasyContentDialog.Interact = async dialog =>
            {
                var content = Assert.IsType<StackPanel>(dialog.Content);
                var editor = Assert.IsType<TextBox>(content.Children[0]);
                editor.Text = "draft notes";
                Assert.True(await dialog.ClickSaveAsync());
                Assert.Equal("saved notes", model.Game.Notes);
                Assert.Equal("draft notes", editor.Text);
                Assert.Equal(Visibility.Visible, Assert.IsType<TextBlock>(content.Children[1]).Visibility);

                model.Game.SaveResult = true;
                Assert.False(await dialog.ClickSaveAsync());
                Assert.Equal("draft notes", model.Game.Notes);
                return ContentDialogResult.Primary;
            };

            await model.EditNotesCommand.ExecuteAsync(null);

            EasyContentDialog.Interact = _ => Task.FromResult(ContentDialogResult.Primary);
            GameManager.Instance.Removed = false;
            model = new GameControlModel();
            await model.RemoveCommand.ExecuteAsync(null);
            Assert.False(GameManager.Instance.Removed);
            Assert.False(model.Control.Hidden);
            Assert.Single(model.Errors);

            model.Game.DeleteResult = true;
            await model.RemoveCommand.ExecuteAsync(null);
            Assert.True(GameManager.Instance.Removed);
            Assert.True(model.Control.Hidden);

            model = new GameControlModel { IsManuallyAdded = false };
            model.Game.IsHidden = null;
            await model.RemoveCommand.ExecuteAsync(null);
            Assert.Null(model.Game.IsHidden);
            Assert.False(model.Control.Hidden);

            model.Game.SaveResult = true;
            await model.RemoveCommand.ExecuteAsync(null);
            Assert.True(model.Game.IsHidden);
            Assert.True(model.Control.Hidden);
        }
        finally
        {
            EasyContentDialog.Interact = previousInteract;
            GameManager.Instance.Removed = previousRemoved;
        }
    }
}
