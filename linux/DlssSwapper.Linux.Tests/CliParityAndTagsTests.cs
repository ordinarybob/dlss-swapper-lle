using System.IO.Compression;
using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

[Collection("ProcessState")]
public sealed class CliParityAndTagsTests
{
    [Fact]
    public async Task CliState_AddAndRemoveLutrisAndBottlesDirectories()
    {
        using var temp = new TemporaryDirectory("lle-cli-lutris-bottles-");
        var stateDir = Path.Combine(temp.Path, "state");
        var lutrisDir = Path.Combine(temp.Path, "lutris-data");
        var bottlesDir = Path.Combine(temp.Path, "bottles-data");
        Func<LibraryStateStore> createStore = () => new LibraryStateStore(stateDir);

        var (addLutrisCode, _, _) = await RunCliAsync(["state", "add-lutris-dir", lutrisDir], createStore);
        var (addBottlesCode, _, _) = await RunCliAsync(["state", "add-bottles-dir", bottlesDir], createStore);
        var (relativeLutrisCode, _, _) = await RunCliAsync(["state", "add-lutris-dir", "relative/lutris"], createStore);
        var (relativeBottlesCode, _, _) = await RunCliAsync(["state", "add-bottles-dir", "relative/bottles"], createStore);

        Assert.Equal(0, addLutrisCode);
        Assert.Equal(0, addBottlesCode);
        Assert.Equal(2, relativeLutrisCode);
        Assert.Equal(2, relativeBottlesCode);

        var loaded = createStore().Load();
        Assert.Equal(new[] { lutrisDir }, loaded.LutrisDirectories);
        Assert.Equal(new[] { bottlesDir }, loaded.BottlesDirectories);

        var (removeLutrisCode, _, _) = await RunCliAsync(["state", "remove-lutris-dir", lutrisDir], createStore);
        var (removeBottlesCode, _, _) = await RunCliAsync(["state", "remove-bottles-dir", bottlesDir], createStore);
        Assert.Equal(0, removeLutrisCode);
        Assert.Equal(0, removeBottlesCode);

        loaded = createStore().Load();
        Assert.Empty(loaded.LutrisDirectories);
        Assert.Empty(loaded.BottlesDirectories);
    }

    [Fact]
    public async Task CliTags_AddRemoveClearListShow_AndFilterDiscoverAndScan()
    {
        using var temp = new TemporaryDirectory("lle-cli-tags-");
        var stateDir = Path.Combine(temp.Path, "state");
        var alphaDir = Directory.CreateDirectory(Path.Combine(temp.Path, "AlphaGame")).FullName;
        var betaDir = Directory.CreateDirectory(Path.Combine(temp.Path, "BetaGame")).FullName;
        var dllBytes = ProtonNgxModelDiscoveryTests.BuildNgxPe64Dll("NVIDIA Deep Learning SuperSampling", "3.7.0.0");
        File.WriteAllBytes(Path.Combine(alphaDir, "nvngx_dlss.dll"), dllBytes);
        File.WriteAllBytes(Path.Combine(betaDir, "nvngx_dlss.dll"), dllBytes);
        var manifestPath = TestSupport.WriteManifest(temp.Path, dllBytes);
        Func<LibraryStateStore> createStore = () => new LibraryStateStore(stateDir);

        Assert.Equal(0, (await RunCliAsync(["state", "add-game", alphaDir], createStore)).ExitCode);
        Assert.Equal(0, (await RunCliAsync(["state", "add-game", betaDir], createStore)).ExitCode);

        // Single-game tag add
        var (addSingleCode, _, _) = await RunCliAsync(["tag", "add", alphaDir, "RPG", "Co-op"], createStore);
        Assert.Equal(0, addSingleCode);

        // Batch tag add across both games
        var (addBatchCode, _, _) = await RunCliAsync(
            ["tag", "add", "--path", alphaDir, "--path", betaDir, "Action"],
            createStore);
        Assert.Equal(0, addBatchCode);

        // Tag show (--json)
        var (showCode, showOut, _) = await RunCliAsync(["tag", "show", "--path", alphaDir, "--json"], createStore);
        Assert.Equal(0, showCode);
        using (var doc = JsonDocument.Parse(showOut))
        {
            var item = Assert.Single(doc.RootElement.EnumerateArray());
            var tags = item.GetProperty("tags").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Equal(new[] { "Action", "Co-op", "RPG" }, tags);
        }

        // Tag list (--json)
        var (listCode, listOut, _) = await RunCliAsync(["tag", "list", "--json"], createStore);
        Assert.Equal(0, listCode);
        using (var doc = JsonDocument.Parse(listOut))
        {
            var counts = doc.RootElement.EnumerateArray()
                .ToDictionary(e => e.GetProperty("tag").GetString()!, e => e.GetProperty("count").GetInt32());
            Assert.Equal(2, counts["Action"]);
            Assert.Equal(1, counts["Co-op"]);
            Assert.Equal(1, counts["RPG"]);
        }

        // --tag filter on discover and scan
        var (discoverCode, discoverOut, _) = await RunCliAsync(["discover", "--tag", "RPG"], createStore);
        Assert.Equal(0, discoverCode);
        Assert.Contains("AlphaGame", discoverOut, StringComparison.Ordinal);
        Assert.DoesNotContain("BetaGame", discoverOut, StringComparison.Ordinal);

        var (scanCode, scanOut, _) = await RunCliAsync(
            ["scan", "--tag", "RPG", "--manifest", manifestPath],
            createStore);
        Assert.Equal(0, scanCode);
        Assert.Contains("AlphaGame", scanOut, StringComparison.Ordinal);
        Assert.DoesNotContain("BetaGame", scanOut, StringComparison.Ordinal);

        // Tag remove & clear
        var (removeCode, _, _) = await RunCliAsync(["tag", "remove", "--path", alphaDir, "Co-op"], createStore);
        Assert.Equal(0, removeCode);
        Assert.Equal(new[] { "Action", "RPG" }, new PersistentLibrary(createStore()).GetTags(alphaDir));

        var (clearCode, _, _) = await RunCliAsync(["tag", "clear", "--path", betaDir], createStore);
        Assert.Equal(0, clearCode);
        Assert.Empty(new PersistentLibrary(createStore()).GetTags(betaDir));
    }

    [Fact]
    public async Task CliPresetSyncSteam_DryRunLiveWriteAndSteamRunningRefusal()
    {
        using var temp = new TemporaryDirectory("lle-cli-sync-steam-");
        var stateDir = Path.Combine(temp.Path, "state");
        var steamRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "SteamRoot")).FullName;
        var steamApps = Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps")).FullName;
        Directory.CreateDirectory(Path.Combine(steamApps, "common", "CyberFixture"));
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_1091500.acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\t\"1091500\"\n\t\"name\"\t\t\"CyberFixture\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"CyberFixture\"\n}\n");

        var configDir = Directory.CreateDirectory(Path.Combine(steamRoot, "userdata", "777", "config")).FullName;
        var vdfPath = Path.Combine(configDir, "localconfig.vdf");
        var originalVdf =
            "\"UserLocalConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n\t\t\t\t\t\"1091500\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1\"\n\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n";
        File.WriteAllText(vdfPath, originalVdf);
        Func<LibraryStateStore> createStore = () => new LibraryStateStore(stateDir);

        Assert.Equal(0, (await RunCliAsync(["preset", "set", "global", "--sr", "k"], createStore)).ExitCode);

        // Dry run does not write files.
        var (dryCode, dryOut, _) = await RunCliAsync(
            ["preset", "sync-steam", "--steam-root", steamRoot, "--dry-run"],
            createStore,
            isSteamRunning: () => false);
        Assert.Equal(0, dryCode);
        Assert.Contains("Dry run", dryOut, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalVdf, File.ReadAllText(vdfPath));
        Assert.False(File.Exists(vdfPath + ".lle-bak"));

        // Live sync refuses when Steam is running.
        var (refusedCode, _, refusedErr) = await RunCliAsync(
            ["preset", "sync-steam", "--steam-root", steamRoot],
            createStore,
            isSteamRunning: () => true);
        Assert.Equal(1, refusedCode);
        Assert.Contains("Steam is currently running", refusedErr, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalVdf, File.ReadAllText(vdfPath));
        Assert.False(File.Exists(vdfPath + ".lle-bak"));

        // Live sync writes localconfig.vdf and creates .lle-bak when Steam is closed.
        var (syncCode, syncOut, _) = await RunCliAsync(
            ["preset", "sync-steam", "--steam-root", steamRoot],
            createStore,
            isSteamRunning: () => false);
        Assert.Equal(0, syncCode);
        Assert.Contains("modified 1 file(s)", syncOut, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(vdfPath + ".lle-bak"));
        Assert.Equal(originalVdf, File.ReadAllText(vdfPath + ".lle-bak"));
        Assert.Contains("NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_k", File.ReadAllText(vdfPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliCatalogImport_ImportsFixtureDllAndZipIntoStateAndCache()
    {
        using var temp = new TemporaryDirectory("lle-cli-catalog-import-");
        var stateDir = Path.Combine(temp.Path, "state");
        var cacheDir = Path.Combine(temp.Path, "cache");
        Func<LibraryStateStore> createStore = () => new LibraryStateStore(stateDir);

        // Allow untrusted synthetic PE fixtures for offline unit test.
        var library = new PersistentLibrary(createStore());
        library.UpdateState(state => state.AllowUntrustedDlls = true);

        var dlssBytes = ProtonNgxModelDiscoveryTests.BuildNgxPe64Dll("NVIDIA Deep Learning SuperSampling", "3.7.10.0");
        var xessBytes = ProtonNgxModelDiscoveryTests.BuildNgxPe64Dll("Intel XeSS", "1.3.1.0");
        var dllPath = Path.Combine(temp.Path, "nvngx_dlss.dll");
        File.WriteAllBytes(dllPath, dlssBytes);

        var zipPath = Path.Combine(temp.Path, "xess_fixture.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("bin/libxess.dll");
            using var entryStream = entry.Open();
            entryStream.Write(xessBytes);
        }

        var emptyManifestPath = Path.Combine(temp.Path, "empty_manifest.json");
        File.WriteAllText(
            emptyManifestPath,
            JsonSerializer.Serialize(DllTypes.All.ToDictionary(family => family.ManifestKey, _ => Array.Empty<object>())));

        var (exitCode, stdout, stderr) = await RunCliAsync(
            ["catalog", "import", dllPath, zipPath, "--manifest", emptyManifestPath],
            createStore,
            createCache: () => new DownloadCache(cacheRoot: cacheDir));

        Assert.True(exitCode == 0, $"catalog import failed: stdout={stdout} stderr={stderr}");
        var reloaded = createStore().Load();
        Assert.Equal(2, reloaded.ImportedDlls.Count);
        Assert.Contains(reloaded.ImportedDlls, entry => entry.Type == DllType.Dlss && entry.Version == "3.7.10.0");
        Assert.Contains(reloaded.ImportedDlls, entry => entry.Type == DllType.XeSs && entry.Version == "1.3.1.0");

        using var cache = new DownloadCache(cacheRoot: cacheDir);
        Assert.All(reloaded.ImportedDlls, entry => Assert.True(cache.IsCached(entry)));
    }

    [Fact]
    public void GameTriageFilter_EvaluatesBackupsUpdatesFamiliesTagsAndCombinedCriteria()
    {
        using var temp = new TemporaryDirectory("lle-triage-filter-");
        var gameRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "TriageGame")).FullName;
        var dllPath = Path.Combine(gameRoot, "nvngx_dlss.dll");
        var slPath = Path.Combine(gameRoot, "sl.interposer.dll");
        File.WriteAllBytes(dllPath, "dlss-bytes"u8.ToArray());
        File.WriteAllBytes(slPath, "sl-bytes"u8.ToArray());

        var manifestPath = Path.Combine(temp.Path, "manifest.json");
        var manifest = DllTypes.All.ToDictionary(family => family.ManifestKey, _ => Array.Empty<object>());
        manifest["dlss"] =
        [
            new Dictionary<string, object?>
            {
                ["version"] = "3.8.10.0",
                ["version_number"] = 300080010UL,
                ["md5_hash"] = TestSupport.HashOf("latest-dlss"),
                ["zip_md5_hash"] = new string('0', 32),
                ["download_url"] = "https://example.invalid/dlss.zip",
                ["file_size"] = 11,
                ["zip_file_size"] = 1,
                ["is_signature_valid"] = true,
                ["is_dev_file"] = false,
            },
        ];
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest));
        var catalog = DllCatalog.Load(manifestPath);

        var game = new SelectedGame("TriageGame", gameRoot, null);
        var outdatedScan = new ScanResult(
            game,
            [new DetectedDll(DllType.Dlss, dllPath, "nvngx_dlss.dll", TestSupport.HashOf("dlss-bytes"), "3.5.0.0")],
            [])
        {
            StreamlineFiles = [slPath],
        };
        var currentScan = new ScanResult(
            game,
            [new DetectedDll(DllType.Dlss, dllPath, "nvngx_dlss.dll", TestSupport.HashOf("latest-dlss"), "3.8.10.0")],
            []);
        var unknownScan = new ScanResult(
            game,
            [new DetectedDll(DllType.Dlss, dllPath, "nvngx_dlss.dll", string.Empty, "unknown")],
            []);

        // HasUpdatesAvailable
        Assert.True(GameTriageFilter.HasUpdatesAvailable(outdatedScan, catalog));
        Assert.False(GameTriageFilter.HasUpdatesAvailable(currentScan, catalog));
        Assert.False(GameTriageFilter.HasUpdatesAvailable(unknownScan, catalog));
        Assert.False(GameTriageFilter.HasUpdatesAvailable(null, catalog));
        Assert.False(GameTriageFilter.HasUpdatesAvailable(outdatedScan, null));

        // HasBackups
        Assert.False(GameTriageFilter.HasBackups(outdatedScan, gameRoot));
        File.WriteAllBytes(slPath + ".dlsss", "sl-orig"u8.ToArray());
        Assert.True(GameTriageFilter.HasBackups(outdatedScan, gameRoot));
        Assert.True(GameTriageFilter.HasBackups(null, gameRoot));
        File.Delete(slPath + ".dlsss");
        File.WriteAllBytes(dllPath + ".dlsss", "dlss-orig"u8.ToArray());
        Assert.True(GameTriageFilter.HasBackups(outdatedScan, gameRoot));

        // MatchesFamilies
        Assert.True(GameTriageFilter.MatchesFamilies(outdatedScan, null));
        Assert.True(GameTriageFilter.MatchesFamilies(outdatedScan, new HashSet<string> { "dlss" }));
        Assert.True(GameTriageFilter.MatchesFamilies(outdatedScan, new HashSet<string> { "streamline" }));
        Assert.False(GameTriageFilter.MatchesFamilies(outdatedScan, new HashSet<string> { "fsr31", "xess" }));
        Assert.False(GameTriageFilter.MatchesFamilies(null, new HashSet<string> { "dlss" }));

        // Combined Matches (tags, untagged, outdated, modified, family)
        var tags = new[] { "Action", "RPG" };
        Assert.True(GameTriageFilter.Matches(outdatedScan, gameRoot, tags, catalog, new GameTriageCriteria()));
        Assert.True(GameTriageFilter.Matches(
            outdatedScan,
            gameRoot,
            tags,
            catalog,
            new GameTriageCriteria(
                OnlyOutdated: true,
                OnlyModified: true,
                Families: new HashSet<string> { "dlss" },
                SelectedTags: ["rpg"],
                IncludeUntagged: false)));
        Assert.False(GameTriageFilter.Matches(
            outdatedScan,
            gameRoot,
            tags,
            catalog,
            new GameTriageCriteria(IncludeUntagged: true)));
        Assert.True(GameTriageFilter.Matches(
            outdatedScan,
            gameRoot,
            Array.Empty<string>(),
            catalog,
            new GameTriageCriteria(IncludeUntagged: true)));
        Assert.False(GameTriageFilter.Matches(
            currentScan,
            gameRoot,
            tags,
            catalog,
            new GameTriageCriteria(OnlyOutdated: true)));
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCliAsync(
        string[] args,
        Func<LibraryStateStore> createStore,
        Func<DownloadCache>? createCache = null,
        Func<bool>? isSteamRunning = null)
    {
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var exitCode = await DlssSwapper.Linux.Cli.Program.RunAsync(
                args,
                includeDefaultSteamRoots: false,
                createCache ?? (static () => throw new InvalidOperationException("Unexpected DownloadCache creation.")),
                createStateStore: createStore,
                isSteamRunning: isSteamRunning);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}
