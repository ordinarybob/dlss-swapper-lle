using DLSS_Swapper;
using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class DnsAndIconTests
{
    [Fact]
    public async Task RunTest9Command_HandlesCancelSuccessAndFailureCleanup()
    {
        var cancelled = new NetworkTesterWindowModel { CancelBeforeStart = true };
        await cancelled.RunTest9Command.ExecuteAsync(null);
        Assert.False(cancelled.RunningTest9);
        Assert.Equal(string.Empty, cancelled.Test9Result);
        Assert.Equal(1, cancelled.Completed);
        Assert.Contains("Cancelled", cancelled.Messages);

        var success = new NetworkTesterWindowModel();
        await success.RunTest9Command.ExecuteAsync(null);
        Assert.False(success.RunningTest9);
        Assert.Equal("✅", success.Test9Result);
        Assert.Equal(1, success.Completed);

        var failure = new NetworkTesterWindowModel { Domain = new string('a', 256) };
        await failure.RunTest9Command.ExecuteAsync(null);
        Assert.False(failure.RunningTest9);
        Assert.Equal("❌", failure.Test9Result);
        Assert.Equal(1, failure.Completed);
    }

    [Fact]
    public void WindowsIconReference_ParsesQuotedPathsCommasAndSignedIndices()
    {
        var icon = WindowsIconReference.Parse("\"C:\\Games\\Title, Edition\\game.exe\", -123");
        Assert.Equal("C:\\Games\\Title, Edition\\game.exe", icon.Path);
        Assert.Equal(-123, icon.Index);
        Assert.Equal(2, WindowsIconReference.Parse("C:\\Games\\game.dll,2").Index);
        Assert.Equal(0, WindowsIconReference.Parse("C:\\Games\\game.exe").Index);
        Assert.EndsWith("game.exe", WindowsIconReference.Parse("C:\\Games\\Title, Edition\\game.exe").Path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"unterminated")]
    [InlineData("\"game.exe\",not-an-index")]
    [InlineData("bad\npath")]
    public void WindowsIconReference_RejectsInvalidReferences(string invalid)
    {
        Assert.Throws<FormatException>(() => WindowsIconReference.Parse(invalid));
    }
}
