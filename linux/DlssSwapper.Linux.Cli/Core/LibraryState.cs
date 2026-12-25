using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record PerformanceLimits(
    int ScanConcurrency,
    int ArtworkConcurrency)
{
    public static PerformanceLimits Standard { get; } = new(15, 38);

    public static PerformanceLimits Hdd { get; } = new(2, 1);
}

public sealed class ManualGameState
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    public ManualGameLaunch? Launch { get; set; }
    public string Name { get; set; } = string.Empty;

    public string RootPath { get; set; } = string.Empty;

    public string? SteamAppId { get; set; }

    public string? ArtworkPath { get; set; }

    public DateTimeOffset AddedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GamePreferenceState
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    public string RootPath { get; set; } = string.Empty;

    public bool IsFavorite { get; set; }

    public bool IsHidden { get; set; }

    public string? Notes { get; set; }

    public string? CustomArtworkPath { get; set; }

    public List<string> Tags { get; set; } = [];
}

public sealed class GameHistoryState
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    public string RootPath { get; set; } = string.Empty;

    public DateTimeOffset EventTimeUtc { get; set; } = DateTimeOffset.UtcNow;

    public string EventType { get; set; } = string.Empty;

    public string AssetType { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string Detail { get; set; } = string.Empty;
}

public sealed partial class LinuxLibraryState
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    public const int CurrentSchemaVersion = 2;
    public const string DefaultMediaWikiApiEndpoint = "https://en.wikipedia.org/w/api.php";
    public const string DefaultMediaWikiImageHost = "upload.wikimedia.org";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public ProxySettings? Proxy { get; set; }
    public string Language { get; set; } = "en-US";
    public SavedWindowPlacement? WindowPlacement { get; set; }
    public string? LastLaunchVersion { get; set; }
    public string ApplicationLoggingLevel { get; set; } = "Error";

    public List<ManualGameState> ManualGames { get; set; } = [];

    public List<DllCatalogEntry> ImportedDlls { get; set; } = [];

    public List<string> ExcludedSteamAppIds { get; set; } = [];
    public List<ProviderGameIdentity> ExcludedProviderGames { get; set; } = [];

    public List<string> AdditionalSteamRoots { get; set; } = [];
    public List<string> ProviderWinePrefixes { get; set; } = [];
    public Dictionary<string, string> ProviderWineRunners { get; set; } = new(StringComparer.Ordinal);
    public List<string> LegendaryConfigDirectories { get; set; } = [];
    public List<string> HeroicConfigDirectories { get; set; } = [];
    public string? HeroicExecutable { get; set; }
    public List<string> LutrisDirectories { get; set; } = [];
    public List<string> BottlesDirectories { get; set; } = [];
    public DlssPresetSelection GlobalDlssPresets { get; set; } = new();
    public Dictionary<string, DlssPresetSelection> GameDlssPresets { get; set; } = new(StringComparer.Ordinal);
    public bool CheckForUpdates { get; set; } = true;
    public string? DismissedUpdateTag { get; set; }

    public List<string> CustomScanPatterns { get; set; } = [];
    public List<string> IgnoredPaths { get; set; } = [];

    public List<GamePreferenceState> GamePreferences { get; set; } = [];

    public List<GameHistoryState> GameHistory { get; set; } = [];
    public DiscoverySnapshot? DiscoverySnapshot { get; set; }

    public bool HasCompletedInitialDeepScan { get; set; }

    public bool HasSelectedStorageProfile { get; set; }

    public bool HddMode { get; set; }
    public string? AppTheme { get; set; }
    public int? ScanConcurrency { get; set; }
    public int? ArtworkConcurrency { get; set; }
    public int BatchSwapConcurrency { get; set; } = 15;
    private int _uiCollectionBatchSize = 550;
    public int UiCollectionBatchSize
    {
        get => _uiCollectionBatchSize;
        set => _uiCollectionBatchSize = Math.Clamp(value, 10, 1000);
    }

    public bool AllowDebugDlls { get; set; }

    public bool AllowUntrustedDlls { get; set; }
    public bool OnlyShowDownloadedDlls { get; set; }

    public int CardSize { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int GridColumns { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int GridRows { get; set; }

    public bool GridView { get; set; } = true;
    public bool HideNonSwappableGames { get; set; } = true;
    public bool GroupGameLibrariesTogether { get; set; } = true;
    public bool ShowHiddenGames { get; set; }
    public int GameSortMode { get; set; }
    public List<LibrarySelectionEntry> LibrarySelection { get; set; } = [];

    public bool SuppressSingleFolderNotice { get; set; }

    public bool SuppressMultipleFoldersNotice { get; set; }

    public bool SuppressMultiGameDirectoryNotice { get; set; }

    public bool DontShowManualLaunchPrompt { get; set; }

    public bool SetupManualLaunchOnImport { get; set; }

    public string MediaWikiApiEndpoint { get; set; } = DefaultMediaWikiApiEndpoint;

    public string MediaWikiImageHost { get; set; } = DefaultMediaWikiImageHost;

    [JsonIgnore]
    public PerformanceLimits Performance => new(
        Math.Clamp(ScanConcurrency ?? (HddMode ? PerformanceLimits.Hdd : PerformanceLimits.Standard).ScanConcurrency, 1, 26),
        Math.Clamp(ArtworkConcurrency ?? (HddMode ? PerformanceLimits.Hdd : PerformanceLimits.Standard).ArtworkConcurrency, 1, 64));

    public void ApplyStorageProfile(bool hddMode)
    {
        HddMode = hddMode;
        ScanConcurrency = null;
        ArtworkConcurrency = null;
        BatchSwapConcurrency = 15;
        UiCollectionBatchSize = 550;
        HasSelectedStorageProfile = true;
    }
}

public sealed class LibraryStateStore
{
    public const int MaxHistoryEntries = 5000;

    private byte[]? _loadedBytes;
    private byte[]? _loadedDiscoveryBytes;
    private byte[]? _loadedHistoryBytes;
    private bool _loadFailed;
    private bool _discoveryLoadFailed;
    private bool _historyLoadFailed;
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };
    private static readonly JsonSerializerOptions StateFileSerializerOptions = CreateStateFileSerializerOptions();

    public LibraryStateStore(string? stateDirectory = null)
    {
        StateDirectory = Path.GetFullPath(stateDirectory ?? GetDefaultStateDirectory());
        StatePath = Path.Combine(StateDirectory, "state.json");
        DiscoveryCachePath = Path.Combine(StateDirectory, "discovery-cache.json");
        HistoryPath = Path.Combine(StateDirectory, "history.json");
    }

    public string StateDirectory { get; }

    public string StatePath { get; }

    public string DiscoveryCachePath { get; }

    public string HistoryPath { get; }

    public LinuxLibraryState Load()
    {
        _loadFailed = true;
        _discoveryLoadFailed = false;
        _historyLoadFailed = false;
        byte[]? stateBytes = null;
        byte[]? discoveryBytes = null;
        byte[]? historyBytes = null;

        LinuxLibraryState state;
        if (!File.Exists(StatePath))
        {
            state = new LinuxLibraryState();
        }
        else
        {
            try
            {
                stateBytes = File.ReadAllBytes(StatePath);
                state = JsonSerializer.Deserialize<LinuxLibraryState>(stateBytes, SerializerOptions)
                    ?? throw new InvalidDataException("The Linux library state is empty.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"The Linux library state is invalid JSON: {StatePath}",
                    exception);
            }
        }

        if (File.Exists(DiscoveryCachePath))
        {
            _discoveryLoadFailed = true;
            try
            {
                discoveryBytes = File.ReadAllBytes(DiscoveryCachePath);
                state.DiscoverySnapshot = JsonSerializer.Deserialize<DiscoverySnapshot?>(discoveryBytes, SerializerOptions);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"The Linux discovery cache is invalid JSON: {DiscoveryCachePath}",
                    exception);
            }
        }

        if (File.Exists(HistoryPath))
        {
            _historyLoadFailed = true;
            try
            {
                historyBytes = File.ReadAllBytes(HistoryPath);
                state.GameHistory = JsonSerializer.Deserialize<List<GameHistoryState>>(historyBytes, SerializerOptions)
                    ?? throw new InvalidDataException($"The Linux history file is empty: {HistoryPath}");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"The Linux history file is invalid JSON: {HistoryPath}",
                    exception);
            }
        }

        var normalized = Normalize(state);
        _loadedBytes = stateBytes;
        _loadedDiscoveryBytes = discoveryBytes;
        _loadedHistoryBytes = historyBytes;
        _loadFailed = false;
        _discoveryLoadFailed = false;
        _historyLoadFailed = false;
        return normalized;
    }

    public void Save(LinuxLibraryState state) =>
        SaveInternal(state, out _, out _, out _, out _);

    internal void SaveInternal(
        LinuxLibraryState state,
        out byte[] stateBytes,
        out byte[]? discoveryBytes,
        out byte[]? historyBytes,
        out List<GameHistoryState> persistedHistory)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_loadFailed || _discoveryLoadFailed || _historyLoadFailed)
        {
            throw new InvalidOperationException("Saved library data could not be read. It has not been overwritten.");
        }

        var normalized = Normalize(state);
        using var coordination = AcquireCoordinationLock();
        EnsureStateNotReset();
        Directory.CreateDirectory(StateDirectory);

        // Keep the lock file: deleting it can let two processes lock different files.
        // The lock serializes this application's check-and-replace, not external editors.
        using var writeLock = AcquireWriteLock();
        var currentStateBytes = ReadBytesIfExists(StatePath);
        if (!BytesEqual(_loadedBytes, currentStateBytes))
        {
            throw new IOException("Saved library data changed in another instance. Reopen the app or retry the CLI command before saving; no changes were overwritten.");
        }

        var currentDiscoveryBytes = ReadBytesIfExists(DiscoveryCachePath);
        if (!BytesEqual(_loadedDiscoveryBytes, currentDiscoveryBytes))
        {
            throw new IOException("Saved discovery cache changed in another instance. Reopen the app or retry the CLI command before saving; no changes were overwritten.");
        }

        var currentHistoryBytes = ReadBytesIfExists(HistoryPath);
        if (!BytesEqual(_loadedHistoryBytes, currentHistoryBytes))
        {
            throw new IOException("Saved history changed in another instance. Reopen the app or retry the CLI command before saving; no changes were overwritten.");
        }

        stateBytes = SerializeState(normalized);
        discoveryBytes = SerializeDiscoverySnapshot(normalized.DiscoverySnapshot);
        persistedHistory = CapHistory(normalized.GameHistory);
        historyBytes = persistedHistory.Count == 0 && _loadedHistoryBytes is null
            ? null
            : SerializeHistoryBytes(persistedHistory);

        // Write split sibling files before stripping legacy embedded fields from state.json.
        CommitDiscoveryBytes(discoveryBytes);
        CommitHistoryBytes(historyBytes);

        if (_loadedBytes is null || !BytesEqual(_loadedBytes, stateBytes))
        {
            WriteAtomic(StatePath, stateBytes);
            _loadedBytes = stateBytes;
        }
    }

    public void SaveDiscoverySnapshot(DiscoverySnapshot? snapshot) =>
        SaveDiscoverySnapshotInternal(snapshot, out _);

    internal void SaveDiscoverySnapshotInternal(DiscoverySnapshot? snapshot, out byte[]? discoveryBytes)
    {
        if (_loadFailed || _discoveryLoadFailed)
        {
            throw new InvalidOperationException("Saved library data could not be read. It has not been overwritten.");
        }

        using var coordination = AcquireCoordinationLock();
        EnsureStateNotReset();
        Directory.CreateDirectory(StateDirectory);
        using var writeLock = AcquireWriteLock();
        var currentDiscoveryBytes = ReadBytesIfExists(DiscoveryCachePath);
        if (!BytesEqual(_loadedDiscoveryBytes, currentDiscoveryBytes))
        {
            throw new IOException("Saved discovery cache changed in another instance. Reopen the app or retry the CLI command before saving; no changes were overwritten.");
        }

        discoveryBytes = SerializeDiscoverySnapshot(snapshot);
        CommitDiscoveryBytes(discoveryBytes);
    }

    public void SaveHistory(IEnumerable<GameHistoryState> entries) =>
        SaveHistoryInternal(entries, out _, out _);

    internal void SaveHistoryInternal(
        IEnumerable<GameHistoryState> entries,
        out byte[]? historyBytes,
        out List<GameHistoryState> persistedHistory)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (_loadFailed || _historyLoadFailed)
        {
            throw new InvalidOperationException("Saved library data could not be read. It has not been overwritten.");
        }

        persistedHistory = NormalizeAndCapHistory(entries);
        using var coordination = AcquireCoordinationLock();
        EnsureStateNotReset();
        Directory.CreateDirectory(StateDirectory);
        using var writeLock = AcquireWriteLock();
        var currentHistoryBytes = ReadBytesIfExists(HistoryPath);
        if (!BytesEqual(_loadedHistoryBytes, currentHistoryBytes))
        {
            throw new IOException("Saved history changed in another instance. Reopen the app or retry the CLI command before saving; no changes were overwritten.");
        }

        historyBytes = persistedHistory.Count == 0 && _loadedHistoryBytes is null
            ? null
            : SerializeHistoryBytes(persistedHistory);
        CommitHistoryBytes(historyBytes);
    }

    public void RecordHistoryBatch(IEnumerable<GameHistoryState> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var batch = entries.ToArray();
        if (batch.Length == 0) return;
        if (_loadFailed || _historyLoadFailed)
        {
            throw new InvalidOperationException("Saved library data could not be read. It has not been overwritten.");
        }

        var normalizedBatch = NormalizeHistoryEntries(batch);
        using var coordination = AcquireCoordinationLock();
        EnsureStateNotReset();
        Directory.CreateDirectory(StateDirectory);
        using var writeLock = AcquireWriteLock();
        var currentHistoryBytes = ReadBytesIfExists(HistoryPath);
        if (!BytesEqual(_loadedHistoryBytes, currentHistoryBytes))
        {
            throw new IOException("Saved history changed in another instance. Reopen the app or retry the CLI command before saving; no changes were overwritten.");
        }

        var existing = LoadExistingHistoryForBatch(currentHistoryBytes);
        normalizedBatch.AddRange(existing);
        var capped = NormalizeAndCapHistory(normalizedBatch);
        var historyBytes = SerializeHistoryBytes(capped);
        CommitHistoryBytes(historyBytes);
    }

    private List<GameHistoryState> LoadExistingHistoryForBatch(byte[]? currentHistoryBytes)
    {
        if (currentHistoryBytes is not null)
        {
            try
            {
                return JsonSerializer.Deserialize<List<GameHistoryState>>(currentHistoryBytes, SerializerOptions)
                    ?? throw new InvalidDataException($"The Linux history file is empty: {HistoryPath}");
            }
            catch (JsonException exception)
            {
                _historyLoadFailed = true;
                throw new InvalidDataException(
                    $"The Linux history file is invalid JSON: {HistoryPath}",
                    exception);
            }
        }

        var stateBytes = ReadBytesIfExists(StatePath);
        if (stateBytes is null) return [];
        try
        {
            var legacyState = JsonSerializer.Deserialize<LinuxLibraryState>(stateBytes, SerializerOptions);
            return legacyState?.GameHistory ?? [];
        }
        catch (JsonException exception)
        {
            _loadFailed = true;
            throw new InvalidDataException(
                $"The Linux library state is invalid JSON: {StatePath}",
                exception);
        }
    }

    private void CommitDiscoveryBytes(byte[]? discoveryBytes)
    {
        if (discoveryBytes is null)
        {
            if (_loadedDiscoveryBytes is not null || File.Exists(DiscoveryCachePath))
            {
                if (File.Exists(DiscoveryCachePath))
                {
                    File.Delete(DiscoveryCachePath);
                }

                _loadedDiscoveryBytes = null;
            }

            return;
        }

        if (!BytesEqual(_loadedDiscoveryBytes, discoveryBytes))
        {
            WriteAtomic(DiscoveryCachePath, discoveryBytes);
            _loadedDiscoveryBytes = discoveryBytes;
        }
    }

    private void CommitHistoryBytes(byte[]? historyBytes)
    {
        if (historyBytes is null) return;
        if (!BytesEqual(_loadedHistoryBytes, historyBytes))
        {
            WriteAtomic(HistoryPath, historyBytes);
            _loadedHistoryBytes = historyBytes;
        }
    }

    private void EnsureStateNotReset()
    {
        if (_loadedBytes is not null && !File.Exists(StatePath))
        {
            throw new IOException("Saved library data changed in another instance. Reopen the app or retry the CLI command before saving; no changes were overwritten.");
        }
    }

    private void WriteAtomic(string targetPath, byte[] bytes)
    {
        var temporaryPath = Path.Combine(
            StateDirectory,
            $".{Path.GetFileName(targetPath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporaryPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporaryPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    internal static byte[] SerializeState(LinuxLibraryState state) =>
        JsonSerializer.SerializeToUtf8Bytes(state, StateFileSerializerOptions);

    internal static LinuxLibraryState DeserializeState(byte[] bytes) =>
        JsonSerializer.Deserialize<LinuxLibraryState>(bytes, SerializerOptions)!;

    internal static byte[]? SerializeDiscoverySnapshot(DiscoverySnapshot? snapshot) =>
        snapshot is null ? null : JsonSerializer.SerializeToUtf8Bytes(snapshot, SerializerOptions);

    internal static DiscoverySnapshot? DeserializeDiscoverySnapshot(byte[]? bytes) =>
        bytes is null ? null : JsonSerializer.Deserialize<DiscoverySnapshot?>(bytes, SerializerOptions);

    internal static byte[]? SerializeHistory(List<GameHistoryState> history) =>
        history.Count == 0 ? null : SerializeHistoryBytes(history);

    internal static byte[] SerializeHistoryBytes(List<GameHistoryState> history) =>
        JsonSerializer.SerializeToUtf8Bytes(history, SerializerOptions);

    internal static List<GameHistoryState> DeserializeHistory(byte[]? bytes) =>
        bytes is null ? [] : JsonSerializer.Deserialize<List<GameHistoryState>>(bytes, SerializerOptions) ?? [];

    internal static List<GameHistoryState> NormalizeHistoryEntries(IEnumerable<GameHistoryState> entries)
    {
        var list = entries.ToList();
        ValidateSavedRecords(list, item => item.RootPath, "history", false);
        if (list.Any(item => string.IsNullOrWhiteSpace(item.EventType)))
        {
            throw new InvalidDataException("Saved history contains an entry without an event type. The saved file has not been changed.");
        }

        return list
            .Select(history => new GameHistoryState
            {
                AdditionalData = history.AdditionalData is null
                    ? null
                    : new Dictionary<string, JsonElement>(history.AdditionalData),
                RootPath = NormalizeStatePath(history.RootPath),
                EventTimeUtc = history.EventTimeUtc,
                EventType = history.EventType.Trim(),
                AssetType = history.AssetType?.Trim() ?? string.Empty,
                Version = history.Version?.Trim() ?? string.Empty,
                Detail = history.Detail ?? string.Empty,
            })
            .ToList();
    }

    internal static List<GameHistoryState> NormalizeAndCapHistory(IEnumerable<GameHistoryState> entries) =>
        CapHistory(NormalizeHistoryEntries(entries).OrderByDescending(history => history.EventTimeUtc).ToList());

    internal static List<GameHistoryState> CapHistory(List<GameHistoryState> orderedHistory) =>
        orderedHistory.Count <= MaxHistoryEntries
            ? orderedHistory
            : orderedHistory.Take(MaxHistoryEntries).ToList();

    internal static DiscoverySnapshot? CloneDiscoverySnapshot(DiscoverySnapshot? snapshot) =>
        snapshot is null
            ? null
            : new DiscoverySnapshot
            {
                Scans = snapshot.Scans?.ToList() ?? [],
                SteamGames = snapshot.SteamGames?.ToList() ?? [],
                ProviderGames = snapshot.ProviderGames?.ToList() ?? [],
                SavedAtUtc = snapshot.SavedAtUtc,
                AdditionalData = snapshot.AdditionalData is null
                    ? null
                    : new Dictionary<string, JsonElement>(snapshot.AdditionalData),
            };

    private static byte[]? ReadBytesIfExists(string path) =>
        File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static bool BytesEqual(byte[]? left, byte[]? right) =>
        (left is null && right is null)
        || (left is not null && right is not null && left.AsSpan().SequenceEqual(right));

    private static JsonSerializerOptions CreateStateFileSerializerOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(typeInfo =>
        {
            if (typeInfo.Type != typeof(LinuxLibraryState)) return;
            foreach (var property in typeInfo.Properties)
            {
                if (!property.IsExtensionData
                    && (string.Equals(property.Name, "discoverySnapshot", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(property.Name, "gameHistory", StringComparison.OrdinalIgnoreCase)))
                {
                    property.ShouldSerialize = static (_, _) => false;
                }
            }
        });
        return new JsonSerializerOptions(SerializerOptions)
        {
            TypeInfoResolver = resolver,
        };
    }

    internal FileStream AcquireWriteLock()
    {
        try
        {
            return new FileStream(Path.Combine(StateDirectory, ".state.write.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new IOException("Another instance may be saving library data. Retry after it finishes. No changes were overwritten.", error);
        }
    }

    // Unlike a lock file inside the state directory, this survives a directory reset.
    internal IDisposable AcquireCoordinationLock(int millisecondsTimeout = 0)
    {
        var identity = Path.TrimEndingDirectorySeparator(StateDirectory);
        if (OperatingSystem.IsWindows()) identity = identity.ToUpperInvariant();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(identity)));
        var mutex = new Mutex(false, "LLE.LibraryState." + hash, new NamedWaitHandleOptions
        {
            CurrentUserOnly = true,
            CurrentSessionOnly = false,
        });
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(millisecondsTimeout); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
                throw new IOException("Another instance is saving or resetting library data. Retry after it finishes.");
            return new CoordinationLease(mutex);
        }
        catch
        {
            if (acquired) mutex.ReleaseMutex();
            mutex.Dispose();
            throw;
        }
    }

    private sealed class CoordinationLease(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    public static LinuxLibraryState Normalize(LinuxLibraryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.SchemaVersion is < 1 or > LinuxLibraryState.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported Linux library state schema {state.SchemaVersion}.");
        }

        state.SchemaVersion = LinuxLibraryState.CurrentSchemaVersion;
        state.ManualGames ??= [];
        state.ExcludedSteamAppIds ??= [];
        state.AdditionalSteamRoots ??= [];
        state.CustomScanPatterns ??= [];
        state.IgnoredPaths = GameViewPolicy.NormalizeIgnoredPaths(state.IgnoredPaths ?? []);
        state.GamePreferences ??= [];
        state.GameHistory ??= [];

        ValidateSavedRecords(state.ManualGames, item => item.RootPath, "manual game", true);
        _ = LibrarySelection.Read(state);
        ValidateSavedRecords(state.GamePreferences, item => item.RootPath, "game preference", true);
        ValidateSavedRecords(state.GameHistory, item => item.RootPath, "history", false);
        if (state.GameHistory.Any(item => string.IsNullOrWhiteSpace(item.EventType)))
            throw new InvalidDataException("Saved history contains an entry without an event type. The saved file has not been changed.");

        var manualPaths = new HashSet<string>(PathComparers.FileSystemPath);
        state.ManualGames = state.ManualGames
            .Where(game => game is not null && !string.IsNullOrWhiteSpace(game.RootPath))
            .Select(game =>
            {
                game.RootPath = Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(game.RootPath.Trim()));
                game.Name = string.IsNullOrWhiteSpace(game.Name)
                    ? Path.GetFileName(game.RootPath)
                    : game.Name.Trim();
                game.SteamAppId = NormalizeOptional(game.SteamAppId);
                game.ArtworkPath = NormalizeOptional(game.ArtworkPath);
                return game;
            })
            .Where(game => manualPaths.Add(game.RootPath))
            .OrderBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(game => game.RootPath, PathComparers.FileSystemPath)
            .ToList();

        state.ExcludedSteamAppIds = NormalizeStrings(
            state.ExcludedSteamAppIds,
            StringComparer.Ordinal);
        state.AdditionalSteamRoots = NormalizePaths(state.AdditionalSteamRoots);
        state.ProviderWinePrefixes = NormalizePaths(state.ProviderWinePrefixes ?? []);
        state.ProviderWineRunners ??= new(StringComparer.Ordinal);
        state.LegendaryConfigDirectories = NormalizePaths(state.LegendaryConfigDirectories ?? []);
        state.HeroicConfigDirectories = NormalizePaths(state.HeroicConfigDirectories ?? []);
        state.LutrisDirectories = NormalizePaths(state.LutrisDirectories ?? []);
        state.BottlesDirectories = NormalizePaths(state.BottlesDirectories ?? []);
        state.GlobalDlssPresets = NormalizePresetSelection(state.GlobalDlssPresets);
        state.GameDlssPresets = NormalizeGameDlssPresets(state.GameDlssPresets);
        state.DismissedUpdateTag = NormalizeOptional(state.DismissedUpdateTag);
        state.CustomScanPatterns = FastScanPatternIndex.NormalizeCustomPatterns(
            state.CustomScanPatterns).ToList();
        var preferencePaths = new HashSet<string>(PathComparers.FileSystemPath);
        state.GamePreferences = state.GamePreferences
            .Where(preference => preference is not null
                && !string.IsNullOrWhiteSpace(preference.RootPath))
            .Select(preference =>
            {
                preference.RootPath = NormalizeStatePath(preference.RootPath);
                // Notes are user text: retain whitespace, empty strings and line endings.
                preference.CustomArtworkPath = NormalizeOptionalPath(
                    preference.CustomArtworkPath);
                preference.Tags = GameTagRules.NormalizeTagsLenient(preference.Tags).ToList();
                return preference;
            })
            .Where(HasPersistedPreferenceData)
            .Where(preference => preferencePaths.Add(preference.RootPath))
            .OrderBy(preference => preference.RootPath, PathComparers.FileSystemPath)
            .ToList();
        state.GameHistory = state.GameHistory
            .Where(history => history is not null
                && !string.IsNullOrWhiteSpace(history.RootPath)
                && !string.IsNullOrWhiteSpace(history.EventType))
            .Select(history =>
            {
                history.RootPath = NormalizeStatePath(history.RootPath);
                history.EventType = history.EventType.Trim();
                history.AssetType = history.AssetType?.Trim() ?? string.Empty;
                history.Version = history.Version?.Trim() ?? string.Empty;
                history.Detail ??= string.Empty;
                return history;
            })
            .OrderByDescending(history => history.EventTimeUtc)
            // Saving one game must not silently discard another game's history.
            .ToList();
        if (state.CardSize is < ResponsiveGridLayout.MinimumCardSize
            or > ResponsiveGridLayout.MaximumCardSize)
        {
            state.CardSize = ResponsiveGridLayout.ConvertLegacyColumnsToCardSize(
                state.GridColumns);
        }
        state.GridColumns = 0;
        state.GridRows = 0;
        state.MediaWikiApiEndpoint = NormalizeMediaWikiEndpoint(state.MediaWikiApiEndpoint);
        state.MediaWikiImageHost = NormalizeImageHost(state.MediaWikiImageHost);
        return state;
    }

    internal static bool HasPersistedPreferenceData(GamePreferenceState preference) =>
        preference.IsFavorite
        || preference.IsHidden
        || preference.Notes is not null
        || preference.CustomArtworkPath is not null
        || preference.Tags is { Count: > 0 }
        || preference.AdditionalData?.Count > 0;

    private static void ValidateSavedRecords<T>(IEnumerable<T> records, Func<T, string?> getRoot, string label, bool uniqueRoot)
        where T : class
    {
        var byRoot = new Dictionary<string, T>(PathComparers.FileSystemPath);
        foreach (var item in records)
        {
            if (item is null || string.IsNullOrWhiteSpace(getRoot(item)))
                throw new InvalidDataException($"Saved {label} data contains an entry without a game path. The saved file has not been changed.");
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(getRoot(item)!.Trim()));
            if (!uniqueRoot) continue;
            if (byRoot.TryGetValue(root, out var prior)
                && JsonSerializer.Serialize(prior, SerializerOptions) != JsonSerializer.Serialize(item, SerializerOptions))
                throw new InvalidDataException($"Saved {label} data contains conflicting entries for '{root}'. The saved file has not been changed.");
            byRoot.TryAdd(root, item);
        }
    }

    public static string GetDefaultStateDirectory()
    {
        var xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdgConfigHome) && Path.IsPathRooted(xdgConfigHome))
        {
            return Path.Combine(xdgConfigHome, "dlss-swapper-lle");
        }

        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
            {
                home = Environment.GetEnvironmentVariable("HOME");
            }

            if (!string.IsNullOrWhiteSpace(home))
            {
                return Path.Combine(home, ".config", "dlss-swapper-lle");
            }
        }

        var applicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(applicationData))
        {
            throw new InvalidOperationException("Could not locate the user configuration directory.");
        }

        return Path.Combine(applicationData, "DLSS Swapper LLE", "Linux");
    }

    public static bool TryValidateArtworkSource(
        string? apiValue,
        string? hostValue,
        out string apiEndpoint,
        out string imageHost,
        out string error)
    {
        apiEndpoint = string.Empty;
        imageHost = string.Empty;
        error = string.Empty;
        if (!Uri.TryCreate(apiValue?.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "Enter an absolute HTTPS MediaWiki API URL without credentials, a query, or a fragment.";
            return false;
        }

        var host = hostValue?.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host)
            || Uri.CheckHostName(host) != UriHostNameType.Dns)
        {
            error = "Enter one DNS host name for cover images, without a scheme or path.";
            return false;
        }

        apiEndpoint = uri.AbsoluteUri;
        imageHost = host.ToLowerInvariant();
        return true;
    }

    private static DlssPresetSelection NormalizePresetSelection(DlssPresetSelection? selection)
    {
        if (selection is null) return new DlssPresetSelection();
        selection.SuperResolution = NormalizePresetValue(selection.SuperResolution);
        selection.RayReconstruction = NormalizePresetValue(selection.RayReconstruction);
        selection.FrameGeneration = NormalizePresetValue(selection.FrameGeneration);
        return selection;
    }

    private static string? NormalizePresetValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim().ToLowerInvariant();
        return trimmed is "inherit" or "unset" ? null : trimmed;
    }

    private static Dictionary<string, DlssPresetSelection> NormalizeGameDlssPresets(
        Dictionary<string, DlssPresetSelection>? presets)
    {
        var result = new Dictionary<string, DlssPresetSelection>(StringComparer.Ordinal);
        if (presets is null) return result;
        foreach (var (rawKey, rawSelection) in presets)
        {
            if (string.IsNullOrWhiteSpace(rawKey) || rawSelection is null) continue;
            var key = rawKey.Trim();
            if (Path.IsPathFullyQualified(key))
            {
                key = NormalizeStatePath(key);
            }

            var normalized = NormalizePresetSelection(rawSelection);
            if (normalized.IsEmpty && !(normalized.AdditionalData?.Count > 0)) continue;
            result[key] = normalized;
        }

        return result;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeStatePath(string value) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(value.Trim()));

    private static string? NormalizeOptionalPath(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : Path.GetFullPath(value.Trim());

    private static List<string> NormalizePaths(IEnumerable<string> paths)
    {
        var normalized = new HashSet<string>(PathComparers.FileSystemPath);
        foreach (var path in paths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            normalized.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())));
        }

        return normalized.OrderBy(path => path, PathComparers.FileSystemPath).ToList();
    }

    private static List<string> NormalizeStrings(
        IEnumerable<string> values,
        StringComparer comparer) =>
        values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(comparer)
            .OrderBy(value => value, comparer)
            .ToList();

    private static string NormalizeMediaWikiEndpoint(string? value)
    {
        return TryValidateArtworkSource(
            value,
            LinuxLibraryState.DefaultMediaWikiImageHost,
            out var endpoint,
            out _,
            out _)
            ? endpoint
            : LinuxLibraryState.DefaultMediaWikiApiEndpoint;
    }

    private static string NormalizeImageHost(string? value)
    {
        return TryValidateArtworkSource(
            LinuxLibraryState.DefaultMediaWikiApiEndpoint,
            value,
            out _,
            out var host,
            out _)
            ? host
            : LinuxLibraryState.DefaultMediaWikiImageHost;
    }
}

public sealed class PersistentLibrary
{
    private readonly LibraryStateStore _store;
    private readonly object _stateLock = new();
    private LinuxLibraryState _state;
    private byte[] _committedStateBytes;
    private byte[]? _committedDiscoveryBytes;
    private byte[]? _committedHistoryBytes;

    public PersistentLibrary(LibraryStateStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _state = store.Load();
        _committedStateBytes = LibraryStateStore.SerializeState(_state);
        _committedDiscoveryBytes = LibraryStateStore.SerializeDiscoverySnapshot(_state.DiscoverySnapshot);
        _committedHistoryBytes = LibraryStateStore.SerializeHistory(_state.GameHistory);
    }

    public LinuxLibraryState State
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
        private set
        {
            lock (_stateLock)
            {
                _state = value;
            }
        }
    }

    public string StateDirectory => _store.StateDirectory;

    public string[] GetIgnoredPathsSnapshot()
    {
        lock (_stateLock)
        {
            return _state.IgnoredPaths.ToArray();
        }
    }

    public PerformanceLimits GetPerformanceSnapshot()
    {
        lock (_stateLock)
        {
            return _state.Performance;
        }
    }

    public bool GetHddModeSnapshot()
    {
        lock (_stateLock)
        {
            return _state.HddMode;
        }
    }

    public string[] GetCustomScanPatternsSnapshot()
    {
        lock (_stateLock)
        {
            return _state.CustomScanPatterns.ToArray();
        }
    }

    public DiscoverySnapshot? GetDiscoverySnapshot()
    {
        lock (_stateLock)
        {
            return LibraryStateStore.CloneDiscoverySnapshot(_state.DiscoverySnapshot);
        }
    }

    public void ReloadFromDisk()
    {
        lock (_stateLock)
        {
            var loaded = _store.Load();
            _state = loaded;
            _committedStateBytes = LibraryStateStore.SerializeState(loaded);
            _committedDiscoveryBytes = LibraryStateStore.SerializeDiscoverySnapshot(loaded.DiscoverySnapshot);
            _committedHistoryBytes = LibraryStateStore.SerializeHistory(loaded.GameHistory);
        }
    }

    public void SaveDiscoverySnapshot(DiscoverySnapshot? snapshot)
    {
        lock (_stateLock)
        {
            _store.SaveDiscoverySnapshotInternal(snapshot, out var discoveryBytes);
            _state.DiscoverySnapshot = snapshot;
            _committedDiscoveryBytes = discoveryBytes;
        }
    }

    public void UpdateDiscoverySnapshot(Func<DiscoverySnapshot?, DiscoverySnapshot?> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_stateLock)
        {
            var next = update(LibraryStateStore.CloneDiscoverySnapshot(_state.DiscoverySnapshot));
            _store.SaveDiscoverySnapshotInternal(next, out var discoveryBytes);
            _state.DiscoverySnapshot = next;
            _committedDiscoveryBytes = discoveryBytes;
        }
    }

    internal TResult ReadState<TResult>(Func<LinuxLibraryState, TResult> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        lock (_stateLock)
        {
            return read(_state);
        }
    }

    public TResult UpdateState<TResult>(Func<LinuxLibraryState, TResult> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_stateLock)
        {
            try
            {
                var result = update(_state);
                Save();
                return result;
            }
            catch
            {
                RestoreCommittedState();
                throw;
            }
        }
    }

    public void UpdateState(Action<LinuxLibraryState> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        UpdateState(state =>
        {
            update(state);
            return true;
        });
    }

    public GamePreferenceState UpdateGamePreference(
        string rootPath,
        Action<GamePreferenceState> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return UpdateState(state =>
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            var preference = state.GamePreferences.FirstOrDefault(item =>
                PathComparers.FileSystemPath.Equals(item.RootPath, normalized));
            if (preference is null)
            {
                preference = new GamePreferenceState { RootPath = normalized };
                state.GamePreferences.Add(preference);
            }

            update(preference);
            return preference;
        });
    }

    public IReadOnlyList<SelectedGame> Merge(SteamDiscoveryResult discovery) => Merge(discovery, []);

    public IReadOnlyList<SelectedGame> Merge(SteamDiscoveryResult discovery, IReadOnlyList<ProviderGame> providerGames)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        lock (_stateLock)
        {
            var excluded = State.ExcludedSteamAppIds.ToHashSet(StringComparer.Ordinal);
            var games = new Dictionary<string, SelectedGame>(PathComparers.FileSystemPath);
            foreach (var steamGame in discovery.Games)
            {
                if (!excluded.Contains(steamGame.AppId))
                {
                    games[steamGame.InstallDirectory] = new SelectedGame(
                        steamGame.Name,
                        steamGame.InstallDirectory,
                        steamGame.AppId);
                }
            }

            foreach (var manualGame in State.ManualGames)
            {
                games.TryAdd(
                    manualGame.RootPath,
                    new SelectedGame(
                        manualGame.Name,
                        manualGame.RootPath,
                        manualGame.SteamAppId));
            }

            var providerExclusions = (State.ExcludedProviderGames ?? []).ToHashSet();
            // Expand old app-ID exclusions through catalog aliases, regardless of source order.
            bool expanded;
            do
            {
                expanded = false;
                foreach (var providerGame in providerGames)
                {
                    var identities = providerGame.IdentityAliases.Append(providerGame.Identity).ToArray();
                    if (identities.Any(providerExclusions.Contains))
                        foreach (var identity in identities) expanded |= providerExclusions.Add(identity);
                }
            } while (expanded);
            foreach (var providerGame in providerGames)
            {
                if (!Enum.IsDefined(providerGame.Identity.Provider) || string.IsNullOrWhiteSpace(providerGame.Identity.Id)
                    || !Path.IsPathFullyQualified(providerGame.InstallDirectory))
                    throw new InvalidDataException("Discovered provider game has invalid identity or installation path.");
                if (providerExclusions.Contains(providerGame.Identity)) continue;
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(providerGame.InstallDirectory));
                if (games.TryGetValue(root, out var existing))
                {
                    // Steam/manual ownership remains unchanged; retain every provider route for provider-owned rows.
                    if (existing.ProviderIdentity is null) continue;
                    var choices = existing.ProviderLaunchChoices.Concat(providerGame.Launch is { } launch ? [launch] : [])
                        .Distinct().ToArray();
                    games[root] = existing with
                    {
                        ProviderLaunch = choices.FirstOrDefault(),
                        BattleNet = existing.BattleNet ?? providerGame.BattleNet,
                        CoverUrl = existing.CoverUrl ?? providerGame.CoverUrl,
                        LocalIconPath = existing.LocalIconPath ?? providerGame.LocalIconPath,
                        LocalIconIndex = existing.LocalIconPath is not null ? existing.LocalIconIndex : providerGame.LocalIconIndex,
                        ProviderLaunchChoices = choices,
                        ProviderIdentityAliases = existing.ProviderIdentityAliases.Concat(providerGame.IdentityAliases)
                            .Append(providerGame.Identity).Append(existing.ProviderIdentity).Distinct().ToArray(),
                    };
                    continue;
                }
                games.Add(root, new SelectedGame(providerGame.Name, root, null)
                { ProviderIdentity = providerGame.Identity, WinePrefix = providerGame.WinePrefix, ProviderLaunch = providerGame.Launch, BattleNet = providerGame.BattleNet,
                    ProviderLaunchChoices = providerGame.Launch is { } initialLaunch ? [initialLaunch] : [],
                    ProviderIdentityAliases = providerGame.IdentityAliases, LocalIconPath = providerGame.LocalIconPath, CoverUrl = providerGame.CoverUrl,
                    LocalIconIndex = providerGame.LocalIconIndex });
            }

            return games.Values
                .Where(game => !GameViewPolicy.IsIgnored(State, game.RootPath))
                .OrderBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(game => game.RootPath, PathComparers.FileSystemPath)
                .ToArray();
        }
    }

    public int AddManualGames(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        lock (_stateLock)
        {
            var existing = State.ManualGames
                .Select(game => game.RootPath)
                .ToHashSet(PathComparers.FileSystemPath);
            var added = 0;
            // Finish validating and enumerating before changing the library.
            foreach (var path in paths.Select(ValidateGameDirectory).ToArray())
            {
                if (!existing.Add(path))
                {
                    continue;
                }

                State.ManualGames.Add(new ManualGameState
                {
                    Name = Path.GetFileName(path),
                    RootPath = path,
                });
                added++;
            }

            SaveWhenChanged(added > 0);
            return added;
        }
    }

    public int AddImmediateChildren(string parentPath)
    {
        var parent = ValidateGameDirectory(parentPath);
        var children = Directory.EnumerateDirectories(parent)
            .Where(path => !PathSafety.IsSymbolicLink(path))
            .OrderBy(path => path, PathComparers.FileSystemPath)
            .ToArray();
        return AddManualGames(children);
    }

    public bool RemoveManualGame(string rootPath)
    {
        lock (_stateLock)
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            var removed = State.ManualGames.RemoveAll(game =>
                PathComparers.FileSystemPath.Equals(game.RootPath, normalized)) > 0;
            SaveWhenChanged(removed);
            return removed;
        }
    }

    public bool ExcludeSteamGame(string appId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        lock (_stateLock)
        {
            if (State.ExcludedSteamAppIds.Contains(appId, StringComparer.Ordinal))
            {
                return false;
            }

            State.ExcludedSteamAppIds.Add(appId.Trim());
            SaveWhenChanged(changed: true);
            return true;
        }
    }

    public int RestoreSteamGames()
    {
        lock (_stateLock)
        {
            var restored = State.ExcludedSteamAppIds.Count;
            State.ExcludedSteamAppIds.Clear();
            SaveWhenChanged(restored > 0);
            return restored;
        }
    }

    public GamePreferenceState? FindGamePreference(string rootPath)
    {
        lock (_stateLock)
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            return State.GamePreferences.FirstOrDefault(item =>
                PathComparers.FileSystemPath.Equals(item.RootPath, normalized));
        }
    }

    public IReadOnlyList<string> GetTags(string rootPath)
    {
        var normalized = NormalizeRootPath(rootPath);
        lock (_stateLock)
        {
            var preference = _state.GamePreferences.FirstOrDefault(item =>
                PathComparers.FileSystemPath.Equals(item.RootPath, normalized));
            return preference?.Tags is { Count: > 0 } tags
                ? tags.ToArray()
                : Array.Empty<string>();
        }
    }

    public IReadOnlyList<string> SetTags(string rootPath, IEnumerable<string>? tags)
    {
        var normalizedRoot = NormalizeRootPath(rootPath);
        var normalizedTags = GameTagRules.NormalizeTags(tags);
        return UpdateState(state =>
        {
            var preference = state.GamePreferences.FirstOrDefault(item =>
                PathComparers.FileSystemPath.Equals(item.RootPath, normalizedRoot));
            if (preference is null)
            {
                if (normalizedTags.Count == 0)
                {
                    return normalizedTags;
                }

                preference = new GamePreferenceState { RootPath = normalizedRoot };
                state.GamePreferences.Add(preference);
            }

            preference.Tags = [.. normalizedTags];
            if (!LibraryStateStore.HasPersistedPreferenceData(preference))
            {
                state.GamePreferences.Remove(preference);
            }

            return normalizedTags;
        });
    }

    public int ApplyBatchTags(
        IEnumerable<string> rootPaths,
        IEnumerable<string>? addTags,
        IEnumerable<string>? removeTags,
        bool clearExisting)
    {
        ArgumentNullException.ThrowIfNull(rootPaths);
        var normalizedAdd = GameTagRules.NormalizeTags(addTags);
        var removeList = removeTags?.ToArray() ?? [];
        var uniqueRoots = new List<string>();
        var seenRoots = new HashSet<string>(PathComparers.FileSystemPath);
        foreach (var rawRoot in rootPaths)
        {
            var normalizedRoot = NormalizeRootPath(rawRoot);
            if (seenRoots.Add(normalizedRoot))
            {
                uniqueRoots.Add(normalizedRoot);
            }
        }

        if (uniqueRoots.Count == 0)
        {
            return 0;
        }

        lock (_stateLock)
        {
            try
            {
                var modified = 0;
                foreach (var root in uniqueRoots)
                {
                    var preference = _state.GamePreferences.FirstOrDefault(item =>
                        PathComparers.FileSystemPath.Equals(item.RootPath, root));
                    IReadOnlyList<string> existing = preference?.Tags is { Count: > 0 } currentTags
                        ? GameTagRules.NormalizeTagsLenient(currentTags)
                        : Array.Empty<string>();

                    IReadOnlyList<string> updated = clearExisting
                        ? Array.Empty<string>()
                        : existing;
                    if (!clearExisting && removeList.Length > 0)
                    {
                        updated = GameTagRules.RemoveTags(updated, removeList);
                    }

                    if (normalizedAdd.Count > 0)
                    {
                        updated = GameTagRules.AddTags(updated, normalizedAdd);
                    }

                    if (existing.SequenceEqual(updated, StringComparer.Ordinal))
                    {
                        continue;
                    }

                    if (preference is null)
                    {
                        if (updated.Count > 0)
                        {
                            _state.GamePreferences.Add(new GamePreferenceState
                            {
                                RootPath = root,
                                Tags = [.. updated],
                            });
                            modified++;
                        }

                        continue;
                    }

                    preference.Tags = [.. updated];
                    if (!LibraryStateStore.HasPersistedPreferenceData(preference))
                    {
                        _state.GamePreferences.Remove(preference);
                    }

                    modified++;
                }

                SaveWhenChanged(modified > 0);
                return modified;
            }
            catch
            {
                RestoreCommittedState();
                throw;
            }
        }
    }

    public IReadOnlyList<string> GetAllDistinctTags()
    {
        lock (_stateLock)
        {
            var tags = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var preference in _state.GamePreferences)
            {
                if (preference.Tags is not { Count: > 0 })
                {
                    continue;
                }

                foreach (var tag in preference.Tags)
                {
                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        tags.Add(tag);
                    }
                }
            }

            return tags.ToArray();
        }
    }

    public IReadOnlyDictionary<string, int> GetTagCounts()
    {
        lock (_stateLock)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var preference in _state.GamePreferences)
            {
                if (preference.Tags is not { Count: > 0 })
                {
                    continue;
                }

                var perGame = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var tag in preference.Tags)
                {
                    if (string.IsNullOrWhiteSpace(tag) || !perGame.Add(tag))
                    {
                        continue;
                    }

                    counts[tag] = counts.TryGetValue(tag, out var current) ? current + 1 : 1;
                }
            }

            return counts;
        }
    }

    private static string NormalizeRootPath(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath.Trim()));
    }

    public IReadOnlyList<GameHistoryState> GetGameHistory(string rootPath)
    {
        lock (_stateLock)
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            return _state.GameHistory
                .Where(item => PathComparers.FileSystemPath.Equals(item.RootPath, normalized))
                .OrderByDescending(item => item.EventTimeUtc)
                .ToArray();
        }
    }

    public void RecordHistory(
        string rootPath,
        string eventType,
        string assetType = "",
        string version = "",
        string detail = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentNullException.ThrowIfNull(assetType);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(detail);
        RecordHistoryBatch(
        [
            new GameHistoryState
            {
                RootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath)),
                EventTimeUtc = DateTimeOffset.UtcNow,
                EventType = eventType.Trim(),
                AssetType = assetType.Trim(),
                Version = version.Trim(),
                Detail = detail,
            },
        ]);
    }

    public void RecordOperationHistory(IReadOnlyList<OperationResult> results, string eventType)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        if (results.Count == 0) return;
        var entries = results.Select(result => new GameHistoryState
        {
            RootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(result.Game.RootPath)),
            EventTimeUtc = DateTimeOffset.UtcNow,
            EventType = eventType.Trim(),
            AssetType = result.Family.Trim(),
            Version = result.Message.Trim(),
            Detail = result.Target,
        });
        RecordHistoryBatch(entries);
    }

    public void RecordHistoryBatch(IEnumerable<GameHistoryState> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var batch = entries.ToArray();
        if (batch.Length == 0) return;
        var normalizedBatch = LibraryStateStore.NormalizeHistoryEntries(batch);
        lock (_stateLock)
        {
            var combined = normalizedBatch.Concat(_state.GameHistory);
            _store.SaveHistoryInternal(combined, out var historyBytes, out var persistedHistory);
            _state.GameHistory = persistedHistory;
            _committedHistoryBytes = historyBytes;
        }
    }

    public void RemoveGameState(string rootPath)
    {
        lock (_stateLock)
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            var changed = _state.GamePreferences.RemoveAll(item =>
                    PathComparers.FileSystemPath.Equals(item.RootPath, normalized)) > 0;
            changed |= _state.GameHistory.RemoveAll(item =>
                    PathComparers.FileSystemPath.Equals(item.RootPath, normalized)) > 0;
            SaveWhenChanged(changed);
        }
    }

    public void Save()
    {
        lock (_stateLock)
        {
            try
            {
                _store.SaveInternal(
                    _state,
                    out var stateBytes,
                    out var discoveryBytes,
                    out var historyBytes,
                    out var persistedHistory);
                if (_state.GameHistory.Count > LibraryStateStore.MaxHistoryEntries)
                {
                    _state.GameHistory = persistedHistory;
                }

                _committedStateBytes = stateBytes;
                _committedDiscoveryBytes = discoveryBytes;
                _committedHistoryBytes = historyBytes;
            }
            catch
            {
                RestoreCommittedState();
                throw;
            }
        }
    }

    private void RestoreCommittedState()
    {
        var restored = LibraryStateStore.DeserializeState(_committedStateBytes);
        restored.DiscoverySnapshot = LibraryStateStore.DeserializeDiscoverySnapshot(_committedDiscoveryBytes);
        restored.GameHistory = LibraryStateStore.DeserializeHistory(_committedHistoryBytes);
        _state = restored;
    }

    public void ResetLocalData(string? cacheDirectory = null)
    {
        lock (_stateLock)
        {
            new LocalDataResetService(_store, cacheDirectory).Reset();
            ReloadFromDisk();
        }
    }

    private void SaveWhenChanged(bool changed)
    {
        if (changed)
        {
            Save();
        }
    }

    private static string ValidateGameDirectory(string input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input.Trim()));
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException($"Game directory does not exist: {path}");
        }

        if (PathComparers.FileSystemPath.Equals(Path.GetPathRoot(path), path))
        {
            throw new ArgumentException($"Filesystem roots cannot be selected: {path}");
        }

        return path;
    }
}

internal static class PathComparers
{
    internal static StringComparer FileSystemPath { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
}

internal static class PathSafety
{
    internal static bool IsSymbolicLink(string path)
    {
        var info = Directory.Exists(path)
            ? (FileSystemInfo)new DirectoryInfo(path)
            : new FileInfo(path);
        return info.LinkTarget is not null
            || (info.Attributes & FileAttributes.ReparsePoint) != 0;
    }
}
