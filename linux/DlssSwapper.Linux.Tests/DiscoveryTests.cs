using System.Text.Json;
using DlssSwapper.Linux.Cli;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class DiscoveryTests
{
    [Fact]
    public void SteamDiscovery_VdfAcfAndSymlinkEscape()
    {
        using var temporary = new TemporaryDirectory();
        var steamRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Steam")).FullName;
        var steamApps = Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps")).FullName;
        var libraryRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Library")).FullName;
        var librarySteamApps = Directory.CreateDirectory(Path.Combine(libraryRoot, "steamapps")).FullName;
        var gamePath = Directory.CreateDirectory(Path.Combine(librarySteamApps, "common", "Fixture Game")).FullName;
        var escapedLinkCreated = false;
        var externalGames = Directory.CreateDirectory(Path.Combine(temporary.Path, "ExternalGames")).FullName;
        Directory.CreateDirectory(Path.Combine(externalGames, "Escaped Game"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(librarySteamApps, "common", "Escape"), externalGames);
            escapedLinkCreated = true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            // Linux runs exercise the escape fixture; restricted hosts may skip it.
        }

        File.WriteAllText(
            Path.Combine(steamApps, "libraryfolders.vdf"),
            $$"""
              "libraryfolders"
              {
                "0"
                {
                  "path" "{{TestSupport.EscapeVdf(libraryRoot)}}"
                }
              }
              """);
        File.WriteAllText(
            Path.Combine(librarySteamApps, "appmanifest_4242.acf"),
            """
            "AppState"
            {
              "appid" "4242"
              "name" "Fixture Game"
              "installdir" "Fixture Game"
              "StateFlags" "4"
            }
            """);
        File.WriteAllText(
            Path.Combine(librarySteamApps, "appmanifest_4444.acf"),
            """
            "AppState"
            {
              "appid" "4444"
              "name" "Common Root"
              "installdir" "."
              "StateFlags" "4"
            }
            """);
        if (escapedLinkCreated)
        {
            File.WriteAllText(
                Path.Combine(librarySteamApps, "appmanifest_4343.acf"),
                """
                "AppState"
                {
                  "appid" "4343"
                  "name" "Escaped Game"
                  "installdir" "Escape/Escaped Game"
                  "StateFlags" "4"
                }
                """);
        }

        var result = new SteamDiscovery().Discover(new SteamDiscoveryOptions
        {
            AdditionalRoots = [steamRoot],
            IncludeDefaultRoots = false,
            HomeDirectory = temporary.Path,
            XdgDataHome = Path.Combine(temporary.Path, "xdg"),
        });
        Assert.True(result.Games.Count == 1, $"Steam fixture game count: expected 1, got {result.Games.Count}; warnings: {string.Join(" | ", result.Warnings)}");
        var game = result.Games[0];
        Assert.True(
            result.Sources.Any(source => source.Path == Path.GetFullPath(libraryRoot) && source.State == DiscoverySourceState.Partial),
            "Steam invalid manifest did not mark its library partial");
        var emptyLibrary = Directory.CreateDirectory(Path.Combine(temporary.Path, "empty-library")).FullName;
        Directory.CreateDirectory(Path.Combine(emptyLibrary, "steamapps"));
        var absentLibrary = Path.Combine(temporary.Path, "absent-library");
        var sourceStates = new SteamDiscovery().Discover(new SteamDiscoveryOptions
            { AdditionalRoots = [emptyLibrary, absentLibrary], IncludeDefaultRoots = false }).Sources;
        Assert.True(
            sourceStates.Any(source => source.Path == emptyLibrary && source.State == DiscoverySourceState.Complete)
            && sourceStates.Any(source => source.Path == absentLibrary && source.State == DiscoverySourceState.Unavailable),
            "Steam empty and unavailable libraries were conflated");
        Assert.Equal("4242", game.AppId);
        Assert.Equal(Path.GetFullPath(gamePath), Path.GetFullPath(game.InstallDirectory));
        Assert.True(result.Games.All(candidate => candidate.AppId != "4444"),
            "Steam discovery accepted the library common directory as a game");
        if (escapedLinkCreated)
        {
            Assert.True(result.Games.All(candidate => candidate.AppId != "4343"),
                "Steam discovery accepted an install path escaping through a symlink");
            Assert.True(
                result.Warnings.Any(warning => warning.Contains("escapes its library", StringComparison.OrdinalIgnoreCase)),
                "Steam discovery did not report the escaping install path");
        }
    }

    [Fact]
    public void SteamDiscovery_DefaultRootsIncludeSnap()
    {
        using var temporary = new TemporaryDirectory();
        var roots = SteamDiscovery.GetDefaultRoots(new SteamDiscoveryOptions
        {
            HomeDirectory = temporary.Path,
            XdgDataHome = Path.Combine(temporary.Path, "xdg"),
        }).ToArray();

        var expectedSnap = Path.Combine(temporary.Path, "snap", "steam", "common", ".local", "share", "Steam");
        Assert.Contains(expectedSnap, roots);
    }

    [Fact]
    public void SteamDiscovery_CaseInsensitiveSteamAppsAndCommon()
    {
        using var temporary = new TemporaryDirectory();
        var libraryRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "MixedCaseLib")).FullName;
        var steamApps = Directory.CreateDirectory(Path.Combine(libraryRoot, "SteamApps")).FullName;
        var gamePath = Directory.CreateDirectory(Path.Combine(steamApps, "Common", "Case Game")).FullName;
        File.WriteAllText(
            Path.Combine(steamApps, "AppManifest_5555.ACF"),
            """
            "AppState"
            {
              "appid" "5555"
              "name" "Case Game"
              "installdir" "Case Game"
              "StateFlags" "4"
            }
            """);

        var result = new SteamDiscovery().Discover(new SteamDiscoveryOptions
        {
            AdditionalRoots = [libraryRoot],
            IncludeDefaultRoots = false,
        });

        var game = Assert.Single(result.Games);
        Assert.Equal("5555", game.AppId);
        Assert.Equal(Path.GetFullPath(gamePath), Path.GetFullPath(game.InstallDirectory));
    }

    [Fact]
    public void SteamDiscovery_RedistributablesExcludedByDefaultAndOptional()
    {
        using var temporary = new TemporaryDirectory();
        var libraryRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Steam")).FullName;
        var steamApps = Directory.CreateDirectory(Path.Combine(libraryRoot, "steamapps")).FullName;
        var common = Directory.CreateDirectory(Path.Combine(steamApps, "common")).FullName;
        Directory.CreateDirectory(Path.Combine(common, "Steamworks Shared"));
        Directory.CreateDirectory(Path.Combine(common, "Real Game"));
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_228980.acf"),
            """
            "AppState"
            {
              "appid" "228980"
              "name" "Steamworks Common Redistributables"
              "installdir" "Steamworks Shared"
              "StateFlags" "4"
            }
            """);
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_1001.acf"),
            """
            "AppState"
            {
              "appid" "1001"
              "name" "Real Game"
              "installdir" "Real Game"
              "StateFlags" "4"
            }
            """);

        var defaultResult = new SteamDiscovery().Discover(new SteamDiscoveryOptions
        {
            AdditionalRoots = [libraryRoot],
            IncludeDefaultRoots = false,
        });
        Assert.Equal("1001", Assert.Single(defaultResult.Games).AppId);

        var withRedist = new SteamDiscovery().Discover(new SteamDiscoveryOptions
        {
            AdditionalRoots = [libraryRoot],
            IncludeDefaultRoots = false,
            IncludeRedistributables = true,
        });
        Assert.Equal(2, withRedist.Games.Count);
        Assert.Contains(withRedist.Games, game => game.AppId == "228980" && game.IsRedistributable);
    }

    [Fact]
    public void ImmediateRootSelection_Deduplicates()
    {
        using var temporary = new TemporaryDirectory();
        var root = Directory.CreateDirectory(Path.Combine(temporary.Path, "games")).FullName;
        var game = Directory.CreateDirectory(Path.Combine(root, "Example")).FullName;
        var options = new CliOptions { Command = "scan" };
        options.Paths.Add(game);
        options.Roots.Add(root);

        var selected = GameSelector.Resolve(options, new SteamDiscoveryResult([], []));
        Assert.Single(selected);
        Assert.Equal(Path.GetFullPath(game), Path.GetFullPath(selected[0].RootPath));
    }

    [Fact]
    public void Scanner_SkipsDirectorySymlinks()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var payload = "fixture-dll"u8.ToArray();
        File.WriteAllBytes(Path.Combine(gameRoot, "nvngx_dlss.dll"), payload);
        var outside = Directory.CreateDirectory(Path.Combine(temporary.Path, "outside")).FullName;
        File.WriteAllBytes(Path.Combine(outside, "nvngx_dlss.dll"), payload);

        var linkCreated = false;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(gameRoot, "linked"), outside);
            linkCreated = true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            // The fixture remains useful on hosts that cannot create symlinks.
        }

        var manifest = TestSupport.WriteManifest(temporary.Path, payload);
        var catalog = DllCatalog.Load(manifest);
        var scan = new DllScanner().Scan(new SelectedGame("Fixture", gameRoot, null), catalog);
        Assert.Single(scan.Dlls);
        if (linkCreated)
        {
            Assert.Contains(scan.Warnings, warning => warning.Contains("symbolic link", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void FastScan_LearnsDeepScanStragglers()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Fixture Game")).FullName;
        var knownDirectory = Directory.CreateDirectory(Path.Combine(
            gameRoot, "Project", "Engine", "Plugins", "Runtime", "NVIDIA", "DLSS", "Binaries", "ThirdParty", "Win64")).FullName;
        var stragglerDirectory = Directory.CreateDirectory(Path.Combine(
            gameRoot, "Project", "Custom", "Layer", "Runtime")).FullName;
        var knownDll = Path.Combine(knownDirectory, "nvngx_dlss.dll");
        var stragglerDll = Path.Combine(stragglerDirectory, "nvngx_dlssg.dll");
        File.WriteAllBytes(knownDll, "known"u8.ToArray());
        File.WriteAllBytes(stragglerDll, "straggler"u8.ToArray());

        var fast = FastScanPatternIndex.EnumerateFastCandidates(gameRoot);
        Assert.Single(fast.Files);
        Assert.Equal(Path.GetFullPath(knownDll), Path.GetFullPath(fast.Files[0]), ignoreCase: true);

        var deep = FastScanPatternIndex.EnumerateDeepCandidates(gameRoot);
        Assert.Equal(2, deep.Files.Count);
        Assert.True(FastScanPatternIndex.TryCreateAdaptivePattern(gameRoot, stragglerDll, out var learnedPattern));
        Assert.Equal("*/custom/layer/runtime", learnedPattern);

        var normalized = FastScanPatternIndex.NormalizeCustomPatterns([learnedPattern, learnedPattern, "*/*/layer/runtime"]);
        Assert.Equal("*/*/layer/runtime", Assert.Single(normalized));

        var learnedFast = FastScanPatternIndex.EnumerateFastCandidates(gameRoot, normalized);
        Assert.Equal(2, learnedFast.Files.Count);
        Assert.Contains(learnedFast.Files, path => TestSupport.PathComparersForTests.Equals(path, stragglerDll));
    }

    [Fact]
    public async Task MetadataOnlyFastScan_RecordsMetadataWithoutHashing()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Metadata Game")).FullName;
        var dllPath = Path.Combine(gameRoot, "nvngx_dlssg.dll");
        var payload = "metadata-only"u8.ToArray();
        File.WriteAllBytes(dllPath, payload);
        var catalog = DllCatalog.Load(TestSupport.WriteManifest(temporary.Path, payload));
        var state = new LinuxLibraryState();
        var progressEvents = new List<LibraryScanProgress>();
        var service = new LibraryScanService(catalog);
        var result = await service.ScanFastAsync(
            [new SelectedGame("Metadata Game", gameRoot, null)],
            state,
            new Progress<LibraryScanProgress>(progressEvents.Add));

        var detected = Assert.Single(Assert.Single(result.Games).Dlls);
        Assert.False(detected.HasHash);
        Assert.Equal(string.Empty, detected.Md5);
        Assert.Equal(payload.LongLength, detected.FileLength);
        Assert.Equal(File.GetLastWriteTimeUtc(dllPath), detected.LastWriteTimeUtc);
        Assert.Equal(0, result.LearnedPatternCount);
    }

    [Fact]
    public void MetadataOnlyNoOp_MatchesVersionWithoutHashing()
    {
        var game = new SelectedGame("Fixture", "/fixture", null);
        var candidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.10.0.0", "candidate");
        var detected = new DetectedDll(
            candidate.Type,
            "/fixture/nvngx_dlssg.dll",
            "nvngx_dlssg.dll",
            string.Empty,
            candidate.Version,
            123,
            DateTime.UnixEpoch);
        var plan = new UpdatePlanner().Plan(
            [new ScanResult(game, [detected], [])],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate });
        Assert.Equal(UpdatePlanStatus.AlreadyCurrent, Assert.Single(plan).Status);
        Assert.False(detected.HasHash);

        var exactDifferentBuild = detected with { Md5 = new string('A', 32) };
        var exactPlan = new UpdatePlanner().Plan(
            [new ScanResult(game, [exactDifferentBuild], [])],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate });
        Assert.Equal(UpdatePlanStatus.Ready, Assert.Single(exactPlan).Status);
    }

    [Fact]
    public async Task RetrySafeDeepScan_CommitsOnlyAfterCompletion()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Deep Game")).FullName;
        var stragglerDirectory = Directory.CreateDirectory(Path.Combine(
            gameRoot, "Project", "Unusual", "Vendor", "Runtime")).FullName;
        var payload = "deep"u8.ToArray();
        File.WriteAllBytes(Path.Combine(stragglerDirectory, "nvngx_dlssg.dll"), payload);
        var catalog = DllCatalog.Load(TestSupport.WriteManifest(temporary.Path, payload));
        var store = new LibraryStateStore(Path.Combine(temporary.Path, "state"));
        var library = new PersistentLibrary(store);
        var service = new LibraryScanService(catalog);
        var games = new[] { new SelectedGame("Deep Game", gameRoot, null) };

        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => service.ScanDeepAsync(games, library, cancellationToken: canceled.Token));
        }

        Assert.False(new PersistentLibrary(store).State.HasCompletedInitialDeepScan);
        var completed = await service.ScanDeepAsync(games, library);
        Assert.Equal(1, completed.LearnedPatternCount);
        var reloaded = new PersistentLibrary(store);
        Assert.True(reloaded.State.HasCompletedInitialDeepScan);
        Assert.Single(reloaded.State.CustomScanPatterns);

        var nextFast = await service.ScanFastAsync(games, reloaded.State);
        Assert.Single(Assert.Single(nextFast.Games).Dlls);
        Assert.Equal(0, nextFast.LearnedPatternCount);
    }

    [Fact]
    public async Task MissingRootIsolation_IsolatesErrorsAndStreamlineOnly()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Live Game")).FullName;
        var payload = "live"u8.ToArray();
        File.WriteAllBytes(Path.Combine(gameRoot, "nvngx_dlssg.dll"), payload);
        var catalog = DllCatalog.Load(TestSupport.WriteManifest(temporary.Path, payload));
        var missingRoot = Path.Combine(temporary.Path, "Missing Game");
        var streamlineRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Streamline Game")).FullName;
        File.WriteAllBytes(Path.Combine(streamlineRoot, "sl.common.dll"), payload);
        var result = await new LibraryScanService(catalog).ScanFastAsync(
            [
                new SelectedGame("Missing Game", missingRoot, null),
                new SelectedGame("Live Game", gameRoot, null),
                new SelectedGame("Streamline Game", streamlineRoot, null),
            ],
            new LinuxLibraryState());

        Assert.Equal(3, result.Games.Count);
        var streamline = result.Games.Single(scan => scan.Game.Name == "Streamline Game");
        Assert.Empty(streamline.Dlls);
        Assert.Single(streamline.StreamlineFiles);
        var full = new DllScanner().Scan(streamline.Game, catalog);
        Assert.Single(full.StreamlineFiles);
        Assert.Empty(full.Dlls);
        var missing = result.Games.Single(scan => scan.Game.Name == "Missing Game");
        Assert.Empty(missing.Dlls);
        Assert.Single(missing.Warnings);
        var live = result.Games.Single(scan => scan.Game.Name == "Live Game");
        Assert.Single(live.Dlls);
    }

    [Fact]
    public void NgxDiscovery_ReadOnlyAndRejectsUnrelatedPayloads()
    {
        using var temporary = new TemporaryDirectory();
        var models = Directory.CreateDirectory(Path.Combine(temporary.Path, "models")).FullName;
        var config = Path.Combine(temporary.Path, "ngx.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new { ngx_models_path = models }));
        File.WriteAllBytes(Path.Combine(models, "unrelated.BIN"), StreamlineSafetyTests.DllBytes("unrelated"));
        File.WriteAllText(Path.Combine(models, "bad.bin"), "not PE");
        var before = File.ReadAllText(config);
        var result = NgxModelDiscovery.Discover([Path.Combine(temporary.Path, "missing.json"), config], default);
        Assert.Equal(models, result.ModelsPath);
        Assert.Empty(result.Models);
        Assert.Single(result.Warnings);
        Assert.Equal(before, File.ReadAllText(config));
        Assert.Equal(2, Directory.GetFiles(models).Length);
        var invalid = Path.Combine(temporary.Path, "invalid.json");
        File.WriteAllText(invalid, "{\"ngx_models_path\":\"relative\"}");
        Assert.Null(NgxModelDiscovery.Discover([invalid, config], default).ModelsPath);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => NgxModelDiscovery.Discover([config], cancelled.Token));
        var language = new Translations("en-US");
        var text = (Dictionary<string, string>)language.Values;
        text["Linux_NgxConfigReadFailed"] = "CONFIG {0}: {1}";
        text["Linux_NgxConfigModelsPath"] = "ABSOLUTE PATH REQUIRED";
        text["Linux_NgxCacheMissing"] = "CACHE {0}";
        text["Linux_NgxInspectFailed"] = "INSPECT {0}: {1}";
        var localized = NgxModelDiscovery.Discover([invalid, config], default, language);
        Assert.Null(localized.ModelsPath);
        Assert.Equal($"CONFIG {invalid}: ABSOLUTE PATH REQUIRED", Assert.Single(localized.Warnings));
        var missingCache = Path.Combine(temporary.Path, "absent-models");
        Assert.Equal($"CACHE {missingCache}", Assert.Single(NgxModelDiscovery.Scan(missingCache, default, language).Warnings));
        Assert.StartsWith(
            $"INSPECT {Path.Combine(models, "bad.bin")}: ",
            Assert.Single(NgxModelDiscovery.Discover([config], default, language).Warnings),
            StringComparison.Ordinal);
    }

    [Fact]
    public void FilesystemInspection_MountMatchingAndWarnings()
    {
        const string mountInfo =
            "36 25 0:31 / / rw,relatime - ext4 /dev/root rw\n"
            + "37 36 0:32 / /mnt/games rw,relatime - btrfs /dev/sdb rw\n"
            + "38 36 0:33 / /mnt/windows rw,relatime - fuseblk /dev/sdc rw\n"
            + "39 36 0:34 / /mnt/Steam\\040Library rw,relatime - btrfs /dev/sdd rw\n";
        var results = FilesystemInspector.InspectPaths(
            [
                "/mnt/games/SteamLibrary/steamapps/common/Game",
                "/mnt/windows/Game",
                "/mnt/Steam Library/steamapps/common/Another Game",
            ],
            mountInfo);

        Assert.Equal("btrfs", results[0].Type);
        Assert.Null(results[0].Warning);
        Assert.Equal("fuseblk", results[1].Type);
        Assert.NotNull(results[1].Warning);
        Assert.Equal("/mnt/Steam Library", results[2].MountPoint);
    }

    [Fact]
    public void FilesystemInspection_StackedMountInfoPrefersLastLongestMount()
    {
        const string mountInfo =
            "1 0 0:1 / / rw - rootfs rootfs rw\n"
            + "2 1 0:2 / / rw - overlay overlay rw\n"
            + "3 2 0:3 / /mnt/win rw - autofs systemd-1 rw\n"
            + "4 3 8:17 / /mnt/win rw - ntfs3 /dev/sdb1 rw\n";
        var results = FilesystemInspector.InspectPaths(["/etc/os-release", "/mnt/win/Games/Title"], mountInfo);

        Assert.Equal("overlay", results[0].Type);
        Assert.Null(results[0].Warning);
        Assert.Equal("ntfs3", results[1].Type);
        Assert.NotNull(results[1].Warning);
    }

    [Fact]
    public void FilesystemInspection_ResolvesSymlinkTargetOnLinux()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var temporary = new TemporaryDirectory("lle-fs-symlink-");
        var realDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "real-ntfs")).FullName;
        var linkDir = Path.Combine(temporary.Path, "linked-games");
        Directory.CreateSymbolicLink(linkDir, realDir);
        var targetFile = Path.Combine(linkDir, "Game");

        var mountInfo =
            "1 0 0:1 / / rw - ext4 /dev/sda1 rw\n"
            + $"2 1 0:2 / {linkDir} rw - ext4 /dev/sda2 rw\n"
            + $"3 1 0:3 / {realDir} rw - ntfs3 /dev/sdb1 rw\n";

        var result = Assert.Single(FilesystemInspector.InspectPaths([targetFile], mountInfo));
        Assert.Equal("ntfs3", result.Type);
        Assert.Equal(realDir, result.MountPoint);
        Assert.NotNull(result.Warning);
    }
}
