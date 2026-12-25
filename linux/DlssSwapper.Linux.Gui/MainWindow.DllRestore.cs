using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Gui;

public sealed partial class MainWindow
{
    private async Task GameDllVersionsAsync(object? sender)
    {
        if (_viewModel.IsBusy || !TryGetMenuGame(sender, out var row) || !TryGetCatalog(out var catalog)) return;
        await RunBusyAsync(LanguageAppearance.Format("Linux_InspectDllVersions", "Inspecting DLL versions for {0}…", row.Name), async () =>
        {
            var dialog = new GameDllPickerWindow(
                row.Game,
                catalog,
                downloadedOnly: _library?.State.OnlyShowDownloadedDlls == true,
                family: _detailsFamily,
                allowUntrusted: _library?.State.AllowUntrustedDlls == true);
            _streamlineMutationActive = true;
            try { await dialog.ShowDialog(GameDialogOwner); }
            finally { _streamlineMutationActive = false; }
            var historyError = TryRecordHistoryBatch(
                row.RootPath,
                "DLL operation",
                dialog.Results,
                result => (result.Family, null, result.Message));
            foreach (var (updatedRow, scan) in await ScanRowsAsync([row], catalog)) updatedRow.SetScanResult(scan);
            ApplyGameView();
            _viewModel.StatusText = dialog.Results.Count == 0 ? LanguageAppearance.Get("Linux_DllPickerClosed", "DLL picker closed without applying changes.") : OperationReport.Describe(dialog.Results, LanguageAppearance.Current);
            if (historyError is not null) _viewModel.StatusText += "\n" + LanguageAppearance.Format("Linux_HistorySaveFailed", "History could not be saved: {0}", historyError);
        });
    }

    private async Task GameRestoreDllsAsync(object? sender)
    {
        if (_viewModel.IsBusy || !TryGetMenuGame(sender, out var row)) return;
        var catalog = _catalog ?? DllCatalog.Empty();
        await RunBusyAsync(LanguageAppearance.Format("Linux_InspectOriginalDlls", "Inspecting original DLLs for {0}…", row.Name), async () =>
        {
            var dialog = new DllRestoreWindow(row.Game);
            _streamlineMutationActive = true;
            try { await dialog.ShowDialog(GameDialogOwner); }
            finally { _streamlineMutationActive = false; }
            var historyError = TryRecordHistoryBatch(
                row.RootPath,
                "DLL restore result",
                dialog.Results,
                result => (result.Family, null, result.Message));
            foreach (var (updatedRow, scan) in await ScanRowsAsync([row], catalog)) updatedRow.SetScanResult(scan);
            ApplyGameView();
            _viewModel.StatusText = dialog.Results.Count == 0 ? LanguageAppearance.Get("Linux_RestoreClosed", "Restore closed without changing files.")
                : LanguageAppearance.Format("Linux_RestoreFinished", "Restore finished: {0} restored, {1} failed.", dialog.Results.Count(result => result.Success), dialog.Results.Count(result => !result.Success))
                    + (historyError is null ? "" : " " + LanguageAppearance.Format("Linux_HistorySaveFailed", "History could not be saved: {0}", historyError));
        });
    }
}
