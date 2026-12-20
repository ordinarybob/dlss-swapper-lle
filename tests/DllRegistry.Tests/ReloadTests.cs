using DLSS_Swapper.Helpers;
using DLSS_Swapper.UserControls;
using Microsoft.UI.Xaml.Controls;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class ReloadTests
{
    [Fact]
    public async Task ReloadGameCommand_HandlesSuccessFailureDismissalNoStartAndException()
    {
        var previousInteract = EasyContentDialog.Interact;
        var previousOpened = GameControl.Opened;

        async Task RunCaseAsync(bool success, bool dismiss)
        {
            var model = new GameControlModel();
            var dismissed = new TaskCompletionSource<ContentDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            EasyContentDialog? progress = null;
            EasyContentDialog.Interact = dialog => { progress = dialog; return dismissed.Task; };
            GameControl.Opened = 0;

            var operation = model.ReloadGameCommand.ExecuteAsync(null);
            Assert.True(model.Game.Processing);
            Assert.Equal(1, model.Game.ScanSubscribers);
            Assert.False(operation.IsCompleted);
            Assert.NotNull(progress);
            Assert.False(progress.Hidden);
            Assert.Equal(0, GameControl.Opened);

            if (dismiss)
            {
                dismissed.SetResult(ContentDialogResult.Primary);
            }
            else
            {
                model.Game.NeedsProcessing = !success;
                model.Game.SetProcessing(false);
            }

            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, model.Game.ScanSubscribers);

            if (dismiss)
            {
                Assert.True(model.Game.Processing);
                Assert.True(model.Control.Hidden);
                Assert.Empty(model.Errors);
                Assert.Equal(0, GameControl.Opened);
            }
            else if (success)
            {
                Assert.True(model.Control.Hidden);
                Assert.True(progress!.Hidden);
                Assert.Equal(1, GameControl.Opened);
                Assert.Empty(model.Errors);
            }
            else
            {
                Assert.False(model.Control.Hidden);
                Assert.True(progress!.Hidden);
                Assert.Equal(0, GameControl.Opened);
                Assert.Equal(["GamePage_ReloadFailed"], model.Errors);
            }
        }

        try
        {
            await RunCaseAsync(success: true, dismiss: false);
            await RunCaseAsync(success: false, dismiss: false);
            await RunCaseAsync(success: true, dismiss: true);

            foreach (var throws in new[] { false, true })
            {
                var model = new GameControlModel();
                model.Game.StartScan = _ =>
                {
                    if (throws) throw new IOException("fixture start failure");
                };
                EasyContentDialog.Interact = _ => new TaskCompletionSource<ContentDialogResult>().Task;

                await model.ReloadGameCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(0, model.Game.ScanSubscribers);
                Assert.Equal(["GamePage_ReloadFailed"], model.Errors);
            }
        }
        finally
        {
            EasyContentDialog.Interact = previousInteract;
            GameControl.Opened = previousOpened;
        }
    }
}
