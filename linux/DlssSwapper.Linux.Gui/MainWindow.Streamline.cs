using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Gui;

public sealed partial class MainWindow
{
    private bool _streamlineMutationActive;

    private async Task OpenStreamlineAsync(object? sender)
    {
        if (_viewModel.IsBusy || !TryGetMenuGame(sender, out var row)) return;
        try
        {
            await RunBusyAsync($"Streamline: {row.Name}", async () =>
            {
                var window = new StreamlineGameWindow(row.RootPath, row.Name, _library);
                _streamlineMutationActive = true;
                try { await window.ShowDialog(GameDialogOwner); }
                finally { _streamlineMutationActive = false; }
                foreach (var (updatedRow, scan) in await ScanRowsAsync([row], _catalog ?? DllCatalog.Empty()))
                    updatedRow.SetScanResult(scan);
                ApplyGameView();
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            ReportActionError($"Could not open Streamline for {row.Name}", error);
        }
    }
}
