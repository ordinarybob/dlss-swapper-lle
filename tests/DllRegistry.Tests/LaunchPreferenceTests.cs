using DLSS_Swapper;
using DLSS_Swapper.UserControls;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class LaunchPreferenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryRememberChoice_RollsBackOnSaveFailureAndCommitsOnRetry(bool choice)
    {
        var settings = Settings.Instance;
        var prevDontShow = settings.DontShowManualLaunchPrompt;
        var prevSetup = settings.SetupManualLaunchOnImport;
        var prevSaveResult = settings.SaveResult;
        var prevSaveCalls = settings.SaveCalls;
        try
        {
            settings.DontShowManualLaunchPrompt = false;
            settings.SetupManualLaunchOnImport = !choice;
            settings.SaveResult = false;
            settings.SaveCalls = 0;

            Assert.False(ManualLaunchSetup.TryRememberChoice(choice, true));
            Assert.False(settings.DontShowManualLaunchPrompt);
            Assert.Equal(!choice, settings.SetupManualLaunchOnImport);
            Assert.Equal(1, settings.SaveCalls);

            Assert.True(ManualLaunchSetup.TryRememberChoice(choice, false));
            Assert.Equal(1, settings.SaveCalls);
            Assert.False(settings.DontShowManualLaunchPrompt);

            settings.SaveResult = true;
            Assert.True(ManualLaunchSetup.TryRememberChoice(choice, true));
            Assert.True(settings.DontShowManualLaunchPrompt);
            Assert.Equal(choice, settings.SetupManualLaunchOnImport);
            Assert.Equal(2, settings.SaveCalls);
        }
        finally
        {
            settings.DontShowManualLaunchPrompt = prevDontShow;
            settings.SetupManualLaunchOnImport = prevSetup;
            settings.SaveResult = prevSaveResult;
            settings.SaveCalls = prevSaveCalls;
        }
    }
}
