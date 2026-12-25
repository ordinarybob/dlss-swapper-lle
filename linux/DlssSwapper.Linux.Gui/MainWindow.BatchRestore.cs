using Avalonia.Interactivity;
using DLSS_Swapper.Data.Streamline;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Gui.ViewModels;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Gui;

public sealed partial class MainWindow
{
    private sealed record BatchRestoreGamePlan(
        GameRowViewModel Row,
        DllRestoreInspection OrdinaryInspection,
        IReadOnlyList<string> StreamlineInstalledWithBackups,
        string? StreamlineInspectionError)
    {
        public int BackupCount => OrdinaryInspection.Files.Count + StreamlineInstalledWithBackups.Count;
    }

    private async void BatchRestore_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy || !TryGetSelectedRows(out var rows))
        {
            return;
        }

        try
        {
            await RunBusyAsync("Inspecting original DLL backups in selected games…", async () =>
            {
                var plans = await InspectBatchRestoreAsync(rows);
                var gamesWithBackups = plans.Where(plan => plan.BackupCount > 0).ToArray();
                var totalOrdinary = gamesWithBackups.Sum(plan => plan.OrdinaryInspection.Files.Count);
                var totalStreamline = gamesWithBackups.Sum(plan => plan.StreamlineInstalledWithBackups.Count);
                var totalBackups = totalOrdinary + totalStreamline;
                var inspectionWarnings = CollectInspectionWarnings(plans);

                if (totalBackups == 0)
                {
                    const string noBackupsMessage = "No original DLL backups were found in the selected games.";
                    _viewModel.StatusText = noBackupsMessage;
                    var dialogText = inspectionWarnings.Count == 0
                        ? noBackupsMessage
                        : noBackupsMessage + "\n\nInspection warnings:\n" + string.Join("\n", inspectionWarnings);
                    await new OperationReportWindow("Restore backups", dialogText, allowSave: false).ShowDialog(this);
                    return;
                }

                var summaryLines = new List<string>
                {
                    $"Restore {totalBackups} original backup file{Plural(totalBackups)} across {gamesWithBackups.Length} selected game{Plural(gamesWithBackups.Length)}?",
                };
                if (totalStreamline > 0)
                {
                    summaryLines.Add(
                        $"Includes {totalOrdinary} DLL backup{Plural(totalOrdinary)} and {totalStreamline} Streamline component backup{Plural(totalStreamline)}.");
                }

                summaryLines.Add(string.Empty);
                foreach (var plan in gamesWithBackups)
                {
                    var parts = new List<string>();
                    if (plan.OrdinaryInspection.Files.Count > 0)
                    {
                        parts.Add($"{plan.OrdinaryInspection.Files.Count} DLL backup{Plural(plan.OrdinaryInspection.Files.Count)}");
                    }

                    if (plan.StreamlineInstalledWithBackups.Count > 0)
                    {
                        parts.Add($"{plan.StreamlineInstalledWithBackups.Count} Streamline backup{Plural(plan.StreamlineInstalledWithBackups.Count)}");
                    }

                    summaryLines.Add($"{plan.Row.Name}: {string.Join(", ", parts)}");
                }

                var warning = ConfirmationDialog.GameFileWriteWarning
                    + (inspectionWarnings.Count == 0
                        ? string.Empty
                        : "\nInspection warnings:\n" + string.Join("\n", inspectionWarnings));

                var confirmed = await new ConfirmationDialog(
                    "Confirm batch restore",
                    string.Join("\n", summaryLines),
                    warning).ShowDialog<bool>(this);
                if (!confirmed)
                {
                    _viewModel.StatusText = "Batch restore cancelled. No game files were changed.";
                    return;
                }

                await ExecuteBatchRestoreCoreAsync(gamesWithBackups, showReportDialog: true);
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            ReportActionError("Batch restore failed", error);
        }
    }

    internal async Task<IReadOnlyList<OperationResult>> RunBatchRestoreAsync(
        IReadOnlyList<GameRowViewModel> selectedRows,
        bool showReportDialog = false)
    {
        ArgumentNullException.ThrowIfNull(selectedRows);
        if (_viewModel.IsBusy || selectedRows.Count == 0)
        {
            return Array.Empty<OperationResult>();
        }

        IReadOnlyList<OperationResult> results = Array.Empty<OperationResult>();
        await RunBusyAsync("Restoring original backups…", async () =>
        {
            var plans = await InspectBatchRestoreAsync(selectedRows);
            var gamesWithBackups = plans.Where(plan => plan.BackupCount > 0).ToArray();
            if (gamesWithBackups.Length == 0)
            {
                _viewModel.StatusText = "No original DLL backups were found in the selected games.";
                return;
            }

            results = await ExecuteBatchRestoreCoreAsync(gamesWithBackups, showReportDialog);
        });
        return results;
    }

    private Task<BatchRestoreGamePlan[]> InspectBatchRestoreAsync(IReadOnlyList<GameRowViewModel> rows)
    {
        var token = _lifetime.Token;
        var translations = LanguageAppearance.Current;
        return Task.Run(() =>
        {
            var plans = new BatchRestoreGamePlan[rows.Count];
            for (var i = 0; i < rows.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = rows[i];
                var ordinary = DllRestoreWorkflow.Inspect(row.Game, translations);
                IReadOnlyList<string> streamlineBackups = Array.Empty<string>();
                string? streamlineError = null;
                try
                {
                    var root = StreamlineWorkflow.ValidateGameRoot(row.RootPath);
                    var installed = StreamlineComponentSet.FindInstalled(root);
                    streamlineBackups = installed
                        .Where(path => File.Exists(path + StreamlineComponentSet.BackupSuffix))
                        .ToArray();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    streamlineError = ex.Message;
                }

                plans[i] = new BatchRestoreGamePlan(row, ordinary, streamlineBackups, streamlineError);
            }

            return plans;
        }, token);
    }

    private async Task<IReadOnlyList<OperationResult>> ExecuteBatchRestoreCoreAsync(
        IReadOnlyList<BatchRestoreGamePlan> plans,
        bool showReportDialog)
    {
        var concurrency = Math.Clamp(_library?.State.BatchSwapConcurrency ?? 15, 1, 26);
        var translations = LanguageAppearance.Current;
        var token = _lifetime.Token;
        IReadOnlyList<OperationResult> results;

        _viewModel.StatusText = $"Restoring backups across {plans.Count} selected game{Plural(plans.Count)}…";
        _streamlineMutationActive = true;
        try
        {
            var batches = await OverlappingRootScheduler.RunAsync(
                plans,
                static plan => plan.Row.RootPath,
                concurrency,
                (plan, _) => Task.FromResult(RestoreSingleGame(plan, token, translations)),
                CancellationToken.None);
            var combined = new List<OperationResult>();
            foreach (var batch in batches)
            {
                combined.AddRange(batch);
            }

            results = combined;
        }
        finally
        {
            _streamlineMutationActive = false;
        }

        string? historyError = null;
        if (results.Count > 0)
        {
            try
            {
                _library?.RecordOperationHistory(results, "Batch restore result");
            }
            catch (Exception ex)
            {
                historyError = ex.Message;
            }
        }

        var affectedRows = plans.Select(plan => plan.Row).ToArray();
        if (affectedRows.Length > 0)
        {
            foreach (var (row, scan) in await ScanRowsAsync(affectedRows, _catalog ?? DllCatalog.Empty()))
            {
                row.SetScanResult(scan);
            }
        }

        ApplyGameView();
        await _viewPublication;

        var succeeded = results.Count(result => result.Success);
        var failed = results.Count(result => !result.Success);
        _viewModel.StatusText =
            $"Batch restore finished: {succeeded} restored, {failed} failed."
            + (historyError is not null
                ? " " + LanguageAppearance.Format(
                    "Linux_OperationHistoryFailed",
                    "Game operation results could not be saved to history: {0}",
                    historyError)
                : string.Empty);

        if (showReportDialog && results.Count > 0)
        {
            await new OperationReportWindow("Batch restore summary", results).ShowDialog(this);
        }

        return results;
    }

    private static IReadOnlyList<OperationResult> RestoreSingleGame(
        BatchRestoreGamePlan plan,
        CancellationToken token,
        Translations? translations)
    {
        var results = new List<OperationResult>();

        if (plan.OrdinaryInspection.Files.Count > 0)
        {
            results.AddRange(DllRestoreWorkflow.Apply(plan.OrdinaryInspection.Files, token, translations));
        }

        if (plan.StreamlineInspectionError is not null)
        {
            results.Add(new OperationResult(
                plan.Row.Game,
                "Streamline",
                plan.Row.RootPath,
                false,
                plan.StreamlineInspectionError));
        }
        else if (plan.StreamlineInstalledWithBackups.Count > 0)
        {
            if (token.IsCancellationRequested)
            {
                results.Add(new OperationResult(
                    plan.Row.Game,
                    "Streamline",
                    plan.Row.RootPath,
                    false,
                    "Not restored: cancelled.",
                    OperationOutcome.Cancelled));
            }
            else
            {
                try
                {
                    var streamlineResult = StreamlineWorkflow.Execute(
                        plan.Row.RootPath,
                        "restore",
                        translations: translations,
                        cancellationToken: token);
                    results.Add(new OperationResult(
                        plan.Row.Game,
                        "Streamline",
                        plan.Row.RootPath,
                        streamlineResult.Success,
                        streamlineResult.Message));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    results.Add(new OperationResult(
                        plan.Row.Game,
                        "Streamline",
                        plan.Row.RootPath,
                        false,
                        ex.Message));
                }
            }
        }

        return results;
    }

    private static IReadOnlyList<string> CollectInspectionWarnings(IReadOnlyList<BatchRestoreGamePlan> plans)
    {
        var warnings = new List<string>();
        foreach (var plan in plans)
        {
            foreach (var warning in plan.OrdinaryInspection.Warnings)
            {
                warnings.Add($"{plan.Row.Name}: {warning}");
            }

            if (plan.StreamlineInspectionError is not null)
            {
                warnings.Add($"{plan.Row.Name} (Streamline): {plan.StreamlineInspectionError}");
            }
        }

        return warnings;
    }
}
