using DLSS_Swapper.UserControls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;

namespace DialogLifecycle.Tests;

[Collection("StaticState")]
public sealed class EasyContentDialogTests
{
    [Fact]
    public async Task ShowAsync_QueuesBackgroundDialogs_WaitsThroughDismissal_AndPreservesPrimaryResult()
    {
        ContentDialog.ResetPeak();
        var root = new XamlRoot();
        var batch = new EasyContentDialog(root);
        var download = new EasyContentDialog(root);
        var summary = new EasyContentDialog(root);

        var batchTask = batch.ShowAsync();
        await batch.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var downloadTask = download.ShowAsync();
        var summaryTask = summary.ShowAsync();

        Assert.False(download.Started.Task.IsCompleted);
        Assert.False(summary.Started.Task.IsCompleted);

        batch.BeginClose();
        Assert.False(download.Started.Task.IsCompleted);

        batch.Complete(ContentDialogResult.Primary);
        Assert.Equal(ContentDialogResult.Primary, await batchTask);

        await download.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(summary.Started.Task.IsCompleted);

        download.Hide();
        Assert.Equal(ContentDialogResult.None, await downloadTask);

        await summary.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        summary.Hide();
        await summaryTask;

        Assert.Equal(1, ContentDialog.Peak);
    }

    [Fact]
    public async Task HideQueuedDialog_CancelsWithoutShowing_RejectsDuplicateShow_AndKeepsActiveSlot()
    {
        ContentDialog.ResetPeak();
        var root = new XamlRoot();
        var blocker = new EasyContentDialog(root);
        var blockerTask = blocker.ShowAsync();
        await blocker.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var progress = new EasyContentDialog(root);
        var progressTask = progress.ShowAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => progress.ShowAsync());

        progress.Hide();
        Assert.Equal(ContentDialogResult.None, await progressTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(progress.Started.Task.IsCompleted);
        Assert.False(blockerTask.IsCompleted);

        var next = new EasyContentDialog(root);
        var nextTask = next.ShowAsync();
        Assert.False(next.Started.Task.IsCompleted);

        blocker.Hide();
        await blockerTask;
        await next.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        next.Hide();
        await nextTask;

        Assert.Equal(1, ContentDialog.Peak);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShowAsync_NativeFailure_PropagatesAndReleasesSlot(bool synchronous)
    {
        ContentDialog.ResetPeak();
        var root = new XamlRoot();
        var failing = new EasyContentDialog(root) { FailOnShow = synchronous };
        var failed = failing.ShowAsync();
        if (!synchronous)
        {
            await failing.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            failing.Fail();
        }

        await Assert.ThrowsAsync<IOException>(async () => await failed);

        var retry = new EasyContentDialog(root);
        var retryTask = retry.ShowAsync();
        await retry.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        retry.Hide();
        await retryTask;

        Assert.Equal(1, ContentDialog.Peak);
    }
}
