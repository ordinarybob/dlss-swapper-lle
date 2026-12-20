using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using DlssSwapper.Shared;
using DLSS_Swapper.Helpers;
using DLSS_Swapper.Interfaces;
using Microsoft.Win32;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DLSS_Swapper.Data.UbisoftConnect;

internal class UbisoftConnectLibrary : IGameLibrary
{
    private record UbisoftRecord
    {
        internal int Size { get; init; }
        internal int Offset { get; init; }
        internal int InstallId { get; init; }
        internal int LaunchId { get; init; }
    }

    private record UbisoftGameRegistryRecord
    {
        internal int InstallId { get; init; }
        internal string InstallPath { get; init; } = string.Empty;
    }

    public GameLibrary GameLibrary => GameLibrary.UbisoftConnect;
    public string Name => "Ubisoft Connect";

    public Type GameType => typeof(UbisoftConnectGame);

    static UbisoftConnectLibrary? instance;
    public static UbisoftConnectLibrary Instance => instance ??= new UbisoftConnectLibrary();

    GameLibrarySettings? _gameLibrarySettings;
    public GameLibrarySettings? GameLibrarySettings => _gameLibrarySettings ??= GameManager.Instance.GetGameLibrarySettings(GameLibrary);

    private UbisoftConnectLibrary()
    {

    }

    string _installPath = string.Empty;

    public bool IsInstalled()
    {
        return string.IsNullOrEmpty(GetInstallPath()) == false;
    }

    public async Task<List<Game>> ListGamesAsync(bool forceNeedsProcessing = false)
    {
        var games = new List<Game>();

        if (IsInstalled() == false)
        {
            return games;
        }

        var cachedGames = GameManager.Instance.GetGames<UbisoftConnectGame>();

        // Steam-owned Ubisoft titles are discovered by Steam; Ubisoft-owned copies may also appear here.
        var installedTitles = new Dictionary<int, UbisoftGameRegistryRecord>();
        try
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            {
                using (var ubisoftConnectInstallsKey = hklm.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs"))
                {
                    if (ubisoftConnectInstallsKey is null)
                    {
                        throw new Exception("Could not detect ubisoftConnectInstallsKey.");
                    }

                    var subKeyNames = ubisoftConnectInstallsKey.GetSubKeyNames();
                    foreach (var subKeyName in subKeyNames)
                    {
                        if (Int32.TryParse(subKeyName, out var installId))
                        {
                            using (var ubisoftConnectInstallDirKey = ubisoftConnectInstallsKey.OpenSubKey(subKeyName))
                            {
                                if (ubisoftConnectInstallDirKey is null)
                                {
                                    break;
                                }

                                var gameInstallDir = ubisoftConnectInstallDirKey.GetValue("InstallDir") as string;
                                if (string.IsNullOrEmpty(gameInstallDir) == false)
                                {
                                    installedTitles[installId] = new UbisoftGameRegistryRecord()
                                    {
                                        InstallId = installId,
                                        InstallPath = PathHelpers.NormalizePath(gameInstallDir),
                                    };
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, $"Error getting list of installs");
            return games;
        }

        if (installedTitles.Count == 0)
        {
            Logger.Info("Unable to load any Ubisoft Connect games, maybe none are installed?");
            return games;
        }

        // Cache path used to be relative to the install path, but now it appears to be in %LOCALAPPDATA%\Ubisoft Game Launcher\
        // Check both paths and prefer the newer file when both exist.
        var localAppDataConfigPath = Path.Combine(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%"), "Ubisoft Game Launcher", "cache", "configuration", "configurations");
        var installDirConfigPath = Path.Combine(GetInstallPath(), "cache", "configuration", "configurations");
        var hasLocalAppDataConfig = File.Exists(localAppDataConfigPath);
        var hasInstallDirConfig = File.Exists(installDirConfigPath);

        string? configurationPath = null;
        if (hasLocalAppDataConfig && hasInstallDirConfig)
        {
            configurationPath = File.GetLastWriteTimeUtc(localAppDataConfigPath) >= File.GetLastWriteTimeUtc(installDirConfigPath)
                ? localAppDataConfigPath
                : installDirConfigPath;
        }
        else if (hasLocalAppDataConfig)
        {
            configurationPath = localAppDataConfigPath;
        }
        else if (hasInstallDirConfig)
        {
            configurationPath = installDirConfigPath;
        }

        var loadedInstallIds = new HashSet<int>();

        if (configurationPath is not null)
        {
            try
            {
                var yamlDeserializer = new DeserializerBuilder()
                    .IgnoreUnmatchedProperties()
                    .WithNamingConvention(UnderscoredNamingConvention.Instance)
                    .Build();

                // Load data from the configurations file. This is the data the game+dlc that the user has access.
                var configurationFileData = await File.ReadAllBytesAsync(configurationPath).ConfigureAwait(false);

                // Read length-delimited configuration records via the shared bounded reader.
                var configurationResult = UbisoftConfigurationReader.Read(configurationFileData);
                foreach (var warning in configurationResult.Warnings)
                {
                    Logger.Warning($"Ubisoft configuration warning: {warning}");
                }

                var configurationRecords = new List<UbisoftRecord>(configurationResult.Records.Count);
                foreach (var record in configurationResult.Records)
                {
                    if (record.InstallId > int.MaxValue || record.LaunchId > int.MaxValue)
                    {
                        Logger.Warning($"Skipping Ubisoft configuration record with out-of-range ID (installId={record.InstallId}, launchId={record.LaunchId}).");
                        continue;
                    }

                    configurationRecords.Add(new UbisoftRecord
                    {
                        Size = record.Length,
                        Offset = record.Offset,
                        InstallId = (int)record.InstallId,
                        LaunchId = (int)record.LaunchId,
                    });
                }
                foreach (var configurationRecord in configurationRecords)
                {
                    if (installedTitles.TryGetValue(configurationRecord.InstallId, out var installedTitle))
                    {
                        // Read the YAML record directly from the source buffer without copying it.
                        using (var memoryStream = new MemoryStream(
                            configurationFileData,
                            configurationRecord.Offset,
                            configurationRecord.Size,
                            writable: false))
                        {
                            using (var reader = new StreamReader(memoryStream))
                            {
                                try
                                {
                                    var ubisoftConnectConfigurationItem = yamlDeserializer.Deserialize<UbisoftConnectConfigurationItem>(reader);

                                    // This is less than ideal. This usually happens with DLC or pre-orders.
                                    if (ubisoftConnectConfigurationItem is null || ubisoftConnectConfigurationItem.Root is null)
                                    {
                                        Logger.Info("Could not load Ubisoft Connect item. This is sometimes expected for certain titles.");
                                        continue;
                                    }

                                    // This can be expected. If there is no installer item there is no game to install.
                                    if (ubisoftConnectConfigurationItem.Root.Installer is null)
                                    {
                                        continue;
                                    }

                                    if (ubisoftConnectConfigurationItem.Root.StartGame is null)
                                    {
                                        Logger.Info($"StartGameNode is null for {ubisoftConnectConfigurationItem.Root.Installer.GameIdentifier}. This is likely a region specific installer.");
                                        continue;
                                    }

                                    var remoteImage = DiscoveryMetadata.UbisoftThumbnail(
                                        ubisoftConnectConfigurationItem.Root.ThumbImage,
                                        ubisoftConnectConfigurationItem.Localizations);

                                    var cachedGame = GameManager.Instance.GetGame<UbisoftConnectGame>(configurationRecord.InstallId.ToString(CultureInfo.InvariantCulture));
                                    var activeGame = cachedGame ?? new UbisoftConnectGame(configurationRecord.InstallId.ToString(CultureInfo.InvariantCulture));
                                    // Cached games may already be bound to the visible game list.
                                    await App.CurrentApp.RunOnUIThreadAsync(() =>
                                    {
                                        activeGame.Title = ubisoftConnectConfigurationItem.Root.Installer.GameIdentifier;  // TODO: Will this be a problem if the game is already loaded
                                        activeGame.InstallPath = PathHelpers.NormalizePath(installedTitle.InstallPath);
                                        activeGame.RemoteHeaderImage = remoteImage;
                                        return Task.CompletedTask;
                                    }).ConfigureAwait(false);

                                    loadedInstallIds.Add(configurationRecord.InstallId);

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
                                    Logger.Error(err, "Error loading UbisoftConnectConfigurationItem");
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception err)
            {
                Logger.Error(err, $"Error reading Ubisoft Connect configurations file: {configurationPath}");
            }
        }

        // Fall back to uplay_install.state (or folder name) for installed titles missing from configurations (e.g. configurations.vdat).
        foreach (var (installId, installedTitle) in installedTitles)
        {
            if (loadedInstallIds.Contains(installId))
            {
                continue;
            }

            try
            {
                var installPath = PathHelpers.NormalizePath(installedTitle.InstallPath);
                if (Directory.Exists(installPath) == false)
                {
                    Logger.Warning($"{Name} library could not load game ({installId}) from install state fallback because install path does not exist: {installPath}");
                    continue;
                }

                var stateFilePath = Path.Combine(installPath, "uplay_install.state");
                var readTitle = UbisoftInstallStateReader.TryReadGameName(stateFilePath);
                var title = string.IsNullOrWhiteSpace(readTitle)
                    ? new DirectoryInfo(installPath).Name
                    : readTitle;

                var platformId = installId.ToString(CultureInfo.InvariantCulture);
                var cachedGame = GameManager.Instance.GetGame<UbisoftConnectGame>(platformId);
                var activeGame = cachedGame ?? new UbisoftConnectGame(platformId);

                // Cached games may already be bound to the visible game list.
                await App.CurrentApp.RunOnUIThreadAsync(() =>
                {
                    activeGame.Title = title;
                    activeGame.InstallPath = installPath;
                    activeGame.RemoteHeaderImage = string.Empty;
                    return Task.CompletedTask;
                }).ConfigureAwait(false);

                if (activeGame.IsInIgnoredPath())
                {
                    continue;
                }

                if (Directory.Exists(activeGame.InstallPath) == false)
                {
                    continue;
                }

                await activeGame.SaveToDatabaseAsync();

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
                Logger.Error(err, $"Error loading Ubisoft Connect game {installId} from install state fallback.");
            }
        }

        games.Sort();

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

    string GetInstallPath()
    {
        if (string.IsNullOrEmpty(_installPath) == false)
        {
            return _installPath;
        }

        try
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            {
                using (var ubisoftConnectRegistryKey = hklm.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher"))
                {
                    if (ubisoftConnectRegistryKey is null)
                    {
                        return string.Empty;
                    }

                    var installPath = ubisoftConnectRegistryKey.GetValue("InstallDir") as string;
                    if (string.IsNullOrEmpty(installPath) == false)
                    {
                        _installPath = installPath;
                    }

                    return _installPath;
                }
            }
        }
        catch (Exception err)
        {
            _installPath = string.Empty;
            Logger.Error(err);
            return string.Empty;
        }
    }

    public async Task LoadGamesFromCacheAsync()
    {
        try
        {
            UbisoftConnectGame[] games;
            using (await Database.Instance.Mutex.LockAsync())
            {
                games = await Database.Instance.Connection.Table<UbisoftConnectGame>().ToArrayAsync().ConfigureAwait(false);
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
