using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DLSS_Swapper.Helpers;
using DLSS_Swapper.Interfaces;

namespace DLSS_Swapper.Data.EpicGamesStore;

internal class EpicGamesStoreLibrary : IGameLibrary
{
    public GameLibrary GameLibrary => GameLibrary.EpicGamesStore;
    public string Name => "Epic Games Store";

    public Type GameType => typeof(EpicGamesStoreGame);

    static EpicGamesStoreLibrary? instance;
    public static EpicGamesStoreLibrary Instance => instance ??= new EpicGamesStoreLibrary();

    GameLibrarySettings? _gameLibrarySettings;
    public GameLibrarySettings? GameLibrarySettings => _gameLibrarySettings ??= GameManager.Instance.GetGameLibrarySettings(GameLibrary);

    private EpicGamesStoreLibrary()
    {

    }

    public bool IsInstalled()
    {
        return string.IsNullOrEmpty(GetLegacyEpicRootDirectory()) == false
            || string.IsNullOrEmpty(GetNewLauncherRootDirectory()) == false;
    }

    public async Task<List<Game>> ListGamesAsync(bool forceNeedsProcessing = false)
    {
        var games = new List<Game>();
        var seenPlatformIds = new HashSet<string>(StringComparer.Ordinal);
        var cachedGames = GameManager.Instance.GetGames<EpicGamesStoreGame>();

        // Scan the new EGLv2 launcher first so local cached cover artwork is preferred when both exist.
        var newLauncherGames = await ListNewLauncherGamesAsync(forceNeedsProcessing, seenPlatformIds).ConfigureAwait(false);
        foreach (var game in newLauncherGames)
        {
            if (seenPlatformIds.Add(game.PlatformId))
            {
                games.Add(game);
            }
        }

        var legacyLauncherGames = await ListLegacyLauncherGamesAsync(forceNeedsProcessing, seenPlatformIds).ConfigureAwait(false);
        foreach (var game in legacyLauncherGames)
        {
            if (seenPlatformIds.Add(game.PlatformId))
            {
                games.Add(game);
            }
        }

        // Delete games that are no longer loaded, they are likely uninstalled
        foreach (var cachedGame in cachedGames)
        {
            if (games.Contains(cachedGame) == false)
            {
                await cachedGame.DeleteAsync();
            }
        }

        return games;
    }

    async Task<List<Game>> ListLegacyLauncherGamesAsync(bool forceNeedsProcessing, HashSet<string> seenPlatformIds)
    {
        var games = new List<Game>();
        var epicRootDirectory = GetLegacyEpicRootDirectory();

        // EGS can be installed and pass this check even if there are no games installed.
        if (string.IsNullOrWhiteSpace(epicRootDirectory) || Directory.Exists(epicRootDirectory) == false)
        {
            return games;
        }

        var manifestsDirectory = Path.Combine(epicRootDirectory, "EpicGamesLauncher", "Data", "Manifests");
        if (Directory.Exists(manifestsDirectory) == false)
        {
            return games;
        }

        var cacheItemsDictionary = new Dictionary<string, CacheItem>(StringComparer.Ordinal);
        var catalogCacheFile = Path.Combine(epicRootDirectory, "EpicGamesLauncher", "Data", "Catalog", "catcache.bin");
        if (File.Exists(catalogCacheFile))
        {
            try
            {
                var cacheItemsArray = Array.Empty<CacheItem>();
                using (var fileStream = File.OpenRead(catalogCacheFile))
                {
                    using (var memoryStream = new MemoryStream((int)fileStream.Length))
                    {
                        await fileStream.CopyToAsync(memoryStream).ConfigureAwait(false);
                        var catalogCacheBase64 = Encoding.UTF8.GetString(memoryStream.ToArray());
                        var catalogCacheJson = Convert.FromBase64String(catalogCacheBase64);
                        cacheItemsArray = JsonSerializer.Deserialize(catalogCacheJson, SourceGenerationContext.Default.CacheItemArray);
                    }
                }

                if (cacheItemsArray?.Length > 0)
                {
                    foreach (var cacheItem in cacheItemsArray)
                    {
                        if (string.IsNullOrWhiteSpace(cacheItem.Id) == false)
                        {
                            cacheItemsDictionary[cacheItem.Id] = cacheItem;
                        }
                    }
                }
            }
            catch (Exception err)
            {
                Logger.Error(err, "Could not load legacy Epic Games Store catalog cache.");
            }
        }

        var foundManifestFiles = Directory.GetFiles(manifestsDirectory, "*.item");
        foreach (var manifestFile in foundManifestFiles)
        {
            try
            {
                var manifestJsonData = await File.ReadAllTextAsync(manifestFile).ConfigureAwait(false);
                var manifest = JsonSerializer.Deserialize(manifestJsonData, SourceGenerationContext.Default.ManifestFile);

                if (manifest?.AppCategories.Contains("games") != true)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(manifest.CatalogItemId) || seenPlatformIds.Contains(manifest.CatalogItemId))
                {
                    continue;
                }

                cacheItemsDictionary.TryGetValue(manifest.CatalogItemId, out var cacheItem);
                var (remoteHeaderUrl, _) = ResolveCoverImages(cacheItem, null);

                var cachedGame = GameManager.Instance.GetGame<EpicGamesStoreGame>(manifest.CatalogItemId);
                var activeGame = cachedGame ?? new EpicGamesStoreGame(manifest.CatalogItemId);
                // Cached games may already be bound to the visible game list.
                await App.CurrentApp.RunOnUIThreadAsync(() =>
                {
                    activeGame.RemoteHeaderImage = remoteHeaderUrl;
                    activeGame.Title = manifest.DisplayName; // TODO: Will this be a problem if the game is already loaded
                    activeGame.InstallPath = PathHelpers.NormalizePath(manifest.InstallLocation);
                    return Task.CompletedTask;
                }).ConfigureAwait(false);

                if (activeGame.IsInIgnoredPath())
                {
                    continue;
                }

                if (Directory.Exists(activeGame.InstallPath) == false)
                {
                    Logger.Warning($"{Name} library could not load game {activeGame.Title} ({activeGame.PlatformId}) because install path does not exist: {activeGame.InstallPath}");
                    continue;
                }

                await activeGame.SaveToDatabaseAsync();

                // If the game is not from cache, force processing
                if (cachedGame is null)
                {
                    activeGame.NeedsProcessing = true;
                }

                if (activeGame.NeedsProcessing == true || forceNeedsProcessing == true)
                {
                    activeGame.ProcessGame(forceNeedsProcessing: forceNeedsProcessing);
                }

                games.Add(activeGame);
            }
            catch (Exception err)
            {
                Logger.Error(err);
            }
        }

        return games;
    }

    async Task<List<Game>> ListNewLauncherGamesAsync(bool forceNeedsProcessing, HashSet<string> seenPlatformIds)
    {
        var games = new List<Game>();
        var newLauncherRoot = GetNewLauncherRootDirectory();
        if (string.IsNullOrWhiteSpace(newLauncherRoot) || Directory.Exists(newLauncherRoot) == false)
        {
            return games;
        }

        var installationsPath = Path.Combine(newLauncherRoot, "installations.jsonl");
        if (File.Exists(installationsPath) == false)
        {
            return games;
        }

        // Append-only JSONL: keep the last entry per installationId (including incomplete records that supersede earlier ones).
        var installationsById = new Dictionary<string, InstallationEntry>(StringComparer.Ordinal);
        try
        {
            using var reader = new StreamReader(installationsPath, Encoding.UTF8);
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var entry = JsonSerializer.Deserialize(line, SourceGenerationContext.Default.InstallationEntry);
                    if (entry is not null && string.IsNullOrWhiteSpace(entry.InstallationId) == false)
                    {
                        installationsById[entry.InstallationId] = entry;
                    }
                }
                catch (Exception err)
                {
                    Logger.Warning($"Could not parse Epic Games Store v2 installation line: {err.Message}");
                }
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, $"Could not read Epic Games Store v2 installations file: {installationsPath}");
            return games;
        }

        if (installationsById.Count == 0)
        {
            return games;
        }

        var catalogCacheItems = new Dictionary<string, CacheItem>(StringComparer.Ordinal);
        var catalogCachePath = Path.Combine(newLauncherRoot, "cache", "prod", "catalog-cache.json");
        if (File.Exists(catalogCachePath))
        {
            try
            {
                var catalogJson = await File.ReadAllTextAsync(catalogCachePath, Encoding.UTF8).ConfigureAwait(false);
                var catalogCache = JsonSerializer.Deserialize(catalogJson, SourceGenerationContext.Default.LauncherCatalogCache);
                if (catalogCache?.Items is not null)
                {
                    foreach (var (key, entry) in catalogCache.Items)
                    {
                        if (entry?.Item is null)
                        {
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(key) == false)
                        {
                            catalogCacheItems[key] = entry.Item;
                        }

                        if (string.IsNullOrWhiteSpace(entry.Item.Id) == false)
                        {
                            catalogCacheItems[entry.Item.Id] = entry.Item;
                        }
                    }
                }
            }
            catch (Exception err)
            {
                Logger.Error(err, $"Could not load Epic Games Store v2 catalog cache: {catalogCachePath}");
            }
        }

        var imagesDirectory = Path.Combine(newLauncherRoot, "images");
        foreach (var installation in installationsById.Values)
        {
            if (installation.Complete == false
                || string.IsNullOrWhiteSpace(installation.ParentInstallationId) == false
                || string.IsNullOrWhiteSpace(installation.Dir)
                || string.IsNullOrWhiteSpace(installation.ItemId))
            {
                continue;
            }

            if (seenPlatformIds.Contains(installation.ItemId))
            {
                continue;
            }

            try
            {
                CacheItem? cacheItem = null;
                if (catalogCacheItems.TryGetValue(installation.ItemId, out var byItemId))
                {
                    cacheItem = byItemId;
                }
                else if (string.IsNullOrWhiteSpace(installation.Namespace) == false
                    && catalogCacheItems.TryGetValue($"{installation.Namespace}:{installation.ItemId}", out var byNamespacedId))
                {
                    cacheItem = byNamespacedId;
                }

                if (cacheItem is not null
                    && cacheItem.Categories.Length > 0
                    && cacheItem.Categories.Any(category => string.Equals(category.Path, "games", StringComparison.OrdinalIgnoreCase)) == false)
                {
                    continue;
                }

                var installPath = PathHelpers.NormalizePath(installation.Dir);
                var title = cacheItem is not null && string.IsNullOrWhiteSpace(cacheItem.Title) == false
                    ? cacheItem.Title
                    : (string.IsNullOrWhiteSpace(installation.ArtifactId) == false
                        ? installation.ArtifactId
                        : new DirectoryInfo(installPath).Name);

                var (remoteHeaderUrl, localCacheImage) = ResolveCoverImages(cacheItem, imagesDirectory);

                var cachedGame = GameManager.Instance.GetGame<EpicGamesStoreGame>(installation.ItemId);
                var activeGame = cachedGame ?? new EpicGamesStoreGame(installation.ItemId);
                // Cached games may already be bound to the visible game list.
                await App.CurrentApp.RunOnUIThreadAsync(() =>
                {
                    activeGame.RemoteHeaderImage = remoteHeaderUrl;
                    activeGame.LocalCacheImage = localCacheImage;
                    activeGame.Title = title;
                    activeGame.InstallPath = installPath;
                    return Task.CompletedTask;
                }).ConfigureAwait(false);

                if (activeGame.IsInIgnoredPath())
                {
                    continue;
                }

                if (Directory.Exists(activeGame.InstallPath) == false)
                {
                    Logger.Warning($"{Name} library could not load game {activeGame.Title} ({activeGame.PlatformId}) because install path does not exist: {activeGame.InstallPath}");
                    continue;
                }

                await activeGame.SaveToDatabaseAsync();

                // If the game is not from cache, force processing
                if (cachedGame is null)
                {
                    activeGame.NeedsProcessing = true;
                }

                if (activeGame.NeedsProcessing == true || forceNeedsProcessing == true)
                {
                    activeGame.ProcessGame(forceNeedsProcessing: forceNeedsProcessing);
                }

                games.Add(activeGame);
            }
            catch (Exception err)
            {
                Logger.Error(err, $"Error loading Epic Games Store v2 game {installation.ItemId}");
            }
        }

        return games;
    }

    static (string RemoteUrl, string LocalPath) ResolveCoverImages(CacheItem? cacheItem, string? imagesDirectory)
    {
        if (cacheItem?.KeyImages is not { Length: > 0 })
        {
            return (string.Empty, string.Empty);
        }

        var tall = cacheItem.KeyImages.FirstOrDefault(x => x.Type == "DieselGameBoxTall");
        var tallResult = ResolveKeyImage(tall, imagesDirectory);
        if (string.IsNullOrEmpty(tallResult.RemoteUrl) == false || string.IsNullOrEmpty(tallResult.LocalPath) == false)
        {
            return tallResult;
        }

        var box = cacheItem.KeyImages.FirstOrDefault(x => x.Type == "DieselGameBox");
        return ResolveKeyImage(box, imagesDirectory);
    }

    static (string RemoteUrl, string LocalPath) ResolveKeyImage(CacheItem.CacheItemKeyImage? keyImage, string? imagesDirectory)
    {
        if (keyImage is null)
        {
            return (string.Empty, string.Empty);
        }

        var remoteUrl = keyImage.Url ?? string.Empty;
        var localPath = string.Empty;
        if (string.IsNullOrEmpty(imagesDirectory) == false && string.IsNullOrWhiteSpace(keyImage.MD5) == false)
        {
            var md5 = keyImage.MD5.Trim();
            if (md5.IndexOfAny(PathHelpers.InvalidFileNamePathChars) < 0)
            {
                var jpgPath = Path.Combine(imagesDirectory, $"{md5}.jpg");
                if (File.Exists(jpgPath))
                {
                    localPath = jpgPath;
                }
                else
                {
                    var pngPath = Path.Combine(imagesDirectory, $"{md5}.png");
                    if (File.Exists(pngPath))
                    {
                        localPath = pngPath;
                    }
                }
            }
        }

        return (remoteUrl, localPath);
    }

    static string GetLegacyEpicRootDirectory()
    {
        var epicRootDirectory = Path.Combine(Environment.ExpandEnvironmentVariables("%ProgramData%"), "Epic");
        if (Directory.Exists(epicRootDirectory))
        {
            return epicRootDirectory;
        }

        return string.Empty;
    }

    static string GetNewLauncherRootDirectory()
    {
        var newLauncherRoot = Path.Combine(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%"), "com.epicgames.eglv2");
        if (Directory.Exists(newLauncherRoot))
        {
            return newLauncherRoot;
        }

        return string.Empty;
    }

    public async Task LoadGamesFromCacheAsync()
    {
        try
        {
            EpicGamesStoreGame[] games;
            using (await Database.Instance.Mutex.LockAsync())
            {
                games = await Database.Instance.Connection.Table<EpicGamesStoreGame>().ToArrayAsync().ConfigureAwait(false);
            }
            await GameManager.Instance.AddCachedGamesAsync(games).ConfigureAwait(false);
        }
        catch (Exception err)
        {
            Logger.Error(err);
            DebuggerHelper.BreakIfAttached();
        }
    }
}
