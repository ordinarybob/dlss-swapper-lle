using CommunityToolkit.Mvvm.ComponentModel;
using DLSS_Swapper.Extensions;
using DLSS_Swapper.Helpers;
using DLSS_Swapper.Interfaces;
using DLSS_Swapper.UserControls;
using Microsoft.UI.Xaml.Controls;
using NvAPIWrapper.DRS;
using SkiaSharp;
using SQLite;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DLSS_Swapper.Data;

public abstract partial class Game : ObservableObject, IComparable<Game>, IEquatable<Game> //, INotifyPropertyChanged
{
    static readonly TimeSpan NegativeScanCacheLifetime = TimeSpan.FromDays(7);

    [PrimaryKey]
    [Column("id")]
    public string ID { get; set; } = string.Empty;

    [Column("platform_id")]
    public string PlatformId { get; set; } = string.Empty;

    [ObservableProperty]
    [Column("title")]
    public partial string Title { get; set; } = string.Empty;

    [Column("install_path")]
    public string InstallPath { get; set; } = string.Empty;

    [ObservableProperty]
    [Column("cover_image")]
    public partial string? CoverImage { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial uint? DlssPreset { get; set; }

    [ObservableProperty]
    [Ignore]
    public partial uint? DlssDPreset { get; set; }

    [ObservableProperty]
    [Ignore]
    public partial uint? DlssGPreset { get; set; }

    [Ignore]
    public DriverSettingsProfile? DriverSettingsProfile { get; set; }

    [ObservableProperty]
    [Column("has_swappable_items")]
    public partial bool HasSwappableItems { get; set; } = false;

    [Column("last_scan_time")]
    public DateTime? LastScanTimeUtc { get; set; }

    [ObservableProperty]
    [Column("notes")]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    [Column("is_favourite")]
    public partial bool IsFavourite { get; set; } = false;

    /// <summary>
    /// If the game is hidden from the main list or not. All hidden games are still processed.
    /// If the value is null the user has not set the value and this should be considered as not hidden.
    /// </summary>
    [ObservableProperty]
    [Column("is_hidden")]
    public partial bool? IsHidden { get; set; } = null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEligibilityPending))]
    [Ignore]
    public partial bool Processing { get; set; } = false;

    [Ignore]
    public abstract GameLibrary GameLibrary { get; }

    [Ignore]
    public string ExpectedCoverImage => Path.Combine(Storage.GetImageCachePath(), $"{ID}_400_600.png");

    [Ignore]
    public string ExpectedCustomCoverImage => Path.Combine(Storage.GetImageCachePath(), $"{ID}_custom_400_600.png");

    [Ignore]
    public List<GameAsset> GameAssets { get; } = new List<GameAsset>();

    readonly object _assetsLock = new();
    int _processingGate;

    [Ignore]
    public bool NeedsProcessing { get; set; } = false;

    [Ignore]
    public bool IsEligibilityPending => NeedsProcessing || Processing;

    readonly SemaphoreSlim _coverImageGate = new(1, 1);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentDLSSForSort))]
    [NotifyPropertyChangedFor(nameof(CurrentDLSSVersionSortKey))]
    [Ignore]
    public partial GameAsset? CurrentDLSS { get; set; } = null;

    [Ignore]
    public bool HasCurrentDLSSForSort => CurrentDLSS is not null;

    [Ignore]
    public ulong CurrentDLSSVersionSortKey
    {
        get
        {
            if (CurrentDLSS is null || Version.TryParse(CurrentDLSS.Version, out var version) == false)
            {
                return 0;
            }

            static ulong Component(int value) => (ulong)Math.Clamp(value, 0, ushort.MaxValue);

            return (Component(version.Major) << 48)
                | (Component(version.Minor) << 32)
                | (Component(version.Build) << 16)
                | Component(version.Revision);
        }
    }

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleDLSSFound { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentDLSS_G { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleDLSSGFound { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentDLSS_D { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleDLSSDFound { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentFSR_31_DX12 { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleFSR31DX12Found { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentFSR_31_VK { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleFSR31VKFound { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentXeSS { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleXeSSFound { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentXeLL { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleXeLLFound { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentXeSS_FG { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleXeSSFGFound { get; set; } = false;

    [ObservableProperty]
    [Ignore]
    public partial GameAsset? CurrentXeSS_DX11 { get; set; } = null;

    [ObservableProperty]
    [Ignore]
    public partial bool MultipleXeSSDX11Found { get; set; } = false;

    [Ignore]
    public abstract bool IsReadyToPlay { get; }

    protected void SetID()
    {
        // IDs become filenames; strip path separators and invalid filename characters.

        var platformId = PlatformId;
        foreach (var invalidPathChar in PathHelpers.InvalidFileNamePathChars)
        {
            if (platformId.Contains(invalidPathChar))
            {
                platformId = platformId.Replace(invalidPathChar, '_');
            }
        }

        ID = GameLibrary switch
        {
            GameLibrary.Steam => $"steam_{platformId}",
            GameLibrary.GOG => $"gog_{platformId}",
            GameLibrary.EpicGamesStore => $"epicgamesstore_{platformId}",
            GameLibrary.UbisoftConnect => $"ubisoftconnect_{platformId}",
            GameLibrary.XboxApp => $"xboxapp_{platformId}",
            GameLibrary.ManuallyAdded => $"manuallyadded_{platformId}",
            GameLibrary.BattleNet => $"battlenet_{platformId}",
            GameLibrary.EAApp => $"eaapp_{platformId}",
            _ => throw new Exception($"Unknown GameLibrary {GameLibrary} while setting ID"),
        };
    }

    /// <summary>
    /// Scans supported game assets and refreshes artwork.
    /// </summary>
    public void ProcessGame(
        bool autoSave = true,
        bool forceNeedsProcessing = false,
        bool installPathValidated = false)
    {
        if (Interlocked.CompareExchange(ref _processingGate, 1, 0) != 0)
        {
            return;
        }

        if (Processing == true)
        {
            Interlocked.Exchange(ref _processingGate, 0);
            return;
        }

        if (string.IsNullOrEmpty(InstallPath))
        {
            Interlocked.Exchange(ref _processingGate, 0);
            App.CurrentApp.RunOnUIThread(() =>
            {
                NeedsProcessing = false;
                OnPropertyChanged(nameof(IsEligibilityPending));
            });
            return;
        }

        if (installPathValidated == false && Directory.Exists(InstallPath) == false)
        {
            Interlocked.Exchange(ref _processingGate, 0);
            App.CurrentApp.RunOnUIThread(() =>
            {
                NeedsProcessing = false;
                OnPropertyChanged(nameof(IsEligibilityPending));
            });
            return;
        }

        GameAssetPathIndex.PreparedAssetScan assetScan;
        List<GameAsset> oldGameAssets;
        bool previouslyHadSwappableItems;
        try
        {
            previouslyHadSwappableItems = HasSwappableItems;
            void MarkProcessing()
            {
                Processing = true;
                NeedsProcessing = false;
                HasSwappableItems = false;
            }

            if (GameManager.Instance.ContainsGame(this))
            {
                App.CurrentApp.RunOnUIThread(MarkProcessing);
            }
            else
            {
                MarkProcessing();
            }

            assetScan = GameAssetPathIndex.PrepareFind(InstallPath);
            lock (_assetsLock)
            {
                oldGameAssets = GameAssets.ToList();
            }
        }
        catch
        {
            Interlocked.Exchange(ref _processingGate, 0);
            throw;
        }
        var candidateArtworkQueued = false;

        async Task<bool> FinalizeScanAsync(
            Task<IReadOnlyList<DiscoveredGameAsset>> scanResultTask,
            bool persistImmediately,
            bool keepProcessingOnFailure)
        {
            var newHasSwappableItems = false;
            var newHasStreamlineComponents = false;
            var newHasStreamlineBackups = false;
            var scanCompleted = false;
            var exhaustiveResultsAvailable = false;
            var replacementAssets = new List<GameAsset>();

            try
            {
                var discoveredAssets = await scanResultTask.ConfigureAwait(false);
                exhaustiveResultsAvailable = true;

                var dllHistory = new List<GameHistory>();

                void ProcessGame_ProcessGameAsset(GameAsset gameAsset)
                {
                    var oldGameAsset = oldGameAssets.FirstOrDefault(x => x.Path.Equals(gameAsset.Path, StringComparison.OrdinalIgnoreCase));
                    gameAsset.LoadVersion(oldGameAsset);

                    if (oldGameAsset is not null) // DLL existed previously
                    {
                        if (gameAsset.Version == oldGameAsset.Version)
                        {
                            // NOOP
                        }
                        else
                        {
                            dllHistory.Add(new GameHistory()
                            {
                                GameId = ID,
                                EventType = GameHistoryEventType.DLLChangedExternally,
                                EventTime = DateTime.Now,
                                AssetType = gameAsset.AssetType,
                                AssetPath = gameAsset.Path,
                                AssetVersion = gameAsset.DisplayName,
                            });

                            // If the DLL was changed externally (eg. game update) we delete the backup.
                            // This fixes the issue where looking at your game it may appear to be downgraded but
                            // in reality it is because the game updated to a newer version than you had swapped to.
                            var expectedBackupPath = $"{gameAsset.Path}.dlsss";
                            if (File.Exists(expectedBackupPath))
                            {
                                var tempBackupGameAsset = new GameAsset()
                                {
                                    Id = ID,
                                    AssetType = DLLManager.Instance.GetAssetBackupType(gameAsset.AssetType),
                                    Path = expectedBackupPath,
                                };
                                tempBackupGameAsset.LoadVersion();

                                try
                                {
                                    File.Delete(expectedBackupPath);
                                    dllHistory.Add(new GameHistory()
                                    {
                                        GameId = ID,
                                        EventType = GameHistoryEventType.DLLBackupRemoved,
                                        EventTime = DateTime.Now,
                                        AssetType = tempBackupGameAsset.AssetType,
                                        AssetPath = tempBackupGameAsset.Path,
                                        AssetVersion = tempBackupGameAsset.DisplayName,
                                    });
                                }
                                catch (Exception err)
                                {
                                    Logger.Warning($"Could not delete stale backup {expectedBackupPath}. {err.Message}");
                                }
                            }
                        }
                    }
                    else // DLL is new
                    {
                        dllHistory.Add(new GameHistory()
                        {
                            GameId = ID,
                            EventType = GameHistoryEventType.DLLDetected,
                            EventTime = DateTime.Now,
                            AssetType = gameAsset.AssetType,
                            AssetPath = gameAsset.Path,
                            AssetVersion = gameAsset.DisplayName,
                        });
                    }

                    LoadBackupForGameAsset(gameAsset, replacementAssets, oldGameAssets);

                }

                foreach (var discoveredAsset in discoveredAssets)
                {
                    if (Streamline.StreamlineAssetMetadata.GetDisplayName(discoveredAsset.AssetType) is not null)
                    {
                        // SDK state/backups belong to the Streamline workflow.
                        newHasSwappableItems = true;
                        newHasStreamlineComponents = true;
                        if (newHasStreamlineBackups == false
                            && File.Exists(discoveredAsset.Path + Streamline.StreamlineComponentSet.BackupSuffix))
                        {
                            newHasStreamlineBackups = true;
                        }
                        continue;
                    }
                    var gameAsset = new GameAsset()
                    {
                        Id = ID,
                        AssetType = discoveredAsset.AssetType,
                        Path = discoveredAsset.Path,
                    };
                    ProcessGame_ProcessGameAsset(gameAsset);
                    replacementAssets.Add(gameAsset);
                }

                if (replacementAssets.Count > 0)
                {
                    newHasSwappableItems = true;
                }

                if (oldGameAssets.Count > 0 || replacementAssets.Count > 0)
                {
                    using (await Database.Instance.Mutex.LockAsync().ConfigureAwait(false))
                    {
                        await Database.Instance.Connection.RunInTransactionAsync(connection =>
                        {
                            if (oldGameAssets.Count > 0)
                            {
                                connection.Execute("DELETE FROM game_asset WHERE id = ?", ID);
                            }

                            if (replacementAssets.Count > 0)
                            {
                                connection.InsertAll(dllHistory, false);
                                connection.InsertAll(replacementAssets, false);
                            }
                        }).ConfigureAwait(false);
                    }
                }
                // Artwork loading is independent of detected DLL families.
                {
                    var shouldUpdatedCover = true;

                    if (forceNeedsProcessing == true && File.Exists(ExpectedCustomCoverImage) == false)
                    {
                        // If we are forcing a game load and the custom cover does not exist, force-load the cover.
                    }
                    else
                    {
                        // This shouldn't crash, bit if it does lets not take down the entire processing.
                        try
                        {
                            FileInfo? fileInfo = null;
                            var cachedCoverImage = GetCachedCoverImage();
                            if (cachedCoverImage == ExpectedCustomCoverImage)
                            {
                                // If we are using a custom cover we don't want to try reloading any cover so we don't set fileInfo.
                                shouldUpdatedCover = false;
                            }
                            else if (cachedCoverImage is not null)
                            {
                                fileInfo = new FileInfo(cachedCoverImage);
                            }

                            if (fileInfo is not null)
                            {
                                var daysSinceLastModified = (DateTime.Now - fileInfo.LastWriteTime).TotalDays;

                                // Add +/- 2 days so not all will process at the same time.
                                daysSinceLastModified += (Random.Shared.NextDouble() - 0.5) * 4.0;

                                // If its less than 7 days lets not try refresh.
                                if (daysSinceLastModified < 7)
                                {
                                    shouldUpdatedCover = false;
                                }
                            }
                        }
                        catch (Exception err)
                        {
                            Logger.Error(err);
                            DebuggerHelper.BreakIfAttached();
                        }
                    }

                    try
                    {
                        if (candidateArtworkQueued == false)
                        {
                            GameCoverHydrationQueue.Instance.Enqueue(
                                this,
                                refreshFromSource: shouldUpdatedCover);
                        }
                    }
                    catch
                    {
                        // Artwork failures are logged by the hydration queue and must
                        // not hold up the usable-library barrier.
                    }

                    // Cover implementations post their final property assignment to
                    // the dispatcher. Drain that assignment before exhaustive work.
                    await App.CurrentApp.RunOnUIThreadAsync(async () =>
                    {
                        await Task.Yield();
                    }).ConfigureAwait(false);
                }

                scanCompleted = true;
            }
            catch (Exception err)
            {
                Logger.Error(err);
                DebuggerHelper.BreakIfAttached();
            }
            finally
            {
                var releaseGate = !(keepProcessingOnFailure && scanCompleted == false);
                try
                {
                    await App.CurrentApp.RunOnUIThreadAsync(async () =>
                    {
                        NeedsProcessing = scanCompleted == false;
                        if (scanCompleted == false && exhaustiveResultsAvailable == false)
                        {
                            lock (_assetsLock)
                            {
                                GameAssets.Clear();
                                GameAssets.AddRange(oldGameAssets);
                            }
                            UpdateCurrentDLLsFromGameAssets();
                            HasSwappableItems = previouslyHadSwappableItems || oldGameAssets.Count > 0;
                        }
                        else
                        {
                            if (scanCompleted)
                            {
                                lock (_assetsLock)
                                {
                                    GameAssets.Clear();
                                    GameAssets.AddRange(replacementAssets);
                                }
                                SetStreamlineFlags(newHasStreamlineComponents, newHasStreamlineBackups);
                                UpdateCurrentDLLsFromGameAssets();
                            }
                            HasSwappableItems = scanCompleted && newHasSwappableItems;
                        }
                        if (scanCompleted)
                        {
                            LastScanTimeUtc = DateTime.UtcNow;
                        }

                        if (autoSave)
                        {
                            scanCompleted &= await SaveToDatabaseAsync(persistImmediately);
                        }

                        NeedsProcessing = scanCompleted == false;
                        Processing = keepProcessingOnFailure && scanCompleted == false;
                        releaseGate = !(keepProcessingOnFailure && scanCompleted == false);
                    }).ConfigureAwait(false);
                }
                finally
                {
                    if (releaseGate)
                    {
                        Interlocked.Exchange(ref _processingGate, 0);
                    }
                }
            }

            return scanCompleted;
        }

        try
        {
            GameScanQueue.Instance.Enqueue(async () =>
            {
                IReadOnlyList<DiscoveredGameAsset> candidateAssets = [];
                var candidatePublished = false;
                try
                {
                    candidateAssets = await assetScan.ExecuteCandidatesAsync().ConfigureAwait(false);
                    // A prior deep scan may have found a valid nonstandard path. Recheck
                    // that exact path directly so later fast scans remain fast and do not
                    // discard a previously confirmed asset.
                    if (oldGameAssets.Count > 0)
                    {
                        var retainedCandidates = candidateAssets.ToList();
                        var retainedPaths = retainedCandidates
                            .Select(static asset => asset.Path)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        foreach (var oldGameAsset in oldGameAssets)
                        {
                            if (File.Exists(oldGameAsset.Path)
                                && GameAssetPathIndex.TryGetAssetType(
                                    Path.GetFileName(oldGameAsset.Path),
                                    out var assetType)
                                && retainedPaths.Add(oldGameAsset.Path))
                            {
                                retainedCandidates.Add(new DiscoveredGameAsset(oldGameAsset.Path, assetType));
                            }
                        }

                        candidateAssets = retainedCandidates;
                    }
                    if (candidateAssets.Count == 0)
                    {
                        return;
                    }

                    var provisionalHasStreamline = false;
                    var provisionalHasStreamlineBackups = false;
                    foreach (var candidateAsset in candidateAssets)
                    {
                        if (Streamline.StreamlineAssetMetadata.GetDisplayName(candidateAsset.AssetType) is not null)
                        {
                            provisionalHasStreamline = true;
                            if (provisionalHasStreamlineBackups == false
                                && File.Exists(candidateAsset.Path + Streamline.StreamlineComponentSet.BackupSuffix))
                            {
                                provisionalHasStreamlineBackups = true;
                            }
                        }
                    }

                    var provisionalAssets = candidateAssets
                        .Where(asset => Streamline.StreamlineAssetMetadata.GetDisplayName(asset.AssetType) is null)
                        .Select(discoveredAsset => new GameAsset()
                        {
                            Id = ID,
                            AssetType = discoveredAsset.AssetType,
                            Path = discoveredAsset.Path,
                        })
                        .ToList();
                    foreach (var provisionalAsset in provisionalAssets)
                    {
                        var cachedAsset = oldGameAssets.FirstOrDefault(x =>
                            x.Path.Equals(provisionalAsset.Path, StringComparison.OrdinalIgnoreCase));
                        provisionalAsset.LoadVersion(cachedAsset);
                    }

                    var localCoverImage = FindLocalCoverImage();

                    await App.CurrentApp.RunOnUIThreadAsync(() =>
                    {
                        if (localCoverImage is not null)
                        {
                            CoverImage = localCoverImage;
                        }
                        lock (_assetsLock)
                        {
                            GameAssets.Clear();
                            GameAssets.AddRange(provisionalAssets);
                        }
                        SetStreamlineFlags(provisionalHasStreamline, provisionalHasStreamlineBackups);
                        UpdateCurrentDLLsFromGameAssets();
                        HasSwappableItems = true;
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);

                    if (localCoverImage is null)
                    {
                        candidateArtworkQueued = true;
                        GameCoverHydrationQueue.Instance.Enqueue(this);
                    }

                    candidatePublished = true;
                }
                catch (Exception err)
                {
                    // Candidate discovery is an acceleration layer. The exhaustive scan
                    // below remains authoritative if this pass cannot complete.
                    Logger.Error(err);
                }
                finally
                {
                    assetScan.CompleteCandidatePublication(candidatePublished);
                    var followUpScheduled = false;
                    try
                    {
                        if (assetScan.ExhaustiveScan == false && candidateAssets.Count > 0)
                        {
                            var candidateResultTask = Task.FromResult(candidateAssets);
                            GameScanQueue.Instance.Enqueue(async () =>
                            {
                                var succeeded = false;
                                var exhaustiveScheduled = false;
                                try
                                {
                                    succeeded = await FinalizeScanAsync(
                                        candidateResultTask,
                                        persistImmediately: true,
                                        keepProcessingOnFailure: true).ConfigureAwait(false);
                                }
                                finally
                                {
                                    if (succeeded == false)
                                    {
                                        try
                                        {
                                            var exhaustiveResultTask = assetScan.ExecuteAsync();
                                            GameScanQueue.Instance.EnqueueAfter(
                                                exhaustiveResultTask,
                                                () => FinalizeScanAsync(
                                                    exhaustiveResultTask,
                                                    persistImmediately: false,
                                                    keepProcessingOnFailure: false));
                                            exhaustiveScheduled = true;
                                        }
                                        catch (Exception err)
                                        {
                                            Logger.Error(err);
                                            Interlocked.Exchange(ref _processingGate, 0);
                                        }
                                    }

                                    assetScan.CompleteCandidateProcessing(succeeded);
                                    if (succeeded == false && exhaustiveScheduled == false)
                                    {
                                        Interlocked.Exchange(ref _processingGate, 0);
                                    }
                                }
                            });
                            followUpScheduled = true;
                        }
                        else
                        {
                            var exhaustiveResultTask = assetScan.ExecuteAsync();
                            GameScanQueue.Instance.EnqueueAfter(
                                exhaustiveResultTask,
                                () => FinalizeScanAsync(
                                    exhaustiveResultTask,
                                    persistImmediately: false,
                                    keepProcessingOnFailure: false));
                            followUpScheduled = true;
                        }
                    }
                    finally
                    {
                        if (followUpScheduled == false)
                        {
                            Interlocked.Exchange(ref _processingGate, 0);
                        }
                    }
                }
            }, trackProgress: false);
        }
        catch
        {
            Interlocked.Exchange(ref _processingGate, 0);
            throw;
        }
    }

    void LoadBackupForGameAsset(
        GameAsset gameAsset,
        List<GameAsset> replacementAssets,
        IReadOnlyList<GameAsset> cachedAssets)
    {
        var backupPath = $"{gameAsset.Path}.dlsss";
        if (File.Exists(backupPath))
        {
            var gameAssetBackup = new GameAsset()
            {
                Id = ID,
                AssetType = DLLManager.Instance.GetAssetBackupType(gameAsset.AssetType),
                Path = backupPath,
            };
            var cachedBackup = cachedAssets.FirstOrDefault(x =>
                x.Path.Equals(backupPath, StringComparison.OrdinalIgnoreCase));
            gameAssetBackup.LoadVersion(cachedBackup);
            replacementAssets.Add(gameAssetBackup);
        }
    }

    public async Task LoadCoverImageAsync()
    {
        await _coverImageGate.WaitAsync().ConfigureAwait(false);
        try
        {

            var cachedCoverImage = GetCachedCoverImage();
            if (cachedCoverImage is not null)
            {
                App.CurrentApp.RunOnUIThread(() =>
                {
                    CoverImage = cachedCoverImage;
                });
            }
            else
            {
                // If no cover exists use the abstracted method to get the game as expect for this library.
                await UpdateCacheImageAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _coverImageGate.Release();
        }
    }

    string? GetCachedCoverImage()
    {
        if (File.Exists(ExpectedCustomCoverImage))
        {
            return ExpectedCustomCoverImage;
        }

        if (File.Exists(ExpectedCoverImage))
        {
            return ExpectedCoverImage;
        }

        if (string.IsNullOrWhiteSpace(CoverImage) == false && File.Exists(CoverImage))
        {
            return CoverImage;
        }

        return null;
    }

    protected virtual string? FindLocalCoverImage()
    {
        return GetCachedCoverImage();
    }

    internal bool PrimeCachedCoverImage()
    {
        var cachedCoverImage = GetCachedCoverImage();
        if (cachedCoverImage is null)
        {
            return false;
        }

        CoverImage = cachedCoverImage;
        return true;
    }

    protected void UseLocalCoverImage(string coverImagePath)
    {
        App.CurrentApp.RunOnUIThread(() =>
        {
            CoverImage = coverImagePath;
        });
    }

    protected abstract Task UpdateCacheImageAsync();

    internal async Task RefreshCoverFromSourceAsync()
    {
        await _coverImageGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await UpdateCacheImageAsync().ConfigureAwait(false);
        }
        finally
        {
            _coverImageGate.Release();
        }
    }

    internal async Task EnsureAssetHashesAsync(IReadOnlyList<GameAsset> assets)
    {
        var assetsToCheck = assets
            .GroupBy(asset => asset.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        if (assetsToCheck.Count == 0)
        {
            return;
        }

        var assetsToPersist = await Task.Run(() =>
        {
            var changedAssets = new List<GameAsset>();
            foreach (var asset in assetsToCheck)
            {
                if (asset.HasCurrentHash() == false)
                {
                    asset.EnsureHashLoaded();
                    changedAssets.Add(asset);
                }
            }
            return changedAssets;
        }).ConfigureAwait(false);
        if (assetsToPersist.Count == 0)
        {
            return;
        }

        using (await Database.Instance.Mutex.LockAsync())
        {
            foreach (var asset in assetsToPersist)
            {
                await Database.Instance.Connection.ExecuteAsync(
                    "UPDATE game_asset SET version = ?, hash = ?, file_length = ?, last_write_time_utc_ticks = ? WHERE id = ? AND asset_type = ? AND path = ?",
                    asset.Version,
                    asset.Hash,
                    asset.FileLength,
                    asset.LastWriteTimeUtcTicks,
                    asset.Id,
                    asset.AssetType,
                    asset.Path).ConfigureAwait(false);
            }
        }
    }

    internal async Task<(bool Success, string Message, bool PromptToRelaunchAsAdmin)> ResetDllAsync(GameAssetType gameAssetType)
    {
        var backupRecordType = DLLManager.Instance.GetAssetBackupType(gameAssetType);
        List<GameAsset> existingBackupRecords;
        lock (_assetsLock)
        {
            existingBackupRecords = this.GameAssets.Where(x => x.AssetType == backupRecordType).ToList();
        }

        if (existingBackupRecords.Count == 0)
        {
            Logger.Info("No backup records found.");
            return (false, "Unable to reset to default. Please repair your game manually.", false);
        }

        var plannedResets = new List<(GameAsset Backup, GameAsset Existing)>(existingBackupRecords.Count);
        foreach (var existingBackupRecord in existingBackupRecords)
        {
            if (existingBackupRecord.Path.EndsWith(".dlsss", StringComparison.OrdinalIgnoreCase) == false)
            {
                Logger.Warning($"Backup record path did not end with .dlsss: {existingBackupRecord.Path}");
                return (false, "Unable to reset to default. Please repair your game manually.", false);
            }

            var primaryRecordName = existingBackupRecord.Path[..^6];
            List<GameAsset> existingRecords;
            lock (_assetsLock)
            {
                existingRecords = this.GameAssets
                    .Where(x => x.AssetType == gameAssetType && x.Path.Equals(primaryRecordName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            if (existingRecords.Count != 1)
            {
                Logger.Info("Backup record was found, existing records were not.");
                return (false, "Unable to reset to default. Please repair your game manually.", false);
            }

            plannedResets.Add((existingBackupRecord, existingRecords[0]));
        }

        var dllHistory = new List<GameHistory>(plannedResets.Count);
        var restoredPairs = new List<(GameAsset Backup, GameAsset Existing, GameAsset Restored, string? PreResetTempPath)>();
        var preResetTempPaths = new List<string>();

        void RollbackRestoredFiles()
        {
            for (var i = restoredPairs.Count - 1; i >= 0; i--)
            {
                var (backup, existing, _, preResetTempPath) = restoredPairs[i];
                try
                {
                    if (File.Exists(existing.Path))
                    {
                        File.Move(existing.Path, backup.Path, true);
                    }

                    if (preResetTempPath is not null && File.Exists(preResetTempPath))
                    {
                        File.Move(preResetTempPath, existing.Path, true);
                    }
                }
                catch (Exception rollbackErr)
                {
                    Logger.Error(rollbackErr, $"Failed to roll back reset for {existing.Path}.");
                }
            }
        }

        try
        {
            foreach (var (existingBackupRecord, existingRecord) in plannedResets)
            {
                var backupHash = existingBackupRecord.HasCurrentHash()
                    ? existingBackupRecord.Hash
                    : string.Empty;

                string? preResetTempPath = null;
                if (File.Exists(existingRecord.Path))
                {
                    preResetTempPath = $"{existingRecord.Path}.dlsss.reset-tmp-{Guid.NewGuid():N}";
                    StagedFile.CopyVerified(existingRecord.Path, preResetTempPath, overwrite: true);
                    preResetTempPaths.Add(preResetTempPath);
                }

                File.Move(existingBackupRecord.Path, existingRecord.Path, true);

                var newGameAsset = new GameAsset()
                {
                    Id = ID,
                    AssetType = gameAssetType,
                    Path = existingRecord.Path,
                };
                newGameAsset.SetKnownVersionAndHash(existingBackupRecord.Version, backupHash);

                restoredPairs.Add((existingBackupRecord, existingRecord, newGameAsset, preResetTempPath));

                dllHistory.Add(new GameHistory()
                {
                    GameId = ID,
                    EventType = GameHistoryEventType.DLLReset,
                    EventTime = DateTime.Now,
                    AssetType = gameAssetType,
                    AssetPath = existingRecord.Path,
                    AssetVersion = existingBackupRecord.DisplayName,
                });
            }

            List<GameAsset> assetsSnapshot;
            lock (_assetsLock)
            {
                assetsSnapshot = GameAssets.ToList();
                foreach (var (backup, existing, restored, _) in restoredPairs)
                {
                    assetsSnapshot.Remove(existing);
                    assetsSnapshot.Remove(backup);
                    assetsSnapshot.Add(restored);
                }
            }

            using (await Database.Instance.Mutex.LockAsync().ConfigureAwait(false))
            {
                await Database.Instance.Connection.RunInTransactionAsync(connection =>
                {
                    connection.InsertAll(dllHistory, false);
                    connection.Execute("DELETE FROM game_asset WHERE id = ?", ID);
                    connection.InsertAll(assetsSnapshot, false);
                }).ConfigureAwait(false);
            }

            lock (_assetsLock)
            {
                foreach (var (backup, existing, restored, _) in restoredPairs)
                {
                    GameAssets.Remove(existing);
                    GameAssets.Remove(backup);
                    GameAssets.Add(restored);
                }
            }

            foreach (var (_, _, restored, _) in restoredPairs)
            {
                UpdateCurrentAsset(restored, gameAssetType);
            }

            return (true, string.Empty, false);
        }
        catch (UnauthorizedAccessException err)
        {
            RollbackRestoredFiles();
            Logger.Error(err);
            if (App.CurrentApp.IsAdminUser() is false)
            {
                return (false, "Unable to reset to default. Running DLSS Swapper LLE as administrator may fix this.", true);
            }
            else
            {
                return (false, "Unable to reset to default. Please repair your game manually.", false);
            }
        }
        catch (Exception err)
        {
            RollbackRestoredFiles();
            Logger.Error(err);
            return (false, "Unable to reset to default. Please repair your game manually.", false);
        }
        finally
        {
            foreach (var tempPath in preResetTempPaths)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (Exception cleanupErr)
                {
                    Logger.Warning($"Unable to remove temporary reset pre-image {tempPath}. {cleanupErr.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Replaces matching game assets with the selected DLL.
    /// </summary>
    /// <returns>Tuple containing a boolean of Success, if this is false there will be an error message in the Message response.</returns>
    internal async Task<(bool Success, string Message, bool PromptToRelaunchAsAdmin)> UpdateDllAsync(DLLRecord dllRecord,
        VerifiedDllSource? verifiedSource = null)
    {
        if (dllRecord is null)
        {
            return (false, "Unable to swap dll as your dll record was not found.", false);
        }

        if (dllRecord.LocalRecord is null)
        {
            return (false, "Unable to swap dll as your local dll record was not found.", false);
        }

        if (File.Exists(dllRecord.LocalRecord.ExpectedPath) == false)
        {
            return (false, "Downloaded dll not found.", false);
        }

        List<GameAsset> existingRecords;
        var backupRecordType = DLLManager.Instance.GetAssetBackupType(dllRecord.AssetType);
        List<GameAsset> existingBackupRecords;
        lock (_assetsLock)
        {
            existingRecords = this.GameAssets.Where(x => x.AssetType == dllRecord.AssetType).ToList();
            existingBackupRecords = this.GameAssets.Where(x => x.AssetType == backupRecordType).ToList();
        }

        if (existingRecords.Count == 0)
        {
            return (false, "Unable to swap dll as there were no dll records to update.", false);
        }

        VerifiedDllSource? ownedSource = null;
        try
        {
            if (verifiedSource is null)
                verifiedSource = ownedSource = new VerifiedDllSource(dllRecord.LocalRecord.ExpectedPath,
                    dllRecord.MD5Hash, !Settings.Instance.AllowUntrusted, WinTrust.VerifyEmbeddedSignature);
        }
        catch (Exception error) { return (false, error.Message, false); }
        using var sourceLease = ownedSource;
        if (!verifiedSource.Matches(dllRecord.LocalRecord.ExpectedPath, dllRecord.MD5Hash, !Settings.Instance.AllowUntrusted))
            return (false, "The validated source DLL no longer matches this update.", false);
        var versionInfo = FileVersionInfo.GetVersionInfo(dllRecord.LocalRecord.ExpectedPath);
        var dllVersion = versionInfo.GetFormattedFileVersion();

        var newGameAssets = new List<GameAsset>();
        var createdBackupPaths = new List<string>();

        void CleanupCreatedBackups()
        {
            foreach (var backupPath in createdBackupPaths)
            {
                try
                {
                    if (File.Exists(backupPath))
                    {
                        File.Delete(backupPath);
                    }
                }
                catch (Exception cleanupErr)
                {
                    Logger.Warning($"Unable to remove newly created backup {backupPath} after rollback. {cleanupErr.Message}");
                }
            }
        }

        {
            // Each installed copy needs its own original; another copy's backup
            // does not cover this path.
            foreach (var existingRecord in existingRecords)
            {
                var dllPath = Path.GetDirectoryName(existingRecord.Path);
                if (string.IsNullOrEmpty(dllPath))
                {
                    CleanupCreatedBackups();
                    Logger.Error("dllPath was null or empty.");
                    return (false, "Unable to swap dll. Please check your error log for more information.", false);
                }

                // Ensure we don't do anything if the target exists.
                var backupDllPath = $"{existingRecord.Path}.dlsss";
                var recordedBackup = existingBackupRecords.FirstOrDefault(asset =>
                    asset.Path.Equals(backupDllPath, StringComparison.OrdinalIgnoreCase));
                if (recordedBackup is not null)
                {
                    if (!File.Exists(backupDllPath))
                    {
                        CleanupCreatedBackups();
                        return (false, ResourceHelper.GetString("GamePage_OriginalBackupMissing"), false);
                    }
                    continue;
                }
                {
                    try
                    {
                        if (!File.Exists(backupDllPath))
                        {
                            StagedFile.CopyVerified(existingRecord.Path, backupDllPath, overwrite: false);
                            createdBackupPaths.Add(backupDllPath);
                        }

                        var backupGameAsset = new GameAsset()
                        {
                            Id = ID,
                            AssetType = backupRecordType,
                            Path = backupDllPath,
                        };
                        // An existing unrecorded backup may predate the installed
                        // DLL. Read its own version rather than labeling it current.
                        backupGameAsset.LoadVersion();
                        newGameAssets.Add(backupGameAsset);
                    }
                    catch (UnauthorizedAccessException err)
                    {
                        CleanupCreatedBackups();
                        Logger.Error(err);
                        if (App.CurrentApp.IsAdminUser() is false)
                        {
                            return (false, "Unable to swap dll as we are unable to write to the target directory. Running DLSS Swapper LLE as administrator may fix this.", true);

                        }
                        else
                        {
                            return (false, "Unable to swap dll as we are unable to write to the target directory.", false);
                        }
                    }
                    catch (Exception err)
                    {
                        CleanupCreatedBackups();
                        Logger.Error(err);
                        return (false, "Unable to swap dll. Please check your error log for more information.", false);
                    }
                }
            }
        }

        var dllHistory = new List<GameHistory>();
        var preImageTempPaths = new List<string>();
        var attemptedTargets = new List<(string TargetPath, string TempPath)>();

        void RollbackReplacedTargets()
        {
            var allRolledBack = true;
            for (var i = attemptedTargets.Count - 1; i >= 0; i--)
            {
                var (targetPath, tempPath) = attemptedTargets[i];
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Move(tempPath, targetPath, overwrite: true);
                    }
                }
                catch (Exception rollbackErr)
                {
                    allRolledBack = false;
                    Logger.Error(rollbackErr, $"Failed to roll back {targetPath} from {tempPath}.");
                }
            }

            if (allRolledBack)
            {
                CleanupCreatedBackups();
            }
        }

        try
        {
            foreach (var existingRecord in existingRecords)
            {
                var preImagePath = $"{existingRecord.Path}.dlsss.swap-tmp-{Guid.NewGuid():N}";
                StagedFile.CopyVerified(existingRecord.Path, preImagePath, overwrite: true);
                preImageTempPaths.Add(preImagePath);
                attemptedTargets.Add((existingRecord.Path, preImagePath));

                StagedFile.CopyVerified(dllRecord.LocalRecord.ExpectedPath, existingRecord.Path, dllRecord.MD5Hash);

                var newGameAsset = new GameAsset()
                {
                    Id = ID,
                    AssetType = dllRecord.AssetType,
                    Path = existingRecord.Path,
                };
                newGameAsset.SetKnownVersionAndHash(dllVersion, dllRecord.MD5Hash);
                // The downloaded record already supplies the exact version and hash.
                newGameAssets.Add(newGameAsset);

                dllHistory.Add(new GameHistory()
                {
                    GameId = ID,
                    EventType = GameHistoryEventType.DLLSwapped,
                    EventTime = DateTime.Now,
                    AssetType = dllRecord.AssetType,
                    AssetPath = existingRecord.Path,
                    AssetVersion = dllRecord.DisplayName,
                });
            }

            List<GameAsset> assetsSnapshot;
            lock (_assetsLock)
            {
                assetsSnapshot = GameAssets.ToList();
                foreach (var existingRecord in existingRecords)
                {
                    assetsSnapshot.Remove(existingRecord);
                }
                assetsSnapshot.AddRange(newGameAssets);
            }

            using (await Database.Instance.Mutex.LockAsync().ConfigureAwait(false))
            {
                await Database.Instance.Connection.RunInTransactionAsync(connection =>
                {
                    connection.InsertAll(dllHistory, false);
                    connection.Execute("DELETE FROM game_asset WHERE id = ?", ID);
                    connection.InsertAll(assetsSnapshot, false);
                }).ConfigureAwait(false);
            }

            lock (_assetsLock)
            {
                foreach (var existingRecord in existingRecords)
                {
                    GameAssets.Remove(existingRecord);
                }
                GameAssets.AddRange(newGameAssets);
            }

            // Using FirstOrDefault as there may be multiple, but we only care about using the information of the first.
            var firstNewGameAsset = newGameAssets.FirstOrDefault(x => x.AssetType == dllRecord.AssetType);
            if (firstNewGameAsset is not null)
            {
                UpdateCurrentAsset(firstNewGameAsset, dllRecord.AssetType);
            }

            return (true, string.Empty, false);
        }
        catch (UnauthorizedAccessException err)
        {
            RollbackReplacedTargets();
            Logger.Error(err);
            if (App.CurrentApp.IsAdminUser() is false)
            {
                return (false, "Unable to swap dll as we are unable to write to the target directory. Running DLSS Swapper LLE as administrator may fix this.", true);
            }
            else
            {
                return (false, "Unable to swap dll as we are unable to write to the target directory.", false);
            }
        }
        catch (IOException err) when (err.HResult == -2147024864)
        {
            RollbackReplacedTargets();
            Logger.Error(err);
            return (false, "Unable to swap dll. It appears to be in use by another program. Is your game currently running?", false);
        }
        catch (Exception err)
        {
            RollbackReplacedTargets();
            Logger.Error(err);
            return (false, "Unable to swap dll. Please check your error log for more information.", false);
        }
        finally
        {
            foreach (var tempPath in preImageTempPaths)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (Exception cleanupErr)
                {
                    Logger.Warning($"Unable to remove temporary swap pre-image {tempPath}. {cleanupErr.Message}");
                }
            }
        }
    }

    void UpdateCurrentAsset(GameAsset newGameAsset, GameAssetType gameAssetType)
    {
        App.CurrentApp.RunOnUIThread(() =>
        {
            if (gameAssetType == GameAssetType.DLSS)
            {
                CurrentDLSS = null;
                CurrentDLSS = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.DLSS_G)
            {
                CurrentDLSS_G = null;
                CurrentDLSS_G = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.DLSS_D)
            {
                CurrentDLSS_D = null;
                CurrentDLSS_D = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.FSR_31_DX12)
            {
                CurrentFSR_31_DX12 = null;
                CurrentFSR_31_DX12 = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.FSR_31_VK)
            {
                CurrentFSR_31_VK = null;
                CurrentFSR_31_VK = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.XeSS)
            {
                CurrentXeSS = null;
                CurrentXeSS = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.XeSS_FG)
            {
                CurrentXeSS_FG = null;
                CurrentXeSS_FG = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.XeSS_DX11)
            {
                CurrentXeSS_DX11 = null;
                CurrentXeSS_DX11 = newGameAsset;
            }
            else if (gameAssetType == GameAssetType.XeLL)
            {
                CurrentXeLL = null;
                CurrentXeLL = newGameAsset;
            }
            else
            {
                Logger.Error($"Unknown AssetType: {gameAssetType}");
            }

            NotifyTriagePropertiesChanged();
        });
    }

    #region IComparable<Game>
    public int CompareTo(Game? other)
    {
        if (other is null)
        {
            return -1;
        }

        return Title.CompareTo(other.Title);
    }
    #endregion

    internal static (int Width, int Height) ComputeMinResizeDimensions(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || maxWidth <= 0 || maxHeight <= 0)
        {
            return (Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));
        }

        if (sourceWidth <= maxWidth || sourceHeight <= maxHeight)
        {
            return (sourceWidth, sourceHeight);
        }

        var scale = Math.Max((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight);
        var targetWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        return (targetWidth, targetHeight);
    }

    static void SaveResizedCoverAsPng(Stream seekableImageStream, string destinationPath, int maxWidth, int maxHeight)
    {
        using var bitmap = SKBitmap.Decode(seekableImageStream);
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            throw new InvalidDataException("Could not decode cover image.");
        }

        var (targetWidth, targetHeight) = ComputeMinResizeDimensions(bitmap.Width, bitmap.Height, maxWidth, maxHeight);
        SKBitmap? resizedBitmap = null;
        try
        {
            var finalBitmap = bitmap;
            if (targetWidth != bitmap.Width || targetHeight != bitmap.Height)
            {
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
                resizedBitmap = bitmap.Resize(new SKImageInfo(targetWidth, targetHeight), sampling);
                if (resizedBitmap is not null)
                {
                    finalBitmap = resizedBitmap;
                }
            }

            using var skImage = SKImage.FromBitmap(finalBitmap);
            if (skImage is null)
            {
                throw new InvalidOperationException("Could not create SkiaSharp image from bitmap.");
            }

            using var encodedData = skImage.Encode(SKEncodedImageFormat.Png, 100);
            if (encodedData is null)
            {
                throw new InvalidOperationException("Could not encode cover image as PNG.");
            }

            Storage.CreateDirectoryForFileIfNotExists(destinationPath);
            using var staged = new StagedOutputFile(destinationPath);
            encodedData.SaveTo(staged.Stream);
            staged.Commit();
        }
        finally
        {
            resizedBitmap?.Dispose();
        }
    }

    protected async Task ResizeCoverAsync(Stream imageStream)
    {
        try
        {
            if (imageStream.CanSeek)
            {
                SaveResizedCoverAsPng(imageStream, ExpectedCoverImage, 200 * 2, 300 * 2);
            }
            else
            {
                using var bufferedStream = new MemoryStream();
                await imageStream.CopyToAsync(bufferedStream).ConfigureAwait(false);
                bufferedStream.Position = 0;
                SaveResizedCoverAsPng(bufferedStream, ExpectedCoverImage, 200 * 2, 300 * 2);
            }

            App.CurrentApp.RunOnUIThread(() =>
            {
                CoverImage = null;
                CoverImage = ExpectedCoverImage;
            });
        }
        catch (Exception err)
        {
            Logger.Error(err);
        }
    }

    public void AddCustomCover(string imageSource)
    {
        using (var fileStream = File.OpenRead(imageSource))
        {
            AddCustomCover(fileStream);
        }
    }

    public void AddCustomCover(Stream stream)
    {
        try
        {
            if (stream.CanSeek)
            {
                SaveResizedCoverAsPng(stream, ExpectedCustomCoverImage, 200 * 3, 300 * 3);
            }
            else
            {
                using var bufferedStream = new MemoryStream();
                stream.CopyTo(bufferedStream);
                bufferedStream.Position = 0;
                SaveResizedCoverAsPng(bufferedStream, ExpectedCustomCoverImage, 200 * 3, 300 * 3);
            }

            App.CurrentApp.RunOnUIThread(() =>
            {
                CoverImage = ExpectedCustomCoverImage;
            });
        }
        catch (Exception err)
        {
            Logger.Error(err);
        }
    }

    protected async Task<bool> DownloadCoverAsync(string url)
    {
        const long MaxCoverImageBytes = 15L * 1024 * 1024;

        if (string.IsNullOrWhiteSpace(url))
        {
            Logger.Error($"Tried to download cover image but url was null or empty. Game: {Title}, Library: {GameLibrary}");
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var coverUri) ||
            !string.Equals(coverUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            Logger.Error($"Tried to download cover image but url was not a valid HTTPS URL. Game: {Title}, Library: {GameLibrary}, Url: {url}");
            return false;
        }

        try
        {
            using (var memoryStream = new MemoryStream())
            {
                var fileDownloader = new FileDownloader(url, 0);
                await fileDownloader.DownloadFileToStreamAsync(memoryStream, maxBytes: MaxCoverImageBytes).ConfigureAwait(false);
                memoryStream.Position = 0;

                await ResizeCoverAsync(memoryStream).ConfigureAwait(false);
            }
            return true;
        }
        catch (Exception err)
        {
            Logger.Error(err, $"For url: {url}");
            return false;
        }
    }

    public async Task<bool> SaveToDatabaseAsync(bool bypassBatch = false)
    {
        try
        {
            if (bypassBatch == false && GameDatabaseWriteBatch.Instance.TryEnqueue(this))
            {
                return true;
            }

            var rowsChanged = -1;
            using (await Database.Instance.Mutex.LockAsync())
            {
                rowsChanged = await Database.Instance.Connection.InsertOrReplaceAsync(this);
            }
            if (rowsChanged == 0)
            {
                // TODO: Investigate zero-row results from InsertOrReplaceAsync.
                Logger.Error($"Tried to save game to database but rowsChanged was 0.");
                return false;
            }
            return true;
        }
        catch (Exception err)
        {
            Logger.Error(err);
            DebuggerHelper.BreakIfAttached();
            return false;
        }
    }

    public async Task<bool> DeleteAsync(bool deleteBackups = true)
    {
        try
        {
            if (deleteBackups)
            {
                // Sometimes when a game is uninstalled the backup files are not removed, so ensure they are.
                List<GameAsset> gameAssets;
                using (await Database.Instance.Mutex.LockAsync().ConfigureAwait(false))
                {
                    gameAssets = await Database.Instance.Connection.Table<GameAsset>().Where(ga => ga.Id == ID).ToListAsync().ConfigureAwait(false);
                }
                foreach (var cachedGameAsset in gameAssets)
                {
                    // If its a file we made we should attempt to delete it.
                    if (DllFamilyRegistry.IsBackupType(cachedGameAsset.AssetType))
                    {
                        if (File.Exists(cachedGameAsset.Path))
                        {
                            Logger.Info($"Deleting {cachedGameAsset.Path}");
                            try
                            {
                                File.Delete(cachedGameAsset.Path);
                            }
                            catch (Exception err)
                            {
                                Logger.Error(err, $"Could not delete {cachedGameAsset.Path}");
                            }
                        }
                    }
                }
            }
            using (await Database.Instance.Mutex.LockAsync())
            {
                await Database.Instance.Connection.Table<GameAsset>().DeleteAsync(ga => ga.Id == ID).ConfigureAwait(false);
            }

            var thumbnailImages = Directory.GetFiles(Storage.GetImageCachePath(), $"{ID}_*", SearchOption.AllDirectories);
            foreach (var thumbnailImage in thumbnailImages)
            {
                try
                {
                    Logger.Info($"Deleting {thumbnailImage}");
                    File.Delete(thumbnailImage);
                }
                catch (Exception err)
                {
                    Logger.Error(err, $"Could not delete {thumbnailImage}");
                }
            }

            using (await Database.Instance.Mutex.LockAsync())
            {
                await Database.Instance.Connection.DeleteAsync(this).ConfigureAwait(false);
            }

            GameManager.Instance.RemoveGame(this);
            return true;
        }
        catch (Exception err)
        {
            Logger.Error(err);
            return false;
        }
    }

    public async Task PromptToRemoveCustomCover()
    {
        var dialog = new EasyContentDialog(App.CurrentApp.MainWindow.Content.XamlRoot)
        {
            Title = ResourceHelper.GetString("Game_CustomCoverRemove"),
            PrimaryButtonText = ResourceHelper.GetString("General_Remove"),
            CloseButtonText = ResourceHelper.GetString("General_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = ResourceHelper.GetString("Game_AreYouSureRemoveCustomCover"),
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            CoverImage = null;

            if (File.Exists(ExpectedCustomCoverImage))
            {
                File.Delete(ExpectedCustomCoverImage);
            }

            if (this.GameLibrary == GameLibrary.ManuallyAdded)
            {
                await SaveToDatabaseAsync();
            }

            // Will load default or attempt to fetch fresh.
            await LoadCoverImageAsync();
        }
    }

    public void PromptToBrowseCustomCover()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(App.CurrentApp.MainWindow);

            var fileFilters = new List<FileSystemHelper.FileFilter>()
            {
                new FileSystemHelper.FileFilter("Image files", "*.jpg; *.jpeg; *.png; *.webp"),
            };

            var coverImageFile = FileSystemHelper.OpenFile(hWnd, fileFilters, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));

            if (string.IsNullOrWhiteSpace(coverImageFile))
            {
                return;
            }

            AddCustomCover(coverImageFile);
        }
        catch (Exception err)
        {
            Logger.Error(err);
        }
    }

    public bool Equals(Game? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (GameLibrary != other.GameLibrary)
        {
            return false;
        }

        if (string.IsNullOrEmpty(ID) == false && string.Equals(ID, other.ID, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.IsNullOrEmpty(PlatformId) == false && string.Equals(PlatformId, other.PlatformId, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    public override bool Equals(object? obj) => obj is Game other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(GameLibrary, ID);

    protected bool ParentUpdateFromGame(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var didChange = false;

        if (Title != game.Title)
        {
            Title = game.Title;
            didChange = true;
        }

        if (InstallPath != game.InstallPath)
        {
            InstallPath = PathHelpers.NormalizePath(game.InstallPath);
            didChange = true;
        }

        if (CoverImage != game.CoverImage)
        {
            CoverImage = game.CoverImage;
            didChange = true;
        }

        if (HasSwappableItems != game.HasSwappableItems)
        {
            HasSwappableItems = game.HasSwappableItems;
            didChange = true;
        }

        if (CurrentDLSS != game.CurrentDLSS)
        {
            CurrentDLSS = game.CurrentDLSS;
            didChange = true;
        }

        if (DlssPreset != game.DlssPreset)
        {
            DlssPreset = game.DlssPreset;
            didChange = true;
        }

        if (DlssDPreset != game.DlssDPreset)
        {
            DlssDPreset = game.DlssDPreset;
            didChange = true;
        }

        if (CurrentDLSS_G != game.CurrentDLSS_G)
        {
            CurrentDLSS_G = game.CurrentDLSS_G;
            didChange = true;
        }

        if (CurrentDLSS_D != game.CurrentDLSS_D)
        {
            CurrentDLSS_D = game.CurrentDLSS_D;
            didChange = true;
        }

        if (CurrentFSR_31_DX12 != game.CurrentFSR_31_DX12)
        {
            CurrentFSR_31_DX12 = game.CurrentFSR_31_DX12;
            didChange = true;
        }

        if (CurrentFSR_31_VK != game.CurrentFSR_31_VK)
        {
            CurrentFSR_31_VK = game.CurrentFSR_31_VK;
            didChange = true;
        }

        if (CurrentXeSS != game.CurrentXeSS)
        {
            CurrentXeSS = game.CurrentXeSS;
            didChange = true;
        }

        if (CurrentXeSS_FG != game.CurrentXeSS_FG)
        {
            CurrentXeSS_FG = game.CurrentXeSS_FG;
            didChange = true;
        }

        if (CurrentXeSS_DX11 != game.CurrentXeSS_DX11)
        {
            CurrentXeSS_DX11 = game.CurrentXeSS_DX11;
            didChange = true;
        }

        if (CurrentXeLL != game.CurrentXeLL)
        {
            CurrentXeLL = game.CurrentXeLL;
            didChange = true;
        }

        if (string.Equals(TagsJson, game.TagsJson, StringComparison.Ordinal) == false)
        {
            TagsJson = game.TagsJson;
            didChange = true;
        }

        // We don't copy across the following properties as it is assume this object has the latest revisions:
        // - Notes
        // - IsFavourite

        return didChange;
    }

    public abstract bool UpdateFromGame(Game game);

    internal List<GameAsset> GetGameAssetsSnapshot()
    {
        lock (_assetsLock)
        {
            return GameAssets.ToList();
        }
    }

    internal void HydrateCachedAssets(IReadOnlyList<GameAsset>? cachedAssets)
    {
        if (HasSwappableItems == false)
        {
            lock (_assetsLock)
            {
                GameAssets.Clear();
            }

            NeedsProcessing = LastScanTimeUtc is null
                || LastScanTimeUtc < DateTime.UtcNow.Subtract(NegativeScanCacheLifetime);
            return;
        }

        lock (_assetsLock)
        {
            GameAssets.Clear();
            if (cachedAssets is { Count: > 0 })
            {
                GameAssets.AddRange(cachedAssets);
            }
        }

        UpdateCurrentDLLsFromGameAssets();
        NeedsProcessing = true;
    }

    void UpdateCurrentDLLsFromGameAssets()
    {
        GameAsset? currentDlss = null;
        GameAsset? currentDlssG = null;
        GameAsset? currentDlssD = null;
        GameAsset? currentFsr31Dx12 = null;
        GameAsset? currentFsr31Vk = null;
        GameAsset? currentXess = null;
        GameAsset? currentXessFg = null;
        GameAsset? currentXessDx11 = null;
        GameAsset? currentXell = null;

        int dlssCount = 0;
        int dlssGCount = 0;
        int dlssDCount = 0;
        int fsr31Dx12Count = 0;
        int fsr31VkCount = 0;
        int xessCount = 0;
        int xessFgCount = 0;
        int xessDx11Count = 0;
        int xellCount = 0;

        var assetsSnapshot = GetGameAssetsSnapshot();
        foreach (var gameAsset in assetsSnapshot)
        {
            switch (gameAsset.AssetType)
            {
                case GameAssetType.DLSS:
                    dlssCount++;
                    currentDlss = gameAsset;
                    break;
                case GameAssetType.DLSS_G:
                    dlssGCount++;
                    currentDlssG = gameAsset;
                    break;
                case GameAssetType.DLSS_D:
                    dlssDCount++;
                    currentDlssD = gameAsset;
                    break;
                case GameAssetType.FSR_31_DX12:
                    fsr31Dx12Count++;
                    currentFsr31Dx12 = gameAsset;
                    break;
                case GameAssetType.FSR_31_VK:
                    fsr31VkCount++;
                    currentFsr31Vk = gameAsset;
                    break;
                case GameAssetType.XeSS:
                    xessCount++;
                    currentXess = gameAsset;
                    break;
                case GameAssetType.XeSS_FG:
                    xessFgCount++;
                    currentXessFg = gameAsset;
                    break;
                case GameAssetType.XeSS_DX11:
                    xessDx11Count++;
                    currentXessDx11 = gameAsset;
                    break;
                case GameAssetType.XeLL:
                    xellCount++;
                    currentXell = gameAsset;
                    break;
            }
        }

        CurrentDLSS = currentDlss;
        CurrentDLSS_G = currentDlssG;
        CurrentDLSS_D = currentDlssD;
        CurrentFSR_31_DX12 = currentFsr31Dx12;
        CurrentFSR_31_VK = currentFsr31Vk;
        CurrentXeSS = currentXess;
        CurrentXeSS_FG = currentXessFg;
        CurrentXeSS_DX11 = currentXessDx11;
        CurrentXeLL = currentXell;

        MultipleDLSSFound = dlssCount > 1;
        MultipleDLSSGFound = dlssGCount > 1;
        MultipleDLSSDFound = dlssDCount > 1;
        MultipleFSR31DX12Found = fsr31Dx12Count > 1;
        MultipleFSR31VKFound = fsr31VkCount > 1;
        MultipleXeSSFound = xessCount > 1;
        MultipleXeSSFGFound = xessFgCount > 1;
        MultipleXeSSDX11Found = xessDx11Count > 1;
        MultipleXeLLFound = xellCount > 1;
        NotifyTriagePropertiesChanged();
    }

    public async Task LoadGameAssetsFromCacheAsync()
    {
        lock (_assetsLock)
        {
            GameAssets.Clear();
        }

        // A negative cache entry has no asset rows to hydrate. Recheck it only
        // when its normal cache lifetime expires.
        if (HasSwappableItems == false)
        {
            NeedsProcessing = LastScanTimeUtc is null
                || LastScanTimeUtc < DateTime.UtcNow.Subtract(NegativeScanCacheLifetime);
            return;
        }

        using (await Database.Instance.Mutex.LockAsync())
        {
            var gameAssets = await Database.Instance.Connection.Table<GameAsset>().Where(ga => ga.Id == ID).ToListAsync().ConfigureAwait(false);
            if (gameAssets?.Count > 0)
            {
                lock (_assetsLock)
                {
                    GameAssets.AddRange(gameAssets);
                }
            }
        }

        UpdateCurrentDLLsFromGameAssets();

        // Cached records are enough to render the library immediately. Validate
        // their paths and metadata in the background fast scan instead of making
        // cold filesystem reads part of application startup.
        NeedsProcessing = true;
    }

    public bool IsInIgnoredPath()
    {
        // If there are no ignored paths we can skip this altogether.
        if (Settings.Instance.IgnoredPaths.Length == 0)
        {
            return false;
        }

        // If installed path is empty we should consider it ignored.
        if (string.IsNullOrWhiteSpace(InstallPath))
        {
            return true;
        }

        foreach (var ignoredPath in Settings.Instance.IgnoredPaths)
        {
            // Because we make IgnoredPaths have a / on the end it will fail the below check.
            // In the cases where the path could be off by one we will do a manual check.
            if (ignoredPath.Length - 1 == InstallPath.Length)
            {
                var tempInstallPath = InstallPath + Path.DirectorySeparatorChar;
                if (tempInstallPath.Equals(ignoredPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (InstallPath.StartsWith(ignoredPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
