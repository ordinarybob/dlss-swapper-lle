using DLSS_Swapper.Helpers;
using Xunit;

namespace DllRegistry.Tests;

public sealed class LibraryDownloadProgressTests
{
    [Fact]
    public void Update_AggregatesByteWeightedTotalsAndResetsAfterCompletion()
    {
        var progress = new LibraryDownloadProgress();
        var dll = Guid.NewGuid();
        var sdk = Guid.NewGuid();

        var state = progress.Update([new(dll, 50, 100), new(sdk, 0, 0)]);
        Assert.True(state.Visible);
        Assert.True(state.Indeterminate);

        state = progress.Update([new(dll, 100, 100, true), new(sdk, 100, 300)]);
        Assert.False(state.Indeterminate);
        Assert.Equal(50, state.Percent);

        state = progress.Update([new(sdk, 200, 300)]);
        Assert.Equal(75, state.Percent);

        state = progress.Update([new(sdk, 200, 300)], [new(dll, 100, 100, true)]);
        Assert.Equal(75, state.Percent);

        state = progress.Update([new(sdk, 300, 300, true)]);
        Assert.True(state.Visible);
        Assert.True(state.Indeterminate);
        Assert.Equal("Preparing files…", state.Text);

        state = progress.Update([]);
        Assert.False(state.Visible);

        state = progress.Update([new(Guid.NewGuid(), 10, 100)]);
        Assert.Equal(10, state.Percent);
    }
}
