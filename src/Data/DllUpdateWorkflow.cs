using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DlssSwapper.Shared;
using DLSS_Swapper.Helpers;

namespace DLSS_Swapper.Data;

internal readonly record struct DllUpdateSelection(GameAssetType Type, DLLRecord Record);

internal static class DllUpdateWorkflow
{
    sealed record PlannedUpdate(
        int Sequence,
        Game Game,
        DLLRecord Record,
        string ActionLabel);

    internal static List<DLLRecord> GetEligibleRecords(GameAssetType type)
    {
        var records = DllFamilyRegistry.Find(type)?.Records(DLLManager.Instance).ToList() ?? [];

        if (Settings.Instance.OnlyShowDownloadedDlls)
        {
            records.RemoveAll(record => record.LocalRecord?.IsDownloaded != true);
        }

        if (Settings.Instance.AllowDebugDlls == false)
        {
            records.RemoveAll(record => record.IsDevFile);
        }

        if (Settings.Instance.AllowUntrusted == false)
        {
            records.RemoveAll(record => record.IsSignatureValid == false);
        }

        records.RemoveAll(record => record.LocalRecord is null);
        return records;
    }

    internal static DLLRecord? FindLatestRecord(IEnumerable<DLLRecord> records) =>
        DllRecordSelection.FindLatest(records, DllRecordSelectionPolicy.BatchRecordOrder);

    internal static List<DllUpdateSelection> GetLatestSelections(IEnumerable<Game> games)
    {
        var detectedTypes = games
            .SelectMany(game => game.GetGameAssetsSnapshot())
            .Select(asset => asset.AssetType)
            .Distinct()
            .OrderBy(type => (int)type);

        var selections = new List<DllUpdateSelection>();
        foreach (var type in detectedTypes)
        {
            var latest = FindLatestRecord(GetEligibleRecords(type));
            if (latest is not null)
            {
                selections.Add(new DllUpdateSelection(type, latest));
            }
        }

        return selections;
    }

    internal static async Task<List<BatchSwapResult>> ApplyAsync(
        IReadOnlyList<Game> games,
        IReadOnlyList<DllUpdateSelection> selections)
    {
        var completedResults = new List<(int Sequence, BatchSwapResult Result)>();
        var plannedUpdates = new List<PlannedUpdate>();
        var sequence = 0;

        foreach (var game in games)
        {
            var gameAssets = game.GetGameAssetsSnapshot();
            var detectedTypes = gameAssets
                .Select(asset => asset.AssetType)
                .Distinct()
                .ToHashSet();

            foreach (var selection in selections)
            {
                if (detectedTypes.Contains(selection.Type) == false)
                {
                    continue;
                }

                var actionSequence = sequence++;
                var actionLabel = ResourceHelper.GetFormattedResourceTemplate(
                    "GamesPage_Batch_DllLabelTemplate",
                    DLLManager.Instance.GetAssetTypeName(selection.Type),
                    selection.Record.DisplayName);

                var compatibility = DLLManager.GetBatchCompatibility(game, selection.Record);
                if (compatibility.Compatible == false)
                {
                    if (compatibility.ReasonKey != "GamesPage_Batch_Skipped_NoAsset")
                    {
                        completedResults.Add((
                            actionSequence,
                            CreateResult(
                                game,
                                BatchSwapStatus.Skipped,
                                actionLabel,
                                reasonKey: compatibility.ReasonKey)));
                    }

                    continue;
                }

                var targetAssets = gameAssets
                    .Where(asset => asset.AssetType == selection.Type)
                    .ToList();
                var versionsMatch = targetAssets.Count > 0
                    && targetAssets.All(asset => string.Equals(
                        asset.Version,
                        selection.Record.Version,
                        StringComparison.OrdinalIgnoreCase));
                if (versionsMatch && targetAssets.Any(asset => string.IsNullOrWhiteSpace(asset.Hash)))
                {
                    await game.EnsureAssetHashesAsync(targetAssets).ConfigureAwait(false);
                    versionsMatch = targetAssets.All(asset => string.Equals(
                        asset.Version,
                        selection.Record.Version,
                        StringComparison.OrdinalIgnoreCase));
                }
                var hasKnownDifferentBuild = targetAssets.Any(asset =>
                    string.IsNullOrWhiteSpace(asset.Hash) == false
                    && string.Equals(
                        asset.Hash,
                        selection.Record.MD5Hash,
                        StringComparison.OrdinalIgnoreCase) == false);
                var allHashesLoaded = targetAssets.All(asset => string.IsNullOrWhiteSpace(asset.Hash) == false);
                if (versionsMatch && allHashesLoaded && hasKnownDifferentBuild == false)
                {
                    completedResults.Add((
                        actionSequence,
                        CreateResult(
                            game,
                            BatchSwapStatus.AlreadyCurrent,
                            actionLabel)));
                    continue;
                }

                plannedUpdates.Add(new PlannedUpdate(
                    actionSequence,
                    game,
                    selection.Record,
                    actionLabel));
            }
        }

        IEqualityComparer<DLLRecord> recordComparer =
            ReferenceEqualityComparer.Instance;
        var downloadErrors = new Dictionary<DLLRecord, string>(recordComparer);
        var verifiedSources = new Dictionary<DLLRecord, VerifiedDllSource>(recordComparer);
        try
        {
            foreach (var record in plannedUpdates
                .Select(update => update.Record)
                .Distinct(recordComparer))
            {
                var availability = await EnsureAvailableAsync(record);
                if (availability.Success == false)
                {
                    downloadErrors[record] = availability.Message;
                }
                else
                {
                    try
                    {
                        verifiedSources[record] = await Task.Run(() => new VerifiedDllSource(
                            record.LocalRecord!.ExpectedPath, record.MD5Hash,
                            !Settings.Instance.AllowUntrusted, WinTrust.VerifyEmbeddedSignature));
                    }
                    catch (Exception error) { downloadErrors[record] = error.Message; }
                }
            }

            var readyUpdates = new List<PlannedUpdate>();
            foreach (var update in plannedUpdates)
            {
                if (downloadErrors.TryGetValue(update.Record, out var downloadError))
                {
                    completedResults.Add((
                        update.Sequence,
                        CreateResult(
                            update.Game,
                            BatchSwapStatus.Error,
                            update.ActionLabel,
                            errorMessage: downloadError)));
                }
                else
                {
                    readyUpdates.Add(update);
                }
            }

            var updatesByGame = readyUpdates.GroupBy(update => update.Game).ToList();
            var scheduledResults = await OverlappingRootScheduler.RunAsync(
                updatesByGame,
                gameUpdates => gameUpdates.Key.InstallPath,
                Math.Max(1, Settings.Instance.BatchSwapConcurrency),
                async (gameUpdates, _) =>
                {
                    var gameResults = new List<(int Sequence, BatchSwapResult Result)>();
                    foreach (var update in gameUpdates)
                    {
                        try
                        {
                            var outcome = await update.Game.UpdateDllAsync(update.Record, verifiedSources[update.Record]).ConfigureAwait(false);
                            gameResults.Add((
                                update.Sequence,
                                CreateResult(
                                    update.Game,
                                    outcome.Success
                                        ? BatchSwapStatus.Swapped
                                        : BatchSwapStatus.Error,
                                    update.ActionLabel,
                                    errorMessage: outcome.Message,
                                    promptToRelaunchAsAdmin: outcome.PromptToRelaunchAsAdmin)));
                        }
                        catch (Exception err)
                        {
                            Logger.Error(
                                err,
                                $"Could not update {update.Record.AssetType} for \"{update.Game.Title}\".");
                            gameResults.Add((
                                update.Sequence,
                                CreateResult(
                                    update.Game,
                                    BatchSwapStatus.Error,
                                    update.ActionLabel,
                                    errorMessage: err.Message)));
                        }
                    }

                    return gameResults;
                }).ConfigureAwait(false);

            foreach (var gameResults in scheduledResults)
            {
                completedResults.AddRange(gameResults);
            }
            return completedResults
                .OrderBy(item => item.Sequence)
                .Select(item => item.Result)
                .ToList();
        }
        finally
        {
            foreach (var source in verifiedSources.Values) source.Dispose();
        }
    }

    static async Task<(bool Success, string Message)> EnsureAvailableAsync(DLLRecord record)
    {
        var localRecord = record.LocalRecord;
        if (localRecord is null)
        {
            return (false, "The local DLL record is unavailable.");
        }

        if (localRecord.IsDownloaded && File.Exists(localRecord.ExpectedPath))
        {
            return (true, string.Empty);
        }

        try
        {
            var download = await record.DownloadAsync();
            if (download.Success == false)
            {
                var message = string.IsNullOrWhiteSpace(download.Message)
                    ? "The DLL download did not complete."
                    : download.Message;
                return (false, message);
            }

            if (File.Exists(localRecord.ExpectedPath) == false)
            {
                return (false, "The downloaded DLL was not found.");
            }

            return (true, string.Empty);
        }
        catch (Exception err)
        {
            Logger.Error(err, $"Could not download {record.AssetType} {record.DisplayName}.");
            return (false, err.Message);
        }
    }

    static BatchSwapResult CreateResult(
        Game game,
        BatchSwapStatus status,
        string actionLabel,
        string reasonKey = "",
        string errorMessage = "",
        bool promptToRelaunchAsAdmin = false)
    {
        return new BatchSwapResult
        {
            GameIdentity = game.ID,
            GameTitle = game.Title,
            Status = status,
            ActionLabel = actionLabel,
            ReasonKey = reasonKey,
            ErrorMessage = errorMessage,
            PromptToRelaunchAsAdmin = promptToRelaunchAsAdmin,
        };
    }
}
