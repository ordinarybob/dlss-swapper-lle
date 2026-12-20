using DLSS_Swapper;
using DLSS_Swapper.Data;
using DLSS_Swapper.Pages;
using Xunit;

namespace DialogLifecycle.Tests;

[Collection("StaticState")]
public sealed class InitialLoadTests
{
    [Theory]
    [InlineData("cache", false)]
    [InlineData("cache", true)]
    [InlineData("prepare", false)]
    [InlineData("prepare", true)]
    [InlineData("cover", false)]
    [InlineData("cover", true)]
    [InlineData("scan", false)]
    [InlineData("scan", true)]
    [InlineData("none", false)]
    [InlineData("none", true)]
    public async Task InitialLoadAsync_CleansUpLoadingStateAndPreservesDeepScanRetry(string failureAt, bool alreadyScanned)
    {
        var previousScanned = Settings.Instance.HasCompletedInitialDeepScan;
        var previousLoadCache = GameManager.Instance.LoadCache;
        try
        {
            var failure = new IOException("Injected " + failureAt + " failure");
            Settings.Instance.HasCompletedInitialDeepScan = alreadyScanned;
            var model = new GameGridPageModel();
            GameManager.Instance.LoadCache = async () =>
            {
                await Task.Yield();
                Assert.True(model.IsGameListLoading);
                Assert.True(model.IsDLSSLoading);
                if (failureAt == "cache") throw failure;
            };
            model.gameGridPage.Prepare = () =>
            {
                Assert.False(model.IsGameListLoading);
                if (failureAt == "prepare") throw failure;
            };
            model.gameGridPage.Wait = async () =>
            {
                await Task.Yield();
                Assert.True(model.IsBackgroundScanRunning);
                Assert.False(model.IsDLSSLoading);
                if (failureAt == "cover") throw failure;
            };
            model.Scan = async (force, exhaustive, ready) =>
            {
                Assert.Equal(!alreadyScanned, force);
                Assert.Equal(!alreadyScanned, exhaustive);
                await ready();
                if (failureAt == "scan") throw failure;
            };

            Exception? actual = null;
            try
            {
                await model.InitialLoadAsync();
            }
            catch (Exception error)
            {
                actual = error;
            }

            if (failureAt == "none")
            {
                Assert.Null(actual);
            }
            else
            {
                Assert.Same(failure, actual);
            }

            Assert.False(model.IsGameListLoading);
            Assert.False(model.IsDLSSLoading);
            Assert.False(model.IsBackgroundScanRunning);
            Assert.Equal(string.Empty, model.ScanProgressText);
            Assert.Equal(1, model.PublishedCounts);
            Assert.Equal(alreadyScanned || failureAt == "none", Settings.Instance.HasCompletedInitialDeepScan);
        }
        finally
        {
            Settings.Instance.HasCompletedInitialDeepScan = previousScanned;
            GameManager.Instance.LoadCache = previousLoadCache;
        }
    }
}
