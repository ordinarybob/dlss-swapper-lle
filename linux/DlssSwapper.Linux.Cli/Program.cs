using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOutputOptions = new()
    {
        WriteIndented = true,
    };

    public static Task<int> Main(string[] args) =>
        RunAsync(
            args,
            includeDefaultSteamRoots: true,
            static () => new DownloadCache());

    internal static async Task<int> RunAsync(
        string[] args,
        bool includeDefaultSteamRoots,
        Func<DownloadCache> createDownloadCache,
        Func<LibraryStateStore>? createStateStore = null,
        Func<HttpClient>? createHttpClient = null,
        Func<bool>? isSteamRunning = null)
    {
        try
        {
            var options = CliParser.Parse(args);
            if (options.Help)
            {
                CliHelp.Write();
                return 0;
            }

            // Experimental explicit-path operations need neither library state nor a download cache.
            if (options.Command == "streamline")
            {
                var allowUntrusted = false;
                Translations? streamlineTranslations = null;
                if (!options.DryRun && options.Operands[0] == "update")
                {
                    // Read trust/language settings only if state exists so dry-run and inspect remain state-free.
                    try
                    {
                        var streamlineStateStore = createStateStore?.Invoke() ?? new LibraryStateStore();
                        if (File.Exists(streamlineStateStore.StatePath))
                        {
                            var streamlineState = new PersistentLibrary(streamlineStateStore).State;
                            allowUntrusted = streamlineState.AllowUntrustedDlls;
                            streamlineTranslations = TryLoadTranslations(streamlineState.Language);
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Console.Error.WriteLine($"warning: Could not read library state for Streamline trust settings: {exception.Message}");
                    }
                }

                var result = StreamlineWorkflow.Execute(
                    options.Paths[0],
                    options.Operands[0],
                    options.PackageDirectory,
                    options.DryRun,
                    verifier: new DllSignatureVerifier(translations: streamlineTranslations),
                    allowUntrusted: allowUntrusted);
                Console.WriteLine(result.Message);
                return result.Success ? 0 : 1;
            }

            var stateStore = createStateStore?.Invoke() ?? new LibraryStateStore();
            if (options.Command == "reset")
            {
                new LocalDataResetService(stateStore).Reset();
                Console.WriteLine("Removed LLE-owned Linux configuration and application cache.");
                Console.WriteLine("SteamLibrary-adjacent artwork cache was preserved.");
                return 0;
            }

            var library = new PersistentLibrary(stateStore);
            if (options.Command == "state")
            {
                return RunState(options, library);
            }

            if (options.Command == "preset")
            {
                return RunPreset(options, library, includeDefaultSteamRoots, isSteamRunning);
            }

            if (options.Command == "tag"
                && options.Operands[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                return RunTagList(options, library);
            }

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            if (library.State.Proxy is { } proxy)
            {
                try
                {
                    HttpClient.DefaultProxy = new System.Net.WebProxy(proxy.Address());
                    var password = proxy.CredentialId is { } id
                        ? await ProxyKeyring.ReadAsync(id, cancellation.Token).ConfigureAwait(false)
                        : null;
                    HttpClient.DefaultProxy = proxy.CreateProxy(password);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Console.Error.WriteLine($"warning: Could not apply proxy settings: {exception.Message}");
                }
            }

            if (options.Command == "catalog")
            {
                return await RunCatalogAsync(
                    options,
                    library,
                    createDownloadCache,
                    createHttpClient,
                    cancellation.Token).ConfigureAwait(false);
            }

            if (options.Command == "tag")
            {
                return RunTag(options, library, includeDefaultSteamRoots, cancellation.Token);
            }

            var discovery = new SteamDiscovery().Discover(new SteamDiscoveryOptions
            {
                AdditionalRoots = options.SteamRoots
                    .Concat(library.State.AdditionalSteamRoots)
                    .Distinct(PathComparers.FileSystemPath)
                    .ToArray(),
                IncludeDefaultRoots = includeDefaultSteamRoots,
            });
            if (options.Command == "discover")
            {
                var filterTags = options.Tags.Count > 0 ? NormalizeTagArguments(options.Tags) : null;
                var filteredDiscovery = filterTags is null
                    ? discovery
                    : discovery with
                    {
                        Games = discovery.Games
                            .Where(game => GameTagRules.MatchesFilter(
                                library.GetTags(game.InstallDirectory),
                                filterTags,
                                includeUntagged: false))
                            .ToArray(),
                    };
                WriteDiscovery(filteredDiscovery);
                var providers = ProviderDiscovery.Discover(library.State, cancellation.Token, includeDefaultSteamRoots);
                WriteWarnings(providers.Warnings);
                foreach (var game in library.Merge(discovery, providers.Games)
                             .Where(game => game.SteamAppId is null
                                 && (filterTags is null
                                     || GameTagRules.MatchesFilter(
                                         library.GetTags(game.RootPath),
                                         filterTags,
                                         includeUntagged: false))))
                {
                    Console.WriteLine($"{game.ProviderIdentity?.Provider.ToString() ?? "Manual"}\t{game.Name}\t{game.RootPath}");
                }

                return 0;
            }


            if (options.Command == "filesystems")
            {
                return RunFilesystems(options, library, discovery, cancellation.Token, includeDefaultSteamRoots);
            }

            WriteWarnings(discovery.Warnings);
            var hasExplicitSelectors = options.AppIds.Count > 0
                || options.Paths.Count > 0
                || options.Roots.Count > 0;
            var selectsLibrary = options.All
                || (!hasExplicitSelectors && (options.Command == "scan" || options.Tags.Count > 0));
            IReadOnlyList<SelectedGame>? libraryGames = null;
            if (selectsLibrary)
            {
                var providers = ProviderDiscovery.Discover(library.State, cancellation.Token, includeDefaultSteamRoots);
                WriteWarnings(providers.Warnings);
                libraryGames = library.Merge(discovery, providers.Games);
            }
            var games = GameSelector.Resolve(options, discovery, libraryGames, library);
            return options.Command switch
            {
                "scan" => RunScan(options, games, library),
                "update" => await RunUpdateAsync(
                    options,
                    games,
                    library,
                    createDownloadCache,
                    cancellation.Token).ConfigureAwait(false),
                "restore" => RunRestore(options, games),
                _ => throw new UsageException($"Unknown command '{options.Command}'."),
            };
        }
        catch (UsageException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            Console.Error.WriteLine("Run with --help for usage.");
            return 2;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Operation cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    private static int RunState(CliOptions options, PersistentLibrary library)
    {
        var action = options.Operands[0].ToLowerInvariant();
        var value = options.Operands.Count > 1 ? options.Operands[1] : null;
        switch (action)
        {
            case "show":
                WriteState(library.State);
                return 0;
            case "add-game":
                Console.WriteLine($"Added manual games: {library.AddManualGames([value!])}");
                return 0;
            case "remove-game":
                Console.WriteLine(library.RemoveManualGame(value!)
                    ? "Removed manual game."
                    : "Manual game was not present.");
                return 0;
            case "restore-steam":
                Console.WriteLine($"Restored Steam games: {library.RestoreSteamGames()}");
                return 0;
            case "restore-providers":
                library.UpdateState(state => state.ExcludedProviderGames = []);
                Console.WriteLine("Cleared launcher-game exclusions. Game files were not changed.");
                return 0;
            case "add-provider-prefix":
            case "remove-provider-prefix":
            case "add-legendary-config":
            case "remove-legendary-config":
            case "add-heroic-config":
            case "remove-heroic-config":
                if (!Path.IsPathFullyQualified(value!)) throw new UsageException("Provider configuration paths must be absolute.");
                var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value!));
                if (action.EndsWith("heroic-config", StringComparison.Ordinal) && new DirectoryInfo(normalized).Name != "heroic")
                    throw new UsageException("Heroic configuration folders must end in heroic.");
                library.UpdateState(state =>
                {
                    var entries = action.EndsWith("provider-prefix", StringComparison.Ordinal)
                        ? state.ProviderWinePrefixes : action.EndsWith("heroic-config", StringComparison.Ordinal)
                            ? state.HeroicConfigDirectories : state.LegendaryConfigDirectories;
                    if (action.StartsWith("add-", StringComparison.Ordinal))
                    {
                        if (!entries.Contains(normalized, PathComparers.FileSystemPath)) entries.Add(normalized);
                    }
                    else entries.RemoveAll(path => PathComparers.FileSystemPath.Equals(path, normalized));
                });
                Console.WriteLine("Saved provider configuration. Launcher and game files were not changed.");
                return 0;
            case "add-lutris-dir":
            case "remove-lutris-dir":
            case "add-bottles-dir":
            case "remove-bottles-dir":
            {
                if (!Path.IsPathFullyQualified(value!))
                {
                    throw new UsageException("Provider configuration paths must be absolute.");
                }

                var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value!));
                var isLutris = action.Contains("lutris", StringComparison.Ordinal);
                var isAdd = action.StartsWith("add-", StringComparison.Ordinal);
                return ChangeStringState(
                    library,
                    state => isLutris ? state.LutrisDirectories : state.BottlesDirectories,
                    normalizedDir,
                    add: isAdd,
                    isLutris ? "Lutris directory" : "Bottles directory");
            }
            case "set-heroic-executable":
                if (!Path.IsPathFullyQualified(value!)) throw new UsageException("Heroic executable path must be absolute.");
                library.UpdateState(state => state.HeroicExecutable = Path.GetFullPath(value!));
                Console.WriteLine("Saved Heroic executable path. Nothing was launched.");
                return 0;
            case "clear-heroic-executable":
                library.UpdateState(state => state.HeroicExecutable = null);
                Console.WriteLine("Heroic will use PATH for native launches.");
                return 0;
            case "add-steam-root":
                return ChangeStringState(
                    library,
                    state => state.AdditionalSteamRoots,
                    NormalizeExistingDirectory(value!),
                    add: true,
                    "Steam root");
            case "remove-steam-root":
                return ChangeStringState(
                    library,
                    state => state.AdditionalSteamRoots,
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(value!)),
                    add: false,
                    "Steam root");
            case "add-pattern":
                value = NormalizePattern(value!, out var addCovered);
                if (addCovered)
                {
                    Console.WriteLine("Fast Scan pattern: unchanged (covered by built-in patterns)");
                    return 0;
                }
                return ChangeStringState(
                    library,
                    state => state.CustomScanPatterns,
                    value!,
                    add: true,
                    "Fast Scan pattern");
            case "remove-pattern":
                value = NormalizePattern(value!, out var removeCovered);
                if (removeCovered)
                {
                    Console.WriteLine("Fast Scan pattern: unchanged (covered by built-in patterns)");
                    return 0;
                }
                return ChangeStringState(
                    library,
                    state => state.CustomScanPatterns,
                    value!,
                    add: false,
                    "Fast Scan pattern");
            default:
                throw new UsageException($"Unknown state action '{action}'.");
        }
    }

    internal static int ChangeStringState(
        PersistentLibrary library,
        Func<LinuxLibraryState, List<string>> selectValues,
        string value,
        bool add,
        string label)
    {
        var changed = library.UpdateState(state =>
        {
            var values = selectValues(state);
            if (!add) return values.RemoveAll(item => PathComparers.FileSystemPath.Equals(item, value)) > 0;
            if (values.Contains(value, PathComparers.FileSystemPath)) return false;
            values.Add(value);
            return true;
        });

        Console.WriteLine($"{label}: {(changed ? (add ? "added" : "removed") : "unchanged")}");
        return 0;
    }

    private static void WriteState(LinuxLibraryState state)
    {
        Console.WriteLine($"Initial Deep Scan complete: {state.HasCompletedInitialDeepScan}");
        Console.WriteLine($"HDD mode: {state.HddMode}");
        Console.WriteLine($"Manual games: {state.ManualGames.Count}");
        foreach (var game in state.ManualGames)
        {
            Console.WriteLine($"  game\t{game.Name}\t{game.RootPath}");
        }

        Console.WriteLine($"Additional Steam roots: {state.AdditionalSteamRoots.Count}");
        foreach (var root in state.AdditionalSteamRoots)
        {
            Console.WriteLine($"  steam-root\t{root}");
        }

        Console.WriteLine($"Custom Fast Scan patterns: {state.CustomScanPatterns.Count}");
        foreach (var pattern in state.CustomScanPatterns)
        {
            Console.WriteLine($"  pattern\t{pattern}");
        }

        Console.WriteLine($"Excluded Steam games: {state.ExcludedSteamAppIds.Count}");
        Console.WriteLine($"Excluded provider identities: {state.ExcludedProviderGames.Count}");
        foreach (var prefix in state.ProviderWinePrefixes) Console.WriteLine($"  provider-prefix\t{prefix}");
        foreach (var directory in state.LegendaryConfigDirectories) Console.WriteLine($"  legendary-config\t{directory}");
        foreach (var directory in state.HeroicConfigDirectories) Console.WriteLine($"  heroic-config\t{directory}");
        Console.WriteLine($"Heroic executable: {state.HeroicExecutable ?? "heroic (PATH)"}");
        foreach (var directory in state.LutrisDirectories) Console.WriteLine($"  lutris-dir\t{directory}");
        foreach (var directory in state.BottlesDirectories) Console.WriteLine($"  bottles-dir\t{directory}");
        Console.WriteLine($"Game DLSS preset overrides: {state.GameDlssPresets.Count}");
    }

    private static int RunPreset(
        CliOptions options,
        PersistentLibrary library,
        bool includeDefaultSteamRoots,
        Func<bool>? isSteamRunning)
    {
        var action = options.Operands[0].ToLowerInvariant();
        if (action == "sync-steam")
        {
            var combinedSteamRoots = options.SteamRoots
                .Concat(library.State.AdditionalSteamRoots)
                .Distinct(PathComparers.FileSystemPath)
                .ToArray();
            var discovery = new SteamDiscovery().Discover(new SteamDiscoveryOptions
            {
                AdditionalRoots = combinedSteamRoots,
                IncludeDefaultRoots = includeDefaultSteamRoots,
            });
            WriteWarnings(discovery.Warnings);

            IReadOnlyList<string>? explicitPaths = !includeDefaultSteamRoots || options.SteamRoots.Count > 0
                ? SteamLaunchOptionsSync.DiscoverLocalConfigPaths(combinedSteamRoots, includeDefaultSteamRoots)
                : null;
            var singleAppId = options.AppIds.Count == 1 ? options.AppIds[0] : null;
            var syncResult = SteamLaunchOptionsSync.Sync(
                library.State,
                discovery.Games,
                dryRun: options.DryRun,
                isSteamRunning: isSteamRunning,
                explicitLocalConfigPaths: explicitPaths,
                singleAppId: singleAppId);
            WriteWarnings(syncResult.Warnings);
            foreach (var detail in syncResult.Details)
            {
                Console.WriteLine(detail);
            }

            Console.WriteLine(
                options.DryRun
                    ? $"Dry run: examined {syncResult.FilesExamined} file(s), would update {syncResult.AppsUpdated} app(s)."
                    : $"Synced Steam Launch Options: examined {syncResult.FilesExamined} file(s), modified {syncResult.FilesModified} file(s), updated {syncResult.AppsUpdated} app(s).");
            return 0;
        }

        var rawTarget = options.Operands[1].Trim();
        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            throw new UsageException("Preset target cannot be empty.");
        }

        var isGlobal = string.Equals(rawTarget, "global", StringComparison.OrdinalIgnoreCase);
        var key = isGlobal
            ? "global"
            : Path.IsPathFullyQualified(rawTarget) || Directory.Exists(rawTarget)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawTarget))
                : rawTarget;

        switch (action)
        {
            case "show":
                WritePresetSummary(key, isGlobal, library.State);
                return 0;
            case "set":
            {
                var hasSr = options.PresetSr is not null;
                var hasRr = options.PresetRr is not null;
                var hasFg = options.PresetFg is not null;
                string? sr = null;
                string? rr = null;
                string? fg = null;
                try
                {
                    if (hasSr) sr = LinuxDlssPresets.Normalize(options.PresetSr, DlssPresetFamily.SuperResolution);
                    if (hasRr) rr = LinuxDlssPresets.Normalize(options.PresetRr, DlssPresetFamily.RayReconstruction);
                    if (hasFg) fg = LinuxDlssPresets.Normalize(options.PresetFg, DlssPresetFamily.FrameGeneration);
                }
                catch (ArgumentException error)
                {
                    throw new UsageException(error.Message);
                }

                library.UpdateState(state =>
                {
                    if (isGlobal)
                    {
                        var global = state.GlobalDlssPresets ?? new DlssPresetSelection();
                        if (hasSr) global.SuperResolution = sr;
                        if (hasRr) global.RayReconstruction = rr;
                        if (hasFg) global.FrameGeneration = fg;
                        state.GlobalDlssPresets = global;
                        return;
                    }

                    var selection = state.GameDlssPresets.TryGetValue(key, out var existing)
                        ? existing.Clone()
                        : new DlssPresetSelection();
                    if (hasSr) selection.SuperResolution = sr;
                    if (hasRr) selection.RayReconstruction = rr;
                    if (hasFg) selection.FrameGeneration = fg;
                    if (selection.IsEmpty && !(selection.AdditionalData?.Count > 0))
                    {
                        state.GameDlssPresets.Remove(key);
                    }
                    else
                    {
                        state.GameDlssPresets[key] = selection;
                    }
                });

                WritePresetSummary(key, isGlobal, library.State);
                return 0;
            }
            case "clear":
                library.UpdateState(state =>
                {
                    if (isGlobal)
                    {
                        state.GlobalDlssPresets = new DlssPresetSelection();
                    }
                    else
                    {
                        state.GameDlssPresets.Remove(key);
                    }
                });
                Console.WriteLine(isGlobal
                    ? "Cleared global DLSS preset overrides."
                    : $"Cleared DLSS preset overrides for {key}.");
                return 0;
            default:
                throw new UsageException($"Unknown preset action '{action}'.");
        }
    }

    private static void WritePresetSummary(string key, bool isGlobal, LinuxLibraryState state)
    {
        var global = state.GlobalDlssPresets;
        if (isGlobal)
        {
            Console.WriteLine("DLSS presets (global):");
            Console.WriteLine($"  SR: {global.SuperResolution ?? "default"}");
            Console.WriteLine($"  RR: {global.RayReconstruction ?? "default"}");
            Console.WriteLine($"  FG: {global.FrameGeneration ?? "default"}");
            var drs = LinuxDlssPresets.BuildDrsSettingsValue(global);
            Console.WriteLine($"  DXVK_NVAPI_DRS_SETTINGS: {drs ?? "(none)"}");
            return;
        }

        var perGame = state.GameDlssPresets.GetValueOrDefault(key);
        var effective = LinuxDlssPresets.ResolveEffective(perGame, global);
        Console.WriteLine($"DLSS presets ({key}):");
        Console.WriteLine($"  SR: {perGame?.SuperResolution ?? "inherit"} (effective: {effective.SuperResolution ?? "default"})");
        Console.WriteLine($"  RR: {perGame?.RayReconstruction ?? "inherit"} (effective: {effective.RayReconstruction ?? "default"})");
        Console.WriteLine($"  FG: {perGame?.FrameGeneration ?? "inherit"} (effective: {effective.FrameGeneration ?? "default"})");
        var effectiveDrs = LinuxDlssPresets.BuildDrsSettingsValue(effective);
        Console.WriteLine($"  DXVK_NVAPI_DRS_SETTINGS: {effectiveDrs ?? "(none)"}");
        var steamOptions = LinuxDlssPresets.BuildSteamLaunchOptions(effective);
        if (steamOptions.Length > 0)
        {
            Console.WriteLine($"  Steam launch options: {steamOptions}");
        }
    }

    private static async Task<int> RunCatalogAsync(
        CliOptions options,
        PersistentLibrary library,
        Func<DownloadCache> createDownloadCache,
        Func<HttpClient>? createHttpClient,
        CancellationToken cancellationToken)
    {
        var action = options.Operands[0].ToLowerInvariant();
        switch (action)
        {
            case "refresh":
            {
                using var http = createHttpClient is not null
                    ? createHttpClient()
                    : CreateDefaultCatalogHttpClient();
                var destination = Path.Combine(library.StateDirectory, "manifest.json");
                var refreshed = await DllCatalogRefresh.FetchAsync(
                    http,
                    destination,
                    cancellationToken,
                    verifySignature: true).ConfigureAwait(false);
                Console.WriteLine(
                    $"Refreshed DLL catalog ({refreshed.GetEntries().Count} eligible release(s)): {destination}");
                return 0;
            }
            case "import":
            {
                var importPaths = options.Operands.Skip(1).Select(Path.GetFullPath).ToArray();
                var catalog = LoadCatalog(options, library);
                catalog.Policy = new DllCatalogPolicy(
                    AllowDebug: library.State.AllowDebugDlls,
                    AllowUntrusted: library.State.AllowUntrustedDlls);
                using var cache = createDownloadCache();
                var translations = TryLoadTranslations(library.State.Language);
                var workflow = new DllImportWorkflow(
                    catalog,
                    cache,
                    library,
                    signatureVerifier: new DllSignatureVerifier(translations: translations),
                    translations: translations);
                var results = await DllImportSources.ReadAsync(
                    importPaths,
                    workflow.ImportAsync,
                    cancellationToken,
                    translations).ConfigureAwait(false);
                Console.WriteLine(DllImportSources.Describe(results, translations));
                return results.All(result => result.Success) ? 0 : 1;
            }
            default:
                throw new UsageException($"Unknown catalog action '{action}'. Use refresh or import.");
        }
    }

    private static HttpClient CreateDefaultCatalogHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DLSS-Swapper-LLE-Linux-CLI");
        return client;
    }

    private static int RunTagList(CliOptions options, PersistentLibrary library)
    {
        var counts = library.GetTagCounts();
        if (options.Json)
        {
            var payload = counts.Select(pair => new { tag = pair.Key, count = pair.Value }).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOutputOptions));
            return 0;
        }

        if (counts.Count == 0)
        {
            Console.WriteLine("No tags found.");
            return 0;
        }

        Console.WriteLine($"Tags: {counts.Count}");
        foreach (var (tag, count) in counts)
        {
            Console.WriteLine($"{tag}\t{count}");
        }

        return 0;
    }

    private static int RunTag(
        CliOptions options,
        PersistentLibrary library,
        bool includeDefaultSteamRoots,
        CancellationToken cancellationToken)
    {
        var action = options.Operands[0].ToLowerInvariant();
        var hasExplicitSelectors = options.AppIds.Count > 0
            || options.Paths.Count > 0
            || options.Roots.Count > 0;
        var hasSelectorFlags = hasExplicitSelectors
            || options.Tags.Count > 0
            || options.All;

        string[] tagArgs = [];
        if (!hasSelectorFlags)
        {
            options.Paths.Add(options.Operands[1]);
            hasExplicitSelectors = true;
            if (action is "add" or "remove")
            {
                tagArgs = options.Operands.Skip(2).ToArray();
            }
        }
        else if (action is "add" or "remove")
        {
            tagArgs = options.Operands.Skip(1).ToArray();
        }

        var needsDiscovery = options.All || options.AppIds.Count > 0 || options.Tags.Count > 0;
        var discovery = needsDiscovery
            ? new SteamDiscovery().Discover(new SteamDiscoveryOptions
            {
                AdditionalRoots = options.SteamRoots
                    .Concat(library.State.AdditionalSteamRoots)
                    .Distinct(PathComparers.FileSystemPath)
                    .ToArray(),
                IncludeDefaultRoots = includeDefaultSteamRoots,
            })
            : new SteamDiscoveryResult([], []);
        WriteWarnings(discovery.Warnings);

        var selectsLibrary = options.All || (!hasExplicitSelectors && options.Tags.Count > 0);
        IReadOnlyList<SelectedGame>? libraryGames = null;
        if (selectsLibrary)
        {
            var providers = ProviderDiscovery.Discover(library.State, cancellationToken, includeDefaultSteamRoots);
            WriteWarnings(providers.Warnings);
            libraryGames = library.Merge(discovery, providers.Games);
        }

        var games = GameSelector.Resolve(options, discovery, libraryGames, library);
        switch (action)
        {
            case "show":
                if (options.Json)
                {
                    var payload = games.Select(game => new
                    {
                        name = game.Name,
                        rootPath = game.RootPath,
                        tags = library.GetTags(game.RootPath),
                    }).ToArray();
                    Console.WriteLine(JsonSerializer.Serialize(payload, JsonOutputOptions));
                    return 0;
                }

                foreach (var game in games)
                {
                    var tags = library.GetTags(game.RootPath);
                    var display = tags.Count == 0 ? "(none)" : string.Join(", ", tags);
                    Console.WriteLine($"{game.Name}\t{game.RootPath}\t{display}");
                }

                return 0;

            case "add":
            {
                var normalizedAdd = NormalizeTagArguments(tagArgs);
                var modified = ApplyBatchTagsOrUsage(
                    library,
                    games.Select(game => game.RootPath),
                    addTags: normalizedAdd,
                    removeTags: null,
                    clearExisting: false);
                Console.WriteLine($"Updated tags on {modified} of {games.Count} game(s).");
                return 0;
            }

            case "remove":
            {
                var normalizedRemove = NormalizeTagArguments(tagArgs);
                var modified = ApplyBatchTagsOrUsage(
                    library,
                    games.Select(game => game.RootPath),
                    addTags: null,
                    removeTags: normalizedRemove,
                    clearExisting: false);
                Console.WriteLine($"Updated tags on {modified} of {games.Count} game(s).");
                return 0;
            }

            case "clear":
            {
                var modified = ApplyBatchTagsOrUsage(
                    library,
                    games.Select(game => game.RootPath),
                    addTags: null,
                    removeTags: null,
                    clearExisting: true);
                Console.WriteLine($"Cleared tags on {modified} of {games.Count} game(s).");
                return 0;
            }

            default:
                throw new UsageException($"Unknown tag action '{action}'. Use list, show, add, remove, or clear.");
        }
    }

    private static IReadOnlyList<string> NormalizeTagArguments(IEnumerable<string> rawTags)
    {
        try
        {
            var list = rawTags.ToArray();
            if (list.Any(raw => GameTagRules.NormalizeTag(raw) is null))
            {
                throw new UsageException("Tag values cannot be empty.");
            }

            return GameTagRules.NormalizeTags(list);
        }
        catch (ArgumentException exception)
        {
            throw new UsageException(exception.Message);
        }
    }

    private static int ApplyBatchTagsOrUsage(
        PersistentLibrary library,
        IEnumerable<string> rootPaths,
        IEnumerable<string>? addTags,
        IEnumerable<string>? removeTags,
        bool clearExisting)
    {
        try
        {
            return library.ApplyBatchTags(rootPaths, addTags, removeTags, clearExisting);
        }
        catch (ArgumentException exception)
        {
            throw new UsageException(exception.Message);
        }
    }

    private static int RunFilesystems(
        CliOptions options,
        PersistentLibrary library,
        SteamDiscoveryResult discovery,
        CancellationToken token,
        bool includeDefaults)
    {
        var paths = new List<string>();
        if (options.Paths.Count > 0 || options.Roots.Count > 0)
        {
            paths.AddRange(options.Paths.Select(NormalizeExistingDirectory));
            foreach (var root in options.Roots.Select(NormalizeExistingDirectory))
            {
                paths.AddRange(Directory.EnumerateDirectories(root));
            }

            paths.AddRange(options.SteamRoots.Select(NormalizeExistingDirectory));
        }
        else
        {
            var providers = ProviderDiscovery.Discover(library.State, token, includeDefaults);
            WriteWarnings(providers.Warnings);
            paths.AddRange(library.Merge(discovery, providers.Games).Select(game => game.RootPath));
            paths.AddRange(library.State.AdditionalSteamRoots);
            paths.AddRange(options.SteamRoots.Select(NormalizeExistingDirectory));
        }

        var filesystems = FilesystemInspector.InspectPaths(paths)
            .GroupBy(item => (item.MountPoint, item.Type))
            .Select(group => group.First())
            .OrderBy(item => item.MountPoint, StringComparer.Ordinal)
            .ToArray();
        Console.WriteLine($"Library filesystems: {filesystems.Length}");
        foreach (var filesystem in filesystems)
        {
            Console.WriteLine($"{filesystem.Type}\t{filesystem.MountPoint}\t{filesystem.Path}");
            if (filesystem.Warning is not null)
            {
                Console.Error.WriteLine($"warning: {filesystem.Warning}");
            }
        }

        return 0;
    }

    private static string NormalizeExistingDirectory(string input)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (!Directory.Exists(path))
        {
            throw new UsageException($"Directory does not exist: {path}");
        }

        if (PathComparers.FileSystemPath.Equals(path, Path.GetPathRoot(path)))
        {
            throw new UsageException($"Filesystem roots cannot be selected: {path}");
        }

        return path;
    }

    private static string NormalizePattern(string input, out bool coveredByBuiltIn)
    {
        if (!FastScanPatternIndex.TryNormalizePattern(input, out var normalized))
        {
            throw new UsageException("Invalid Fast Scan pattern.");
        }

        var reduced = FastScanPatternIndex.NormalizeCustomPatterns([normalized]);
        coveredByBuiltIn = reduced.Count == 0;
        return coveredByBuiltIn ? normalized : reduced[0];
    }

    private static void WriteDiscovery(SteamDiscoveryResult discovery)
    {
        Console.WriteLine($"Steam games: {discovery.Games.Count}");
        foreach (var game in discovery.Games)
        {
            Console.WriteLine($"{game.AppId}\t{game.Name}\t{game.InstallDirectory}");
        }

        WriteWarnings(discovery.Warnings);
    }

    private static int RunScan(
        CliOptions options,
        IReadOnlyList<SelectedGame> games,
        PersistentLibrary library)
    {
        var catalog = LoadCatalog(options, library);
        var scanner = new DllScanner();
        var detectedCount = 0;
        foreach (var game in games)
        {
            var scan = scanner.Scan(game, catalog);
            Console.WriteLine($"{game.Name} [{game.RootPath}]");
            foreach (var dll in scan.Dlls)
            {
                var family = DllTypes.Get(dll.Type);
                Console.WriteLine(
                    $"  {family.ManifestKey}\t{dll.Version}\t{dll.Md5}\t{dll.RelativePath}");
                detectedCount++;
            }

            if (scan.Dlls.Count == 0)
            {
                Console.WriteLine("  No supported DLLs detected.");
            }

            WriteWarnings(scan.Warnings);
        }

        Console.WriteLine($"Detected DLLs: {detectedCount}");
        return 0;
    }

    private static async Task<int> RunUpdateAsync(
        CliOptions options,
        IReadOnlyList<SelectedGame> games,
        PersistentLibrary library,
        Func<DownloadCache> createDownloadCache,
        CancellationToken cancellationToken)
    {
        var catalog = LoadCatalog(options, library);
        var candidates = CandidateSelector.Resolve(options, catalog);
        var scanner = new DllScanner();
        var scans = games.Select(game => scanner.Scan(game, catalog)).ToArray();
        foreach (var scan in scans)
        {
            WriteWarnings(scan.Warnings);
        }

        var plan = new UpdatePlanner().Plan(scans, candidates);
        WriteUpdatePlan(plan);
        if (options.DryRun)
        {
            Console.WriteLine("DRY RUN: no files were downloaded or written.");
            return 0;
        }

        using var cache = createDownloadCache();
        var translations = TryLoadTranslations(library.State.Language);
        var results = await DllOperations.ApplyUpdatesAsync(
            plan,
            cache,
            cancellationToken,
            verifier: new DllSignatureVerifier(translations: translations),
            allowUntrusted: library.State.AllowUntrustedDlls).ConfigureAwait(false);
        WriteResults(results);
        return results.Any(result => !result.Success) ? 1 : 0;
    }

    private static Translations? TryLoadTranslations(string? language)
    {
        try
        {
            var directory = Path.Combine(AppContext.BaseDirectory, "Translations");
            return File.Exists(Path.Combine(directory, "en-US", "Resources.resw"))
                ? new Translations(language, directory)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
    }

    private static DllCatalog LoadCatalog(CliOptions options, PersistentLibrary library)
    {
        var savedCatalog = Path.Combine(library.StateDirectory, "manifest.json");
        var catalog = options.ManifestPath is not null
            ? DllCatalog.Load(ResolveManifestPath(options), verifySignature: false)
            : LibraryStartup.LoadVerifiedCatalog(savedCatalog, ResolveManifestPath(options));
        foreach (var entry in library.State.ImportedDlls ?? []) catalog.AddImported(entry);
        // Catalog eligibility defaults remain unchanged here; catalog import applies GUI trust/debug flags,
        // and update/streamline update read AllowUntrustedDlls for Authenticode signature checks.
        return catalog;
    }

    private static int RunRestore(
        CliOptions options,
        IReadOnlyList<SelectedGame> games)
    {
        var familyFilter = CandidateSelector.ResolveFamilyFilter(options.Families);
        var scanner = new DllScanner();
        var restoreWarnings = new List<string>();
        var plan = games
            .SelectMany(game =>
            {
                var items = scanner.PlanRestore(game, out var warnings);
                restoreWarnings.AddRange(warnings);
                return items;
            })
            .Where(item => familyFilter.Count == 0 || familyFilter.Contains(item.Family.Type))
            .ToArray();
        Console.WriteLine($"Restore targets: {plan.Length}");
        foreach (var warning in restoreWarnings) Console.Error.WriteLine($"WARNING: {warning}");
        foreach (var item in plan)
        {
            Console.WriteLine(
                $"  {item.Game.Name}\t{item.Family.ManifestKey}\t{item.RelativeTargetPath}");
        }

        if (options.DryRun)
        {
            Console.WriteLine("DRY RUN: no files were written.");
            return 0;
        }

        var results = DllOperations.ApplyRestores(plan);
        WriteResults(results);
        return results.Any(result => !result.Success) ? 1 : 0;
    }

    private static string ResolveManifestPath(CliOptions options)
    {
        var path = options.ManifestPath
            ?? Path.Combine(AppContext.BaseDirectory, "Assets", "static_manifest.json");
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            throw new UsageException($"Manifest does not exist: {path}");
        }

        return path;
    }

    private static void WriteUpdatePlan(IReadOnlyList<UpdatePlanItem> plan)
    {
        var ready = plan.Count(item => item.Status == UpdatePlanStatus.Ready);
        var current = plan.Count(item => item.Status == UpdatePlanStatus.AlreadyCurrent);
        var skipped = plan.Count(item => item.Status == UpdatePlanStatus.Skipped);
        Console.WriteLine(
            $"Plan: {ready} update(s), {current} already current, {skipped} skipped.");
        foreach (var item in plan)
        {
            var status = item.Status switch
            {
                UpdatePlanStatus.Ready => "UPDATE",
                UpdatePlanStatus.AlreadyCurrent => "CURRENT",
                UpdatePlanStatus.Skipped => "SKIP",
                _ => throw new InvalidOperationException("Unknown plan status."),
            };
            Console.WriteLine(
                $"  {status}\t{item.Game.Name}\t{item.Family.ManifestKey}\t{item.Candidate.Version}\t{item.Message}");
        }
    }

    private static void WriteResults(IReadOnlyList<OperationResult> results)
    {
        foreach (var result in results)
        {
            Console.WriteLine(
                $"  {(result.Success ? "OK" : "ERROR")}\t{result.Game.Name}\t{result.Family}\t{result.Target}\t{result.Message}");
        }

        Console.WriteLine(
            $"Results: {results.Count(result => result.Success)} succeeded, "
            + $"{results.Count(result => !result.Success)} failed.");
    }

    private static void WriteWarnings(IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
        {
            Console.Error.WriteLine($"warning: {warning}");
        }
    }
}
