using DLSS_Swapper.Data;
using DLSS_Swapper.UserControls;
using Xunit;

namespace DllRegistry.Tests;

public sealed class DllApplyTests
{
    [Fact]
    public async Task SwapDllCommand_WaitsForDownload_CapturesSelection_AndHandlesFailuresAndRetry()
    {
        var model = new DLLPickerControlModel();
        var selected = new DLLRecord();
        var download = new TaskCompletionSource<(bool Success, string Message, bool Cancelled)>();
        selected.Download = () => download.Task;
        model.SelectedDLLRecord = selected;

        var applied = new List<DLLRecord>();
        model.Game.Update = record =>
        {
            applied.Add(record);
            return Task.FromResult((true, "", false));
        };

        var apply = model.SwapDllCommand.ExecuteAsync(null);
        Assert.Empty(applied);
        Assert.False(model.CanSwap);
        Assert.False(model.Dialog.IsSecondaryButtonEnabled);

        model.SelectedDLLRecord = new DLLRecord();
        await model.SwapDllCommand.ExecuteAsync(null);
        Assert.Empty(applied);

        download.SetResult((true, "", false));
        await apply;
        Assert.Single(applied);
        Assert.Same(selected, applied[0]);
        Assert.True(model.Dialog.Hidden);
        Assert.True(model.CanCloseParentDialog);
        Assert.True(model.CanSwap);
        Assert.True(model.Dialog.IsSecondaryButtonEnabled);

        foreach (var cancelled in new[] { false, true })
        {
            model = new DLLPickerControlModel
            {
                SelectedDLLRecord = new DLLRecord { Download = () => Task.FromResult((false, "failed", cancelled)) },
            };
            var count = 0;
            model.Game.Update = _ => { count++; return Task.FromResult((true, "", false)); };
            await model.SwapDllCommand.ExecuteAsync(null);
            Assert.Equal(0, count);
            Assert.False(model.Dialog.Hidden);
            Assert.True(model.CanSwap);
        }

        model = new DLLPickerControlModel
        {
            SelectedDLLRecord = new DLLRecord
            {
                LocalRecord = new LocalRecord { IsDownloaded = true },
                Download = () => throw new Exception("Cached DLL was downloaded again."),
            },
        };
        model.Game.Update = _ => Task.FromResult((false, "install failed", false));
        await model.SwapDllCommand.ExecuteAsync(null);
        Assert.False(model.Dialog.Hidden);
        Assert.False(model.CanCloseParentDialog);
        Assert.Contains("install failed", model.Messages);

        model.Game.Update = _ => Task.FromResult((true, "", false));
        await model.SwapDllCommand.ExecuteAsync(null);
        Assert.True(model.Dialog.Hidden);
    }
}
