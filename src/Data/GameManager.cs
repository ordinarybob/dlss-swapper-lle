using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI.Collections;
using DlssSwapper.Shared;
using DLSS_Swapper.Data.BattleNet;
using DLSS_Swapper.Data.Xbox;
using DLSS_Swapper.Interfaces;
using DLSS_Swapper.Messages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Windows.System;

namespace DLSS_Swapper.Data;

internal partial class GameManager : ObservableObject
{
    public static GameManager Instance { get; private set; } = new GameManager();

    // The locked list and ID index serve workers; the observable collection is updated only on the UI thread.
    List<Game> _synchronisedAllGames = new List<Game>();
    readonly Dictionary<string, Game> _gamesById = new(StringComparer.Ordinal);
    ObservableCollection<Game> _allGames { get; } = new ObservableCollection<Game>();

    public CollectionViewSource GroupedGameCollectionViewSource { get; init; }
    public CollectionViewSource UngroupedGameCollectionViewSource { get; init; }

    [ObservableProperty]
    public partial bool ShowHiddenGames { get; set; } = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveAdvancedFilters))]
    public partial bool OnlyOutdatedGames { get; set; } = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveAdvancedFilters))]
    public partial bool OnlyModifiedGames { get; set; } = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveAdvancedFilters))]
    public partial GameTriageFamilyFilter ActiveFamilyFilter { get; set; } = GameTriageFamilyFilter.None;

    public HashSet<string> SelectedFilterTags { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveAdvancedFilters))]
    public partial bool FilterIncludeUntagged { get; set; } = false;

    public bool HasActiveAdvancedFilters =>
        OnlyOutdatedGames
        || OnlyModifiedGames
        || ActiveFamilyFilter != GameTriageFamilyFilter.None
        || SelectedFilterTags.Count > 0
        || FilterIncludeUntagged;

    object gameLock = new object();

    GameGroup allGamesGroup;
    GameGroup favouriteGamesGroup;

    public AdvancedCollectionView AllGamesView { get; init; }
    public AdvancedCollectionView FavouriteGamesView { get; init; }

    Dictionary<GameLibrary, GameGroup> libraryGameGroups = new Dictionary<GameLibrary, GameGroup>();
    Dictionary<GameLibrary, AdvancedCollectionView> libraryGamesView = new Dictionary<GameLibrary, AdvancedCollectionView>();

    readonly SemaphoreSlim _loadGate = new(1, 1);
    readonly List<Action> _pendingUiChanges = new();
    bool _batchUiChanges;
    long _libraryGeneration;
    long _activeCacheLoadGeneration;
    Dictionary<string, List<GameAsset>>? _cachedAssetsByGameId;

    static bool IsVisibleForSwappableFilter(Game game, bool hideNonDLSSGames)
    {
        return hideNonDLSSGames == false
            || game.HasSwappableItems;
    }

    bool MatchesAdvancedFilters(Game game)
    {
        if (OnlyOutdatedGames && game.HasOutdatedAssets == false)
        {
            return false;
        }

        if (OnlyModifiedGames && game.HasBackupAssets == false)
        {
            return false;
        }

        if (ActiveFamilyFilter != GameTriageFamilyFilter.None
            && game.MatchesFamilyFilter(ActiveFamilyFilter) == false)
        {
            return false;
        }

        if (GameTagRules.MatchesFilter(game.Tags, SelectedFilterTags, FilterIncludeUntagged) == false)
        {
            return false;
        }

        return true;
    }

    public IReadOnlyList<string> GetAllDistinctTags()
    {
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (gameLock)
        {
            foreach (var game in _synchronisedAllGames)
            {
                foreach (var tag in game.Tags)
                {
                    distinct.Add(tag);
                }
            }
        }

        var sorted = distinct.ToList();
        sorted.Sort(StringComparer.OrdinalIgnoreCase);
        return sorted;
    }

    public void ClearAdvancedFilters()
    {
        OnlyOutdatedGames = false;
        OnlyModifiedGames = false;
        ActiveFamilyFilter = GameTriageFamilyFilter.None;
        SelectedFilterTags.Clear();
        FilterIncludeUntagged = false;
        RefreshFilters();
    }

    public void RefreshFilters()
    {
        OnPropertyChanged(nameof(HasActiveAdvancedFilters));
        foreach (var gameView in GetSortableViews())
        {
            gameView.RefreshFilter();
        }
    }

    public void RefreshAfterTagChange()
    {
        RefreshFilters();
        if (Settings.Instance.GameSortMode == GameSortMode.TagAscending)
        {
            ApplySort(GameSortMode.TagAscending);
        }
    }

    Predicate<object> GetPredicateForAllGames(bool hideNonDLSSGames, string? filterText = null)
    {
        return (obj) =>
        {
            var game = (Game)obj;

            if (ShowHiddenGames == false && game.IsHidden == true)
            {
                return false;
            }

            bool matchesText = string.IsNullOrEmpty(filterText) || game.Title.Contains(filterText, StringComparison.OrdinalIgnoreCase);
            return IsVisibleForSwappableFilter(game, hideNonDLSSGames)
                && matchesText
                && MatchesAdvancedFilters(game);
        };
    }

    Predicate<object> GetPredicateForFavouriteGames(bool hideNonDLSSGames, string? filterText = null)
    {
        return (obj) =>
        {
            var game = (Game)obj;

            if (ShowHiddenGames == false && game.IsHidden == true)
            {
                return false;
            }

            bool matchesText = string.IsNullOrEmpty(filterText) || game.Title.Contains(filterText, StringComparison.OrdinalIgnoreCase);
            return game.IsFavourite
                && IsVisibleForSwappableFilter(game, hideNonDLSSGames)
                && matchesText
                && MatchesAdvancedFilters(game);
        };
    }

    Predicate<object> GetPredicateForLibraryGames(GameLibrary library, bool hideNonDLSSGames, string? filterText = null)
    {
        return (obj) =>
        {
            var game = (Game)obj;

            if (ShowHiddenGames == false && game.IsHidden == true)
            {
                return false;
            }

            bool matchesText = string.IsNullOrEmpty(filterText) || game.Title.Contains(filterText, StringComparison.OrdinalIgnoreCase);
            return game.GameLibrary == library
                && IsVisibleForSwappableFilter(game, hideNonDLSSGames)
                && matchesText
                && MatchesAdvancedFilters(game);
        };
    }

    private GameManager()
    {
        FavouriteGamesView = new AdvancedCollectionView(_allGames, true);
        FavouriteGamesView.Filter = GetPredicateForFavouriteGames(Settings.Instance.HideNonDLSSGames);
        FavouriteGamesView.ObserveFilterProperty(nameof(ShowHiddenGames));
        FavouriteGamesView.ObserveFilterProperty(nameof(Game.IsFavourite));
        FavouriteGamesView.ObserveFilterProperty(nameof(Game.HasSwappableItems));
        FavouriteGamesView.ObserveFilterProperty(nameof(Game.IsEligibilityPending));
        FavouriteGamesView.ObserveFilterProperty(nameof(Game.IsHidden));
        FavouriteGamesView.ObserveFilterProperty(nameof(Game.TagsJson));
        FavouriteGamesView.ObserveFilterProperty(nameof(Game.HasBackupAssets));
        FavouriteGamesView.ObserveFilterProperty(nameof(Game.HasOutdatedAssets));

        AllGamesView = new AdvancedCollectionView(_allGames, true);
        AllGamesView.Filter = GetPredicateForAllGames(Settings.Instance.HideNonDLSSGames);
        AllGamesView.ObserveFilterProperty(nameof(ShowHiddenGames));
        AllGamesView.ObserveFilterProperty(nameof(Game.HasSwappableItems));
        AllGamesView.ObserveFilterProperty(nameof(Game.IsEligibilityPending));
        AllGamesView.ObserveFilterProperty(nameof(Game.IsHidden));
        AllGamesView.ObserveFilterProperty(nameof(Game.TagsJson));
        AllGamesView.ObserveFilterProperty(nameof(Game.HasBackupAssets));
        AllGamesView.ObserveFilterProperty(nameof(Game.HasOutdatedAssets));

        allGamesGroup = new GameGroup(string.Empty, null, AllGamesView);
        favouriteGamesGroup = new GameGroup("Favourites", null, FavouriteGamesView);

        var groupedList = new ObservableCollection<GameGroup>()
        {
            favouriteGamesGroup,
        };

        var ungroupedList = new List<GameGroup>()
        {
            favouriteGamesGroup,
            allGamesGroup,
        };

        foreach (var gameLibraryEnum in GetGameLibraries(false))
        {
            var gameLibrary = IGameLibrary.GetGameLibrary(gameLibraryEnum);

            var gameView = new AdvancedCollectionView(_allGames, true);
            gameView.Filter = GetPredicateForLibraryGames(gameLibraryEnum, Settings.Instance.HideNonDLSSGames);
            gameView.ObserveFilterProperty(nameof(Game.HasSwappableItems));
            gameView.ObserveFilterProperty(nameof(Game.IsEligibilityPending));
            gameView.ObserveFilterProperty(nameof(ShowHiddenGames));
            gameView.ObserveFilterProperty(nameof(Game.IsHidden));
            gameView.ObserveFilterProperty(nameof(Game.TagsJson));
            gameView.ObserveFilterProperty(nameof(Game.HasBackupAssets));
            gameView.ObserveFilterProperty(nameof(Game.HasOutdatedAssets));

            libraryGamesView[gameLibraryEnum] = gameView;

            var gameGroup = new GameGroup(gameLibrary.Name, gameLibrary.GameLibrary, gameView);
            groupedList.Add(gameGroup);
            libraryGameGroups[gameLibraryEnum] = gameGroup;
        }

        ApplySort(Settings.Instance.GameSortMode);

        GroupedGameCollectionViewSource = new CollectionViewSource()
        {
            IsSourceGrouped = true,
            Source = groupedList,
            ItemsPath = new PropertyPath("Games"),
        };

        UngroupedGameCollectionViewSource = new CollectionViewSource()
        {
            IsSourceGrouped = true,
            Source = ungroupedList,
            ItemsPath = new PropertyPath("Games"),
        };

        WeakReferenceMessenger.Default.Register<GameLibrariesOrderChangedMessage>(this, (sender, message) =>
        {
            var groupedGameLibraryList = groupedList.ToList();

            groupedList.Clear();

            groupedList.Add(groupedGameLibraryList[0]);
            groupedGameLibraryList.RemoveAt(0);

            // Add each of the items in the order that is from settings.
            foreach (var gameLibrarySetting in Settings.Instance.GameLibrarySettings)
            {
                var groupedItem = groupedGameLibraryList.Single(x => x.GameLibrary == gameLibrarySetting.GameLibrary);
                groupedList.Add(groupedItem);
                groupedGameLibraryList.Remove(groupedItem);
            }

            if (groupedGameLibraryList.Count > 0)
            {
                Logger.Error($"Somehow extra grouped items were left over. {string.Join(", ", groupedGameLibraryList)}");
            }
        });

    }

    public void SetGridDensityHeaderWidth(double width)
    {
        if (double.IsFinite(width) == false || width <= 0)
        {
            return;
        }

        allGamesGroup.GridDensityHeaderWidth = width;
        favouriteGamesGroup.GridDensityHeaderWidth = width;
        foreach (var gameGroup in libraryGameGroups.Values)
        {
            gameGroup.GridDensityHeaderWidth = width;
        }
    }

    IEnumerable<AdvancedCollectionView> GetSortableViews()
    {
        yield return FavouriteGamesView;
        yield return AllGamesView;

        foreach (var gameView in libraryGamesView.Values)
        {
            yield return gameView;
        }
    }

    public void ApplySort(GameSortMode sortMode)
    {
        if (Enum.IsDefined(sortMode) == false)
        {
            sortMode = GameSortMode.NameAscending;
        }

        foreach (var gameView in GetSortableViews())
        {
            using (gameView.DeferRefresh())
            {
                gameView.SortDescriptions.Clear();

                if (sortMode == GameSortMode.NameAscending)
                {
                    gameView.SortDescriptions.Add(new SortDescription(nameof(Game.Title), SortDirection.Ascending));
                    continue;
                }

                if (sortMode == GameSortMode.TagAscending)
                {
                    gameView.SortDescriptions.Add(new SortDescription(nameof(Game.HasTagsForSort), SortDirection.Descending));
                    gameView.SortDescriptions.Add(new SortDescription(nameof(Game.TagSortKey), SortDirection.Ascending));
                    gameView.SortDescriptions.Add(new SortDescription(nameof(Game.Title), SortDirection.Ascending));
                    continue;
                }

                gameView.SortDescriptions.Add(new SortDescription(nameof(Game.HasCurrentDLSSForSort), SortDirection.Descending));
                gameView.SortDescriptions.Add(new SortDescription(
                    nameof(Game.CurrentDLSSVersionSortKey),
                    sortMode == GameSortMode.DlssNewestFirst ? SortDirection.Descending : SortDirection.Ascending));
                gameView.SortDescriptions.Add(new SortDescription(nameof(Game.Title), SortDirection.Ascending));
            }
        }
    }

    public async Task LoadGamesFromCacheAsync()
    {
        var loadStopwatch = Stopwatch.StartNew();
        await _loadGate.WaitAsync().ConfigureAwait(false);
        var loadGeneration = Volatile.Read(ref _libraryGeneration);
        Volatile.Write(ref _activeCacheLoadGeneration, loadGeneration);
        BeginUiBatch();
        try
        {
            try
            {
                List<GameAsset> allAssets;
                using (await Database.Instance.Mutex.LockAsync().ConfigureAwait(false))
                {
                    allAssets = await Database.Instance.Connection.Table<GameAsset>().ToListAsync().ConfigureAwait(false);
                }

                _cachedAssetsByGameId = allAssets
                    .GroupBy(static asset => asset.Id, StringComparer.Ordinal)
                    .ToDictionary(static group => group.Key, static group => group.ToList(), StringComparer.Ordinal);
            }
            catch (Exception err)
            {
                _cachedAssetsByGameId = null;
                Logger.Error(err, "Unable to preload cached game assets; falling back to per-game cache reads.");
            }

            foreach (var gameLibraryEnum in GameManager.Instance.GetGameLibraries(true))
            {
                if (Volatile.Read(ref _libraryGeneration) != loadGeneration)
                {
                    break;
                }

                var gameLibrary = IGameLibrary.GetGameLibrary(gameLibraryEnum);
                if (gameLibrary.IsEnabled)
                {
                    await gameLibrary.LoadGamesFromCacheAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _cachedAssetsByGameId = null;
            await EndUiBatchAsync().ConfigureAwait(false);
            _loadGate.Release();
            Logger.Info(
                $"Loaded {GetSynchronisedGamesListCopy().Count:N0} cached game(s) " +
                $"in {loadStopwatch.Elapsed.TotalSeconds:N2} seconds without filesystem validation.");
        }
    }

    internal async Task AddCachedGamesAsync<TGame>(IEnumerable<TGame> games)
        where TGame : Game
    {
        var cachedAssetsByGameId = _cachedAssetsByGameId;
        var loadGeneration = Volatile.Read(ref _activeCacheLoadGeneration);
        foreach (var game in games)
        {
            if (cachedAssetsByGameId is not null && Volatile.Read(ref _libraryGeneration) != loadGeneration)
            {
                return;
            }

            if (game.IsInIgnoredPath())
            {
                continue;
            }

            if (cachedAssetsByGameId is not null)
            {
                game.HydrateCachedAssets(cachedAssetsByGameId.GetValueOrDefault(game.ID));
            }
            else
            {
                await game.LoadGameAssetsFromCacheAsync().ConfigureAwait(false);
            }

            AddGame(game);
        }
    }

    public async Task LoadGamesAsync(
        bool forceNeedsProcessing = false,
        bool exhaustiveScan = false,
        Func<Task>? candidateLibraryReady = null)
    {
        var loadStopwatch = Stopwatch.StartNew();
        Logger.Info("Game library discovery started.");
        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var loadGeneration = Volatile.Read(ref _libraryGeneration);
            BeginUiBatch();
            GameDatabaseWriteBatch.Instance.Begin();
            // Dispose the scan session before the finally block releases the
            // load gate. Batch creation failures must release that gate too.
            using var gameAssetPathIndex = GameAssetPathIndex.BeginBatch(exhaustiveScan);
            var tasks = new List<Task<List<Game>>>();
            foreach (var gameLibraryEnum in GameManager.Instance.GetGameLibraries(true))
            {
                var gameLibrary = IGameLibrary.GetGameLibrary(gameLibraryEnum);
                if (gameLibrary.IsEnabled)
                {
                    tasks.Add(Task.Run(() => gameLibrary.ListGamesAsync(forceNeedsProcessing)));
                }
            }

            // Add games to the game library when each library task completes.
            while (tasks.Count > 0)
            {
                var completedTask = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(completedTask);

                var libraryGames = await completedTask.ConfigureAwait(false);
                if (Volatile.Read(ref _libraryGeneration) != loadGeneration)
                {
                    continue;
                }

                foreach (var game in libraryGames)
                {
                    if (Volatile.Read(ref _libraryGeneration) != loadGeneration)
                    {
                        break;
                    }

                    AddGame(game);
                }
            }

            Logger.Info($"Game library discovery registered all scan work in {loadStopwatch.Elapsed.TotalSeconds:N2} seconds.");
            var assetScanTask = gameAssetPathIndex.CompleteAsync();
            await FlushPendingUiChangesAsync().ConfigureAwait(false);
            try
            {
                await gameAssetPathIndex.WhenCandidateLibraryReadyAsync().ConfigureAwait(false);
                await FlushPendingUiChangesAsync().ConfigureAwait(false);
                await App.CurrentApp.RunOnUIThreadAsync(async () =>
                {
                    if (candidateLibraryReady is not null)
                    {
                        await candidateLibraryReady().ConfigureAwait(true);
                    }
                    await Task.Yield();
                }).ConfigureAwait(false);
            }
            finally
            {
                gameAssetPathIndex.ReleaseExhaustiveScan();
            }
            await assetScanTask.ConfigureAwait(false);
            await GameScanQueue.Instance.WhenIdleAsync().ConfigureAwait(false);
            Logger.Info($"Game library discovery and processing completed in {loadStopwatch.Elapsed.TotalSeconds:N2} seconds.");
        }
        finally
        {
            try
            {
                await GameDatabaseWriteBatch.Instance.EndAndFlushAsync().ConfigureAwait(false);
            }
            finally
            {
                await EndUiBatchAsync().ConfigureAwait(false);
                _loadGate.Release();
            }
        }
    }

    public ICollectionView GetGameCollection(string? filterText = null)
    {
        using (FavouriteGamesView.DeferRefresh())
        {
            FavouriteGamesView.Filter = GetPredicateForFavouriteGames(Settings.Instance.HideNonDLSSGames, filterText);
        }

        using (AllGamesView.DeferRefresh())
        {
            AllGamesView.Filter = GetPredicateForAllGames(Settings.Instance.HideNonDLSSGames, filterText);
        }

        if (Settings.Instance.GroupGameLibrariesTogether)
        {
            // Only refresh libraries when we are going to the grouped view.
            foreach (var keyValuePair in libraryGamesView)
            {
                using (keyValuePair.Value.DeferRefresh())
                {
                    keyValuePair.Value.Filter = GetPredicateForLibraryGames(keyValuePair.Key, Settings.Instance.HideNonDLSSGames, filterText);
                }
            }

            return GroupedGameCollectionViewSource.View;
        }
        else
        {
            return UngroupedGameCollectionViewSource.View;
        }
    }

    public List<Game> GetSynchronisedGamesListCopy()
    {
        lock (gameLock)
        {
            var list = new List<Game>(_synchronisedAllGames);
            return list;
        }
    }

    public Game AddGame(Game game, bool scrollIntoView = false)
    {
        lock (gameLock)
        {
            var generation = Volatile.Read(ref _libraryGeneration);
            if (_gamesById.TryGetValue(game.ID, out var oldGame))
            {
                void UpdateExistingGame()
                {
                    if (Volatile.Read(ref _libraryGeneration) != generation)
                    {
                        return;
                    }

                    oldGame.UpdateFromGame(game);
                }

                if (_batchUiChanges)
                {
                    _pendingUiChanges.Add(UpdateExistingGame);
                }
                else
                {
                    App.CurrentApp.RunOnUIThread(UpdateExistingGame);
                }

                Debug.WriteLine($"Reusing old game: {game.Title}");
                return oldGame;
            }
            else
            {
                Debug.WriteLine($"Adding new game: {game.Title}");

                _synchronisedAllGames.Add(game);
                _gamesById[game.ID] = game;

                // Attach an existing local cover before the card enters the UI.
                // Artwork loading is independent of detected DLL families.
                if (game.PrimeCachedCoverImage() == false)
                {
                    GameCoverHydrationQueue.Instance.Enqueue(game);
                }

                void AddNewGame()
                {
                    if (Volatile.Read(ref _libraryGeneration) != generation)
                    {
                        return;
                    }

                    _allGames.Add(game);

                    if (scrollIntoView)
                    {
                        App.CurrentApp.MainWindow.GameGridPage?.ScrollToGame(game);
                    }
                }

                if (_batchUiChanges)
                {
                    _pendingUiChanges.Add(AddNewGame);
                }
                else
                {
                    App.CurrentApp.RunOnUIThread(AddNewGame);
                }

                return game;
            }
        }
    }

    internal bool ContainsGame(Game game)
    {
        lock (gameLock)
        {
            return _gamesById.ContainsKey(game.ID);
        }
    }

    void BeginUiBatch()
    {
        lock (gameLock)
        {
            _batchUiChanges = true;
        }
    }

    async Task EndUiBatchAsync()
    {
        while (true)
        {
            await FlushPendingUiChangesAsync().ConfigureAwait(false);
            lock (gameLock)
            {
                if (_pendingUiChanges.Count == 0)
                {
                    _batchUiChanges = false;
                    return;
                }
            }
        }
    }

    async Task FlushPendingUiChangesAsync()
    {
        while (true)
        {
            List<Action> changes;
            lock (gameLock)
            {
                if (_pendingUiChanges.Count == 0)
                {
                    return;
                }

                var batchSize = Math.Min(Settings.Instance.UiCollectionBatchSize, _pendingUiChanges.Count);
                changes = _pendingUiChanges.GetRange(0, batchSize);
                _pendingUiChanges.RemoveRange(0, batchSize);
            }

            var nextChange = 0;
            while (nextChange < changes.Count)
            {
                await App.CurrentApp.RunOnUIThreadAsync(() =>
                {
                    var stopwatch = Stopwatch.StartNew();
                    do
                    {
                        changes[nextChange++]();
                    }
                    while (nextChange < changes.Count && stopwatch.ElapsedMilliseconds < 8);

                    return Task.CompletedTask;
                }).ConfigureAwait(false);

                await Task.Yield();
            }
        }
    }

    public void RemoveGame(Game game)
    {
        lock (gameLock)
        {
            if (_gamesById.Remove(game.ID, out var existing))
            {
                _synchronisedAllGames.Remove(existing);
            }
            else
            {
                _synchronisedAllGames.Remove(game);
            }

            App.CurrentApp.RunOnUIThread(() =>
            {
                _allGames.Remove(game);
            });
        }
    }

    public void RemoveAllGames()
    {
        // Avoid deadlocking when called on the UI thread while a load holds _loadGate.
        var gateAcquired = _loadGate.Wait(0);
        try
        {
            lock (gameLock)
            {
                Interlocked.Increment(ref _libraryGeneration);
                _synchronisedAllGames.Clear();
                _gamesById.Clear();
                _pendingUiChanges.Clear();

                App.CurrentApp.RunOnUIThread(() =>
                {
                    _allGames.Clear();
                });
            }
        }
        finally
        {
            if (gateAcquired)
            {
                _loadGate.Release();
            }
        }
    }

    public TGame? GetGame<TGame>(string platformId) where TGame : Game
    {
        lock (gameLock)
        {
            foreach (var game in _synchronisedAllGames)
            {
                if (game is TGame platformGame)
                {
                    if (game.PlatformId == platformId)
                    {
                        return platformGame;
                    }
                }
            }
        }

        return null;
    }

    public List<TGame> GetGames<TGame>() where TGame : Game
    {
        lock (gameLock)
        {
            var games = new List<TGame>();
            foreach (var game in _synchronisedAllGames)
            {
                if (game is TGame tGame)
                {
                    games.Add(tGame);
                }
            }
            return games;
        }
    }

    public bool CheckIfGameIsAdded(string installPath)
    {
        lock (gameLock)
        {
            foreach (var game in _synchronisedAllGames)
            {
                if (game.InstallPath?.Equals(installPath, StringComparison.OrdinalIgnoreCase) == true)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public GameLibrarySettings? GetGameLibrarySettings(GameLibrary gameLibrary)
    {
        return Settings.Instance.GameLibrarySettings.FirstOrDefault(x => x.GameLibrary == gameLibrary);
    }

    public List<GameLibrary> GetGameLibraries(bool onlyEnabled)
    {
        var gameLibrariesToReturn = new List<GameLibrary>();

        foreach (var gameLibrarySetting in Settings.Instance.GameLibrarySettings)
        {
            if (gameLibrarySetting.IsEnabled == false && onlyEnabled == true)
            {
                continue;
            }

            gameLibrariesToReturn.Add(gameLibrarySetting.GameLibrary);
        }

        return gameLibrariesToReturn;

    }

    public bool CanLaunchGame(Game game)
    {
        if (game is DLSS_Swapper.Data.ManuallyAdded.ManuallyAddedGame manual)
        {
            var executable = manual.LaunchExecutable?.Trim();
            return !string.IsNullOrWhiteSpace(executable)
                && Path.IsPathFullyQualified(executable)
                && !executable.StartsWith(@"\\", StringComparison.Ordinal)
                && !(Uri.TryCreate(executable, UriKind.Absolute, out var executableUri) && executableUri.IsUnc)
                && !DLSS_Swapper.Data.ManuallyAdded.ManualLaunchManifest.IsExcluded(executable, game.InstallPath)
                && executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && File.Exists(executable);
        }
        // Xbox App games are only valid if ApplicationId is loaded.
        if (game.GameLibrary == GameLibrary.XboxApp)
        {
            if (game is XboxGame xboxGame && string.IsNullOrWhiteSpace(xboxGame.ApplicationId) == false)
            {
                return true;
            }
        }

        // We can only launch Battle.net games if Battle.net client is installed
        if (game.GameLibrary == GameLibrary.BattleNet)
        {
            if (game is BattleNetGame battleNetGame)
            {
                if (string.IsNullOrWhiteSpace(battleNetGame.LauncherId) == false)
                {
                    return true;
                }
            }
        }

        return game.GameLibrary switch
        {
            GameLibrary.Steam => true,
            GameLibrary.EpicGamesStore => true,
            GameLibrary.EAApp => true,
            _ => false,
        };
    }

    public async Task LaunchGameAsync(Game game)
    {
        if (CanLaunchGame(game) == false)
        {
            Logger.Error($"Cannot launch game {game.Title} from {game.GameLibrary}");
            return;
        }

        if (game is DLSS_Swapper.Data.ManuallyAdded.ManuallyAddedGame manual)
        {
            var manifest = DLSS_Swapper.Data.ManuallyAdded.ManualLaunchManifest.Validate(
                manual.LaunchExecutable!, manual.LaunchArguments ?? "", manual.LaunchWorkingDirectory ?? "", game.InstallPath);
            var startInfo = new ProcessStartInfo(manifest.Executable)
            {
                UseShellExecute = true,
                Arguments = manifest.Arguments,
                WorkingDirectory = manifest.WorkingDirectory,
            };
            using var process = Process.Start(startInfo);
        }
        else if (game.GameLibrary == GameLibrary.Steam)
        {
            var platformId = Uri.EscapeDataString(game.PlatformId);
            await Launcher.LaunchUriAsync(new Uri($"steam://rungameid/{platformId}"));
        }
        else if (game.GameLibrary == GameLibrary.EpicGamesStore)
        {
            var installPathString = Uri.EscapeDataString(game.InstallPath);
            await Launcher.LaunchUriAsync(new Uri($"com.epicgames.launcher://apps/{installPathString}?action=launch&silent=true"));
        }
        else if (game.GameLibrary == GameLibrary.EAApp)
        {
            var platformId = Uri.EscapeDataString(game.PlatformId);
            await Launcher.LaunchUriAsync(new Uri($"origin2://game/launch?offerIds={platformId}"));
        }
        else if (game.GameLibrary == GameLibrary.XboxApp)
        {
            if (game is XboxGame xboxGame)
            {
                var launchCode = $"shell:appsFolder\\{xboxGame.PlatformId}!{xboxGame.ApplicationId}";
                var startInfo = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                startInfo.ArgumentList.Add(launchCode);
                using var process = Process.Start(startInfo);
            }
        }
        else if (game.GameLibrary == GameLibrary.BattleNet)
        {
            if (game is BattleNetGame battleNetGame && File.Exists(BattleNetLibrary.Instance.ClientPath))
            {
                var startInfo = new ProcessStartInfo(BattleNetLibrary.Instance.ClientPath) { UseShellExecute = true };
                startInfo.ArgumentList.Add($"--exec=launch {battleNetGame.LauncherId}");
                using var process = Process.Start(startInfo);
            }
        }
    }
}
