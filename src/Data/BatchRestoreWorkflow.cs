using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DlssSwapper.Shared;
using DLSS_Swapper.Data.Streamline;
using DLSS_Swapper.Helpers;
using DLSS_Swapper.UserControls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace DLSS_Swapper.Data;

internal static class BatchRestoreWorkflow
{
    enum RestoreOutcomeKind
    {
        Restored,
        AlreadyOriginal,
        Error,
    }

    sealed record RestoreItemResult(
        string GameIdentity,
        string GameTitle,
        string ActionLabel,
        RestoreOutcomeKind Kind,
        string Detail,
        bool PromptToRelaunchAsAdmin = false);

    sealed record GameBackupPlan(
        Game Game,
        List<DllFamily> BackedUpFamilies,
        int DllBackupFileCount,
        IReadOnlyList<string> StreamlineInstalledFiles,
        int StreamlineBackupCount);

    internal static async Task<bool> RunAsync(XamlRoot xamlRoot, IReadOnlyList<Game> selectedGames)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(selectedGames);

        if (selectedGames.Count == 0)
        {
            return false;
        }

        var plans = await DiscoverBackupsAsync(selectedGames);
        var totalDllBackups = plans.Sum(static p => p.DllBackupFileCount);
        var gamesWithDllBackups = plans.Count(static p => p.DllBackupFileCount > 0);
        var totalStreamlineBackups = plans.Sum(static p => p.StreamlineBackupCount);
        var gamesWithStreamlineBackups = plans.Count(static p => p.StreamlineBackupCount > 0);

        if (totalDllBackups == 0 && totalStreamlineBackups == 0)
        {
            var noBackupsDialog = new EasyContentDialog(xamlRoot)
            {
                Title = ResourceHelper.GetString("GamesPage_BatchRestore_Title"),
                CloseButtonText = ResourceHelper.GetString("General_Close"),
                DefaultButton = ContentDialogButton.Close,
                Content = ResourceHelper.GetString("GamesPage_BatchRestore_NoBackupsFound"),
            };
            await noBackupsDialog.ShowAsync();
            return false;
        }

        var confirmContent = new StackPanel { Spacing = 12 };
        var summaryText = totalDllBackups > 0
            ? ResourceHelper.GetFormattedResourceTemplate(
                "GamesPage_BatchRestore_ConfirmTemplate",
                selectedGames.Count,
                totalDllBackups,
                gamesWithDllBackups)
            : ResourceHelper.GetFormattedResourceTemplate(
                "GamesPage_BatchRestore_ConfirmStreamlineOnlyTemplate",
                totalStreamlineBackups,
                gamesWithStreamlineBackups,
                selectedGames.Count);
        confirmContent.Children.Add(new TextBlock
        {
            Text = summaryText,
            TextWrapping = TextWrapping.Wrap,
        });

        CheckBox? includeStreamlineCheckBox = null;
        if (totalStreamlineBackups > 0)
        {
            includeStreamlineCheckBox = new CheckBox
            {
                Content = ResourceHelper.GetFormattedResourceTemplate(
                    "GamesPage_BatchRestore_IncludeStreamlineTemplate",
                    totalStreamlineBackups,
                    gamesWithStreamlineBackups),
                IsChecked = totalDllBackups == 0,
                MinWidth = 0,
            };
            confirmContent.Children.Add(includeStreamlineCheckBox);
        }

        var confirmDialog = new EasyContentDialog(xamlRoot)
        {
            Title = ResourceHelper.GetString("GamesPage_BatchRestore_Title"),
            PrimaryButtonText = ResourceHelper.GetString("GamesPage_BatchRestore_ConfirmButton"),
            CloseButtonText = ResourceHelper.GetString("General_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = confirmContent,
        };

        if (includeStreamlineCheckBox is not null && totalDllBackups == 0)
        {
            includeStreamlineCheckBox.Checked += (_, _) => confirmDialog.IsPrimaryButtonEnabled = true;
            includeStreamlineCheckBox.Unchecked += (_, _) => confirmDialog.IsPrimaryButtonEnabled = false;
        }

        if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return false;
        }

        var includeStreamline = includeStreamlineCheckBox?.IsChecked == true;
        var plansToRun = plans
            .Where(plan => plan.BackedUpFamilies.Count > 0 || (includeStreamline && plan.StreamlineBackupCount > 0))
            .ToList();

        var concurrency = Math.Clamp(
            Settings.Instance.BatchSwapConcurrency,
            Settings.MinBatchSwapConcurrency,
            Settings.MaxBatchSwapConcurrency);

        var perGameOutcomes = await OverlappingRootScheduler.RunAsync(
            plansToRun,
            static plan => plan.Game.InstallPath,
            concurrency,
            async (plan, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var itemResults = new List<RestoreItemResult>();
                var anyRestored = false;

                foreach (var family in plan.BackedUpFamilies)
                {
                    ct.ThrowIfCancellationRequested();
                    var label = DLLManager.Instance.GetAssetTypeName(family.Type);
                    try
                    {
                        var outcome = await plan.Game.ResetDllAsync(family.Type).ConfigureAwait(false);
                        if (outcome.Success)
                        {
                            anyRestored = true;
                            itemResults.Add(new RestoreItemResult(
                                plan.Game.ID,
                                plan.Game.Title,
                                label,
                                RestoreOutcomeKind.Restored,
                                string.Empty));
                        }
                        else
                        {
                            itemResults.Add(new RestoreItemResult(
                                plan.Game.ID,
                                plan.Game.Title,
                                label,
                                RestoreOutcomeKind.Error,
                                outcome.Message,
                                outcome.PromptToRelaunchAsAdmin));
                        }
                    }
                    catch (Exception err)
                    {
                        Logger.Error(err, $"Could not restore {family.Type} for \"{plan.Game.Title}\".");
                        itemResults.Add(new RestoreItemResult(
                            plan.Game.ID,
                            plan.Game.Title,
                            label,
                            RestoreOutcomeKind.Error,
                            err.Message));
                    }
                }

                if (includeStreamline && plan.StreamlineBackupCount > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    const string streamlineLabel = "Streamline";
                    try
                    {
                        var outcome = await Task.Run(() =>
                        {
                            ct.ThrowIfCancellationRequested();
                            if (StreamlineComponentSet.HasPendingRecovery(plan.Game.InstallPath))
                            {
                                return new StreamlineComponentOperationResult(
                                    false,
                                    0,
                                    "Recover the interrupted Streamline operation from the game's Streamline window first.");
                            }

                            var currentInstalled = StreamlineComponentSet.FindInstalled(plan.Game.InstallPath);
                            var restoreResult = StreamlineComponentSet.RestoreOriginals(
                                currentInstalled,
                                boundaryRoot: plan.Game.InstallPath);
                            plan.Game.RefreshStreamlineFlags(currentInstalled);
                            return restoreResult;
                        }, ct).ConfigureAwait(false);

                        var historyWarning = await StreamlineHistory
                            .TryRecordAsync(plan.Game, outcome, restoring: true)
                            .ConfigureAwait(false);
                        var detail = historyWarning is null
                            ? outcome.Message
                            : $"{outcome.Message} {historyWarning}";

                        if (outcome.Success == false)
                        {
                            itemResults.Add(new RestoreItemResult(
                                plan.Game.ID,
                                plan.Game.Title,
                                streamlineLabel,
                                RestoreOutcomeKind.Error,
                                detail));
                        }
                        else if (outcome.ComponentCount == 0)
                        {
                            itemResults.Add(new RestoreItemResult(
                                plan.Game.ID,
                                plan.Game.Title,
                                streamlineLabel,
                                RestoreOutcomeKind.AlreadyOriginal,
                                detail));
                        }
                        else
                        {
                            anyRestored = true;
                            itemResults.Add(new RestoreItemResult(
                                plan.Game.ID,
                                plan.Game.Title,
                                streamlineLabel,
                                RestoreOutcomeKind.Restored,
                                detail));
                        }
                    }
                    catch (Exception err)
                    {
                        Logger.Error(err, $"Could not restore Streamline backups for \"{plan.Game.Title}\".");
                        itemResults.Add(new RestoreItemResult(
                            plan.Game.ID,
                            plan.Game.Title,
                            streamlineLabel,
                            RestoreOutcomeKind.Error,
                            err.Message));
                    }
                }

                return (plan.Game, AnyRestored: anyRestored, Results: itemResults);
            });

        var allResults = new List<RestoreItemResult>();
        foreach (var (game, anyRestored, results) in perGameOutcomes)
        {
            allResults.AddRange(results);
            game.NotifyTriagePropertiesChanged();
            if (anyRestored)
            {
                game.ProcessGame(autoSave: true, forceNeedsProcessing: false, installPathValidated: true);
            }
        }

        GameManager.Instance.RefreshFilters();

        await ShowSummaryDialogAsync(xamlRoot, allResults);
        return true;
    }

    static Task<List<GameBackupPlan>> DiscoverBackupsAsync(IReadOnlyList<Game> selectedGames)
    {
        return Task.Run(() =>
        {
            var plans = new List<GameBackupPlan>(selectedGames.Count);
            foreach (var game in selectedGames)
            {
                var assets = game.GetGameAssetsSnapshot();
                var backedUpFamilies = DllFamilyRegistry.All
                    .Where(family => assets.Any(asset => asset.AssetType == family.BackupType))
                    .ToList();
                var dllBackupFileCount = assets.Count(static asset => DllFamilyRegistry.IsBackupType(asset.AssetType));

                IReadOnlyList<string> streamlineInstalled = Array.Empty<string>();
                var streamlineBackupCount = 0;
                try
                {
                    if (string.IsNullOrWhiteSpace(game.InstallPath) == false && Directory.Exists(game.InstallPath))
                    {
                        streamlineInstalled = StreamlineComponentSet.FindInstalled(game.InstallPath);
                        streamlineBackupCount = streamlineInstalled.Count(
                            static path => File.Exists(path + StreamlineComponentSet.BackupSuffix));
                        game.RefreshStreamlineFlags(streamlineInstalled);
                    }
                }
                catch (Exception err)
                {
                    Logger.Warning($"Could not inspect Streamline backups for \"{game.Title}\": {err.Message}");
                }

                plans.Add(new GameBackupPlan(
                    game,
                    backedUpFamilies,
                    dllBackupFileCount,
                    streamlineInstalled,
                    streamlineBackupCount));
            }

            return plans;
        });
    }

    static async Task ShowSummaryDialogAsync(XamlRoot xamlRoot, IReadOnlyList<RestoreItemResult> results)
    {
        var restoredCount = results.Count(static r => r.Kind == RestoreOutcomeKind.Restored);
        var alreadyOriginalCount = results.Count(static r => r.Kind == RestoreOutcomeKind.AlreadyOriginal);
        var errorCount = results.Count(static r => r.Kind == RestoreOutcomeKind.Error);

        var adminGameCount = results
            .Where(static r => r.PromptToRelaunchAsAdmin)
            .Select(static r => r.GameIdentity)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var adminMessage = adminGameCount > 0
            ? ResourceHelper.GetFormattedResourceTemplate("GamesPage_Batch_Summary_NeedsAdminTemplate", adminGameCount)
            : string.Empty;

        var detailLines = results
            .Select(static result =>
            {
                var statusLabel = result.Kind switch
                {
                    RestoreOutcomeKind.Restored => "Restored",
                    RestoreOutcomeKind.AlreadyOriginal => "Already original",
                    _ => "Error",
                };
                return string.IsNullOrWhiteSpace(result.Detail)
                    ? $"{result.GameTitle} — {result.ActionLabel} — {statusLabel}"
                    : $"{result.GameTitle} — {result.ActionLabel} — {statusLabel} — {result.Detail}";
            })
            .ToList();
        var detailsText = string.Join(Environment.NewLine, detailLines);

        var reportBuilder = new StringBuilder();
        reportBuilder.AppendLine(ResourceHelper.GetString("GamesPage_BatchRestore_SummaryTitle"));
        reportBuilder.AppendLine();
        reportBuilder
            .Append(ResourceHelper.GetString("GamesPage_BatchRestore_RestoredLabel"))
            .Append(' ')
            .AppendLine(restoredCount.ToString(CultureInfo.CurrentCulture));
        reportBuilder
            .Append(ResourceHelper.GetString("GamesPage_BatchRestore_AlreadyOriginalLabel"))
            .Append(' ')
            .AppendLine(alreadyOriginalCount.ToString(CultureInfo.CurrentCulture));
        reportBuilder
            .Append(ResourceHelper.GetString("GamesPage_BatchRestore_ErrorsLabel"))
            .Append(' ')
            .AppendLine(errorCount.ToString(CultureInfo.CurrentCulture));

        if (string.IsNullOrWhiteSpace(adminMessage) == false)
        {
            reportBuilder.AppendLine();
            reportBuilder.AppendLine(adminMessage);
        }

        if (string.IsNullOrWhiteSpace(detailsText) == false)
        {
            reportBuilder.AppendLine();
            reportBuilder.AppendLine(ResourceHelper.GetString("GamesPage_Batch_Summary_Results"));
            reportBuilder.AppendLine(detailsText);
        }

        var reportText = reportBuilder.ToString().TrimEnd();

        var feedbackInfoBar = new InfoBar
        {
            IsClosable = true,
            IsOpen = false,
        };

        var copyButton = new Button
        {
            Content = ResourceHelper.GetString("GamesPage_Batch_Summary_CopyAll"),
        };
        copyButton.Click += (_, _) =>
        {
            try
            {
                var package = new DataPackage();
                package.SetText(reportText);
                Clipboard.SetContent(package);
                Clipboard.Flush();
                feedbackInfoBar.Title = ResourceHelper.GetString("General_Success");
                feedbackInfoBar.Message = ResourceHelper.GetString("GamesPage_Batch_Summary_CopySuccess");
                feedbackInfoBar.Severity = InfoBarSeverity.Success;
                feedbackInfoBar.IsOpen = true;
            }
            catch (Exception err)
            {
                feedbackInfoBar.Title = ResourceHelper.GetString("General_Error");
                feedbackInfoBar.Message = ResourceHelper.GetFormattedResourceTemplate(
                    "GamesPage_Batch_Summary_CopyFailedTemplate",
                    err.Message);
                feedbackInfoBar.Severity = InfoBarSeverity.Error;
                feedbackInfoBar.IsOpen = true;
            }
        };

        var panel = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                copyButton,
                feedbackInfoBar,
                new TextBlock
                {
                    Text = $"{ResourceHelper.GetString("GamesPage_BatchRestore_RestoredLabel")} {restoredCount.ToString(CultureInfo.CurrentCulture)}",
                    IsTextSelectionEnabled = true,
                },
                new TextBlock
                {
                    Text = $"{ResourceHelper.GetString("GamesPage_BatchRestore_AlreadyOriginalLabel")} {alreadyOriginalCount.ToString(CultureInfo.CurrentCulture)}",
                    IsTextSelectionEnabled = true,
                },
                new TextBlock
                {
                    Text = $"{ResourceHelper.GetString("GamesPage_BatchRestore_ErrorsLabel")} {errorCount.ToString(CultureInfo.CurrentCulture)}",
                    IsTextSelectionEnabled = true,
                },
            },
        };

        if (string.IsNullOrWhiteSpace(adminMessage) == false)
        {
            panel.Children.Add(new TextBlock
            {
                Text = adminMessage,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
        }

        if (string.IsNullOrWhiteSpace(detailsText) == false)
        {
            var resultsBox = new TextBox
            {
                Header = ResourceHelper.GetString("GamesPage_Batch_Summary_Results"),
                AcceptsReturn = true,
                IsReadOnly = true,
                IsSpellCheckEnabled = false,
                MaxHeight = 300,
                TextWrapping = TextWrapping.Wrap,
                Text = reportText,
            };
            ScrollViewer.SetVerticalScrollBarVisibility(resultsBox, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(resultsBox, ScrollBarVisibility.Disabled);
            panel.Children.Add(resultsBox);
        }

        var summaryDialog = new EasyContentDialog(xamlRoot)
        {
            Title = ResourceHelper.GetString("GamesPage_BatchRestore_SummaryTitle"),
            CloseButtonText = ResourceHelper.GetString("General_Close"),
            DefaultButton = ContentDialogButton.Close,
            Content = panel,
        };
        summaryDialog.Resources["ContentDialogMinWidth"] = 440d;
        summaryDialog.Resources["ContentDialogMaxWidth"] = 640d;

        await summaryDialog.ShowAsync();
    }
}
