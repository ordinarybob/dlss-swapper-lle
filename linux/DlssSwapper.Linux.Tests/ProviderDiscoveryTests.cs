using System.Text;
using System.Text.Json;
using DlssSwapper.Linux.Cli;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ProviderDiscoveryTests
{
    [Fact]
    public void ProviderMerge_PreservesSteamManualOwnershipAndExclusions()
    {
        using var temporary = new TemporaryDirectory();
        var steamPath = Directory.CreateDirectory(Path.Combine(temporary.Path, "steam")).FullName;
        var manualPath = Directory.CreateDirectory(Path.Combine(temporary.Path, "manual")).FullName;
        var epicPath = Directory.CreateDirectory(Path.Combine(temporary.Path, "epic")).FullName;
        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(temporary.Path, "state")));
        library.AddManualGames([manualPath]);
        var steam = new SteamDiscoveryResult([new SteamGame("42", "Steam fixture", steamPath, temporary.Path, "fixture.acf")], []);
        var original = library.Merge(steam);
        var identity = new ProviderGameIdentity(GameProvider.Epic, "42");
        var providers = new[]
        {
            new ProviderGame(identity, "Epic fixture", epicPath, "fixture.item"),
            new ProviderGame(new(GameProvider.Gog, "manual"), "Overlapping manual", manualPath, "fixture"),
            new ProviderGame(new(GameProvider.Epic, "steam"), "Overlapping Steam", steamPath, "fixture"),
        };
        var merged = library.Merge(steam, providers);
        var cliLibrary = GameSelector.Resolve(CliParser.Parse(["scan"]), steam, merged);
        Assert.Equal(merged, cliLibrary);
        Assert.Equal(merged, GameSelector.Resolve(CliParser.Parse(["update", "--all", "--dry-run"]), steam, merged));
        Assert.Equal("42", Assert.Single(GameSelector.Resolve(CliParser.Parse(["scan", "--app-id", "42"]), steam, [])).SteamAppId);
        Assert.Equal(epicPath, Assert.Single(GameSelector.Resolve(CliParser.Parse(["scan", "--path", epicPath]), steam, [])).RootPath);
        Assert.True(merged.Count == 3 && original.All(game => merged.Contains(game)), "provider merge changed existing Steam/manual games");
        Assert.Equal(identity, merged.Single(game => game.RootPath == epicPath).ProviderIdentity);
        var disconnectedPrefix = Path.Combine(temporary.Path, "disconnected-prefix");
        var disconnectedConfig = Path.Combine(temporary.Path, "disconnected-config");
        library.UpdateState(state =>
        {
            state.ExcludedProviderGames.Add(identity);
            state.ProviderWinePrefixes = [disconnectedPrefix];
            state.LegendaryConfigDirectories = [disconnectedConfig];
            state.HeroicExecutable = Path.Combine(temporary.Path, "Heroic.AppImage");
        });
        var reopened = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
        Assert.Equal(original, reopened.Merge(steam, providers));
        Assert.Equal(new[] { disconnectedPrefix }, reopened.State.ProviderWinePrefixes);
        Assert.Equal(new[] { disconnectedConfig }, reopened.State.LegendaryConfigDirectories);
        Assert.Equal(Path.Combine(temporary.Path, "Heroic.AppImage"), reopened.State.HeroicExecutable);
        reopened.UpdateState(state => state.ExcludedProviderGames = []);
        Assert.Equal(3, new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).Merge(steam, providers).Count);
        var alias = new ProviderGameIdentity(GameProvider.Epic, "app:App42");
        var linked = new[]
        {
            providers[0],
            providers[0] with { IdentityAliases = [alias] },
            providers[0] with { Identity = alias, InstallDirectory = Path.Combine(temporary.Path, "other-copy") },
        };
        reopened.UpdateState(state => state.ExcludedProviderGames = [alias]);
        Assert.Equal(original, reopened.Merge(steam, linked));
        Assert.Equal(original, reopened.Merge(steam, linked.Reverse().ToArray()));
        reopened.UpdateState(state => state.ExcludedProviderGames = [identity]);
        Assert.Equal(original, reopened.Merge(steam, linked));
        reopened.UpdateState(state => state.ExcludedProviderGames = []);
        var firstRoute = new ProviderLaunch(ProviderLauncher.Legendary, "App42", temporary.Path);
        var secondRoute = new ProviderLaunch(ProviderLauncher.Heroic, "App42", Path.Combine(temporary.Path, "heroic"));
        var overlapping = new[]
        {
            providers[0],
            providers[0] with { Launch = firstRoute, IdentityAliases = [alias] },
            providers[0] with { Launch = secondRoute },
            providers[0] with { Launch = firstRoute },
        };
        var combined = reopened.Merge(steam, overlapping).Single(game => game.RootPath == epicPath);
        Assert.Equal(2, combined.ProviderLaunchChoices.Count);
        Assert.Contains(firstRoute, combined.ProviderLaunchChoices);
        Assert.Contains(secondRoute, combined.ProviderLaunchChoices);
        Assert.Contains(alias, combined.ProviderIdentityAliases);
        Assert.Equal(2, reopened.Merge(steam, overlapping.Reverse().ToArray()).Single(game => game.RootPath == epicPath).ProviderLaunchChoices.Count);
    }

    [Fact]
    public void EpicDiscovery_PrefixManifestsAndPathMapping()
    {
        using var temporary = new TemporaryDirectory();
        var manifests = Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "ProgramData", "Epic", "EpicGamesLauncher", "Data", "Manifests")).FullName;
        var gamePath = Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Games", "Fixture Game")).FullName;
        var data = new { AppCategories = new[] { "games" }, CatalogItemId = "epic-fixture", DisplayName = "Fixture Game", InstallLocation = @"C:\games\fixture game" };
        File.WriteAllText(Path.Combine(manifests, "game.ITEM"), JsonSerializer.Serialize(data));
        File.WriteAllText(Path.Combine(manifests, "broken.item"), "{");
        File.WriteAllText(Path.Combine(manifests, "incomplete.item"), JsonSerializer.Serialize(new
        { data.AppCategories, CatalogItemId = "incomplete", data.DisplayName, data.InstallLocation, bIsIncompleteInstall = true }));
        var result = EpicDiscovery.Discover([temporary.Path], default);
        Assert.Single(result.Games);
        Assert.Single(result.Warnings);
        Assert.Equal(gamePath, result.Games[0].InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal(new ProviderGameIdentity(GameProvider.Epic, "epic-fixture"), result.Games[0].Identity);
        Assert.Throws<IOException>(() => EpicDiscovery.ResolveWinePath(temporary.Path, @"C:\..\outside"));
        Assert.Equal(3, Directory.GetFiles(manifests).Length);
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(result.Sources).State);
        File.WriteAllText(Path.Combine(manifests, "offline.item"), JsonSerializer.Serialize(new
        { data.AppCategories, CatalogItemId = "offline", DisplayName = "Offline fixture", InstallLocation = @"C:\Games\Missing" }));
        var offline = EpicDiscovery.Discover([temporary.Path], default);
        Assert.Contains(offline.Games, item => item.Identity.Id == "offline");
        Assert.Contains(offline.Warnings, item => item.Contains("unavailable", StringComparison.Ordinal));
        Assert.Equal(
            DiscoverySourceState.Unavailable,
            Assert.Single(EpicDiscovery.Discover([Path.Combine(temporary.Path, "absent-prefix")], default).Sources).State);
    }

    [Fact]
    public void ProviderWineUris_EaAndEpicRequests()
    {
        using var temporary = new TemporaryDirectory();
        var system = Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "windows", "system32")).FullName;
        var start = Path.Combine(system, "start.exe");
        File.WriteAllText(start, "fixture; never executed");
        var runner = Path.Combine(temporary.Path, "wine");
        File.WriteAllText(runner, "fixture; never executed");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(runner, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        var ea = ProviderLaunch.ForEa(temporary.Path, "OFB-EAST:123&other=1");
        var request = ea.CreateStartInfo(wineRunner: runner);
        Assert.Equal(new[] { start, "origin2://game/launch?offerIds=OFB-EAST%3A123%26other%3D1" }, request.ArgumentList);
        Assert.Equal(temporary.Path, request.Environment["WINEPREFIX"]);
        Assert.False(request.UseShellExecute);

        var windowsPath = @"C:\Games\Fixture & café";
        var epic = ProviderLaunch.ForEpic(temporary.Path, "epic-id", windowsPath);
        request = epic.CreateStartInfo(wineRunner: runner);
        Assert.Equal(
            new[] { start, "com.epicgames.launcher://apps/" + Uri.EscapeDataString(windowsPath) + "?action=launch&silent=true" },
            request.ArgumentList);
        Assert.Equal(runner, request.FileName);
        Assert.Throws<IOException>(() => ProviderLaunch.ForEpic(temporary.Path, "id", "/host/path"));
        File.Delete(start);
        Assert.Throws<IOException>(() => ea.CreateStartInfo(wineRunner: runner));
    }

    [Fact]
    public void ProviderWineLaunch_RequestsAndRunnerPersistence()
    {
        using var temporary = new TemporaryDirectory();
        var client = Path.Combine(temporary.Path, "Battle.net.exe");
        var runner = Path.Combine(temporary.Path, "wine runner");
        File.WriteAllText(client, "not executed");
        File.WriteAllText(runner, "not executed");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(runner, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        var launch = new ProviderLaunch(ProviderLauncher.Wine, "fenris", temporary.Path)
        {
            WindowsExecutable = client,
            WindowsArgument = "--exec=launch Fen",
        };
        var request = launch.CreateStartInfo(wineRunner: runner);
        Assert.Equal(runner, request.FileName);
        Assert.False(request.UseShellExecute);
        Assert.Equal(temporary.Path, request.Environment["WINEPREFIX"]);
        Assert.Equal(new[] { client, "--exec=launch Fen" }, request.ArgumentList);
        Assert.Throws<IOException>(() => launch.CreateStartInfo());
        Assert.Throws<InvalidOperationException>(() =>
            (launch with { ConfigurationDirectory = Path.Combine(temporary.Path, "missing") }).CreateStartInfo(wineRunner: runner));
        Assert.Throws<IOException>(() =>
            (launch with { WindowsExecutable = Path.Combine(temporary.Path, "missing.exe") }).CreateStartInfo(wineRunner: runner));
        var statePath = Path.Combine(temporary.Path, "state");
        var library = new PersistentLibrary(new LibraryStateStore(statePath));
        library.UpdateState(state => state.ProviderWineRunners[temporary.Path] = runner);
        Assert.Equal(runner, new LibraryStateStore(statePath).Load().ProviderWineRunners[temporary.Path]);
        var games = library.Merge(new SteamDiscoveryResult([], []),
            [new ProviderGame(new(GameProvider.BattleNet, "fenris"), "Diablo IV", temporary.Path, "fixture") { Launch = launch }]);
        Assert.Equal(launch, Assert.Single(games).ProviderLaunch);
    }

    [Fact]
    public void BattleNetCatalog_PreservesWindowsDefinitions()
    {
        string[] expected =
        [
            "aqua|aqua|AQUA|Avowed",
            "aris|aris|ARIS|Doom: The Dark Ages",
            "ark|ark|ARK|The Outer Worlds 2",
            "auks|auks|AUKS|Call of Duty",
            "d1|drtl|D1|Diablo",
            "d3cn|d3cn|D3CN|暗黑破壞神III",
            "diablo3|d3|D3|Diablo III",
            "fenris|fenris|Fen|Diablo IV",
            "fore|fore|FORE|Call of Duty: Vanguard",
            "heroes|hero|Hero|Heroes of the Storm",
            "hs_beta|hsb|WTCG|Hearthstone",
            "lazarus|lazr|LAZR|Call of Duty: MW2 Campaign Remastered",
            "lbra|lbra|LBRA|Tony Hawk's Pro Skater 3+4",
            "nina|nina|NINA|Call of Duty: Modern Warfare II",
            "odin|odin|ODIN|Call of Duty: Modern Warfare",
            "osi|osi|OSI|Diablo II: Resurrected",
            "pinta|pinta|PNTA|Call of Duty: Modern Warfare III",
            "prometheus|pro|Pro|Overwatch",
            "rtro|rtro|RTRO|Blizzard Arcade Collection",
            "s1|s1|S1|StarCraft",
            "s2|s2|S2|StarCraft II",
            "scor|scor|SCOR|Sea of Thieves",
            "viper|viper|VIPR|Call of Duty: Black Ops 4",
            "w1r|w1r|W1R|Warcraft I: Remastered",
            "w1|war1|W1|Warcraft: Orcs & Humans",
            "w2r|w2r|W2R|Warcraft II Remastered",
            "w2|w2bn|W2|Warcraft II: Battle.net Edition",
            "w3|w3|W3|Warcraft III: Reforged",
            "wlby|wlby|WLBY|Crash Bandicoot 4: It's About Time",
            "wow_classic|wow_classic|Wow_wow_classic|World of Warcraft Classic",
            "wow|wow|WoW|World of Warcraft",
            "zeus|zeus|ZEUS|Call of Duty: Black Ops Cold War",
        ];
        var actual = BattleNetGameCatalog.Games.Values
            .Select(game => string.Join("|", game.Uid, game.ProductCode, game.LauncherId, game.Name))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, actual);
        Assert.False(BattleNetGameCatalog.Games.ContainsKey("FENRIS"));
    }

    [Fact]
    public void BattleNetPrefixDiscovery_ProductDatabase()
    {
        using var temporary = new TemporaryDirectory();
        var agent = Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "ProgramData", "Battle.net", "Agent")).FullName;
        Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Games", "Fixture"));
        var client = Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Client")).FullName;
        File.WriteAllText(Path.Combine(client, "Battle.net.exe"), "fixture; never executed");
        File.WriteAllText(Path.Combine(temporary.Path, "system.reg"), """
            WINE REGISTRY Version 2
            [Software\\Wow6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Battle.net] 1
            "InstallLocation"="C:\\Client"
            """);
        var db = new DLSS_Swapper.Data.BattleNet.Proto.ProductDb();
        DLSS_Swapper.Data.BattleNet.Proto.ProductInstall Product(string id, bool installed = true) => new()
        {
            Uid = id,
            ProductCode = id,
            Settings = new() { InstallPath = @"C:\Games\Fixture" },
            CachedProductState = new() { BaseProductState = new() { Installed = installed, Playable = true } },
        };
        db.ProductInstalls.Add(new DLSS_Swapper.Data.BattleNet.Proto.ProductInstall { Uid = "broken" });
        db.ProductInstalls.Add(Product("fenris"));
        db.ProductInstalls.Add(Product("fenris"));
        db.ProductInstalls.Add(Product("new-game"));
        db.ProductInstalls.Add(Product("stale", false));
        db.ProductInstalls.Add(Product("WoW_classic"));
        db.ProductInstalls.Add(Product("agent"));
        var file = Path.Combine(agent, "product.db");
        var bytes = Google.Protobuf.MessageExtensions.ToByteArray(db);
        File.WriteAllBytes(file, bytes);
        var aggregate = Path.Combine(agent, "aggregate.json");
        File.WriteAllText(aggregate, """{"installed":[{"product_id":"new-game","name":"Actual game title","logo_art_uri":"https://example.invalid/cover.png"}]}""");
        var found = BattleNetPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Equal(2, found.Games.Count);
        Assert.Single(found.Warnings);
        var known = found.Games.Single(game => game.Identity.Id == "fenris");
        Assert.True(known.Launch is { Launcher: ProviderLauncher.Wine, WindowsArgument: "--exec=launch Fen" }, "Battle.net discovery omitted Wine launch");
        Assert.Equal("Diablo IV", known.Name);
        Assert.True(known.BattleNet is { LauncherId: "Fen", Playable: true } && known.BattleNet.ClientPath == Path.Combine(client, "Battle.net.exe"),
            "Battle.net launch metadata was lost or guessed");
        var unknown = found.Games.Single(game => game.Identity.Id == "new-game");
        Assert.Equal("Actual game title", unknown.Name);
        Assert.Null(unknown.BattleNet?.LauncherId);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(found.Sources).State);
        var all = ProviderDiscovery.Discover(new LinuxLibraryState { ProviderWinePrefixes = [temporary.Path] }, default, false);
        Assert.Equal(2, all.Games.Count(game => game.Identity.Provider == GameProvider.BattleNet));
        Assert.True(
            all.Games.All(game => game.Source is { } source && all.Sources.Any(outcome => outcome.Kind == source.Kind && outcome.Path == source.Path)),
            "Aggregated provider games lost their discovery-source association");
        File.WriteAllText(aggregate, "invalid");
        found = BattleNetPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Equal(2, found.Games.Count);
        Assert.Equal(2, found.Warnings.Count);
        Assert.Equal("Fixture", found.Games.Single(game => game.Identity.Id == "new-game").Name);
        File.WriteAllBytes(file, [255, 255, 255]);
        found = BattleNetPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Empty(found.Games);
        Assert.Single(found.Warnings);
        Assert.Equal(DiscoverySourceState.Unavailable, Assert.Single(found.Sources).State);
        db.ProductInstalls.Clear();
        var missingGame = Product("fenris");
        missingGame.Settings.InstallPath = @"C:\Games\Unavailable";
        db.ProductInstalls.Add(missingGame);
        File.WriteAllBytes(file, Google.Protobuf.MessageExtensions.ToByteArray(db));
        found = BattleNetPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Equal("fenris", Assert.Single(found.Games).Identity.Id);
        Assert.EndsWith("Unavailable", found.Games[0].InstallDirectory, StringComparison.Ordinal);
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(found.Sources).State);
        db.ProductInstalls.Clear();
        File.WriteAllBytes(file, Google.Protobuf.MessageExtensions.ToByteArray(db));
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(BattleNetPrefixDiscovery.Discover([temporary.Path], default).Sources).State);
        Assert.Equal(
            DiscoverySourceState.Unavailable,
            Assert.Single(BattleNetPrefixDiscovery.Discover([Path.Combine(temporary.Path, "missing-prefix")], default).Sources).State);
    }

    [Fact]
    public void EaPrefixDiscovery_RegistryAndInstallerMetadata()
    {
        using var temporary = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "EA Desktop"));
        foreach (var name in new[] { "Fixture", "Bad", "Other" })
        {
            Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Games", name, "__Installer"));
        }

        var metadata = Path.Combine(temporary.Path, "drive_c", "Games", "Fixture", "__Installer", "installerdata.xml");
        File.WriteAllText(metadata, "<game><contentID>OFB-EAST:123</contentID></game>");
        File.WriteAllText(Path.Combine(temporary.Path, "drive_c", "Games", "Bad", "__Installer", "installerdata.xml"), "<invalid");
        File.WriteAllText(Path.Combine(temporary.Path, "drive_c", "Games", "Other", "__Installer", "installerdata.xml"),
            "<game><contentID>not-an-ea-install</contentID></game>");
        var systemPath = Path.Combine(temporary.Path, "system.reg");
        File.WriteAllText(systemPath, """
            WINE REGISTRY Version 2
            [Software\\Wow6432Node\\Electronic Arts\\EA Desktop] 1
            "InstallLocation"="C:\\EA Desktop"
            [Software\\Wow6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Bad] 1
            "DisplayName"="Broken metadata"
            "InstallLocation"="C:\\Games\\Bad"
            "UninstallString"="C:\\EAInstaller\\Cleanup.exe"
            [Software\\Wow6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Fixture] 1
            "DisplayName"="EA fixture"
            "InstallLocation"="C:\\Games\\Fixture"
            "UninstallString"="C:\\EAInstaller\\Cleanup.exe"
            [Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Other] 1
            "DisplayName"="Not EA"
            "InstallLocation"="C:\\Games\\Other"
            "UninstallString"="C:\\Other\\Cleanup.exe"
            """);
        var userPath = Path.Combine(temporary.Path, "user.reg");
        File.WriteAllText(userPath, """
            WINE REGISTRY Version 2
            [Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Fixture] 1
            "DisplayName"="EA fixture"
            "InstallLocation"="C:\\Games\\Fixture"
            "UninstallString"="C:\\eainstaller\\cleanup.EXE"
            """);
        var systemBefore = File.ReadAllBytes(systemPath);
        var userBefore = File.ReadAllBytes(userPath);
        var metadataBefore = File.ReadAllBytes(metadata);
        var found = EaPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(found.Sources).State);
        Assert.Single(found.Games);
        Assert.Equal(new ProviderGameIdentity(GameProvider.Ea, "OFB-EAST:123"), found.Games[0].Identity);
        Assert.Equal("EA fixture", found.Games[0].Name);
        Assert.Single(found.Warnings);
        Assert.Equal(systemBefore, File.ReadAllBytes(systemPath));
        Assert.Equal(userBefore, File.ReadAllBytes(userPath));
        Assert.Equal(metadataBefore, File.ReadAllBytes(metadata));
        File.WriteAllText(systemPath, "WINE REGISTRY Version 2\n[Software\\\\Electronic Arts\\\\EA Desktop] 1\n\"InstallLocation\"=\"C:\\\\EA Desktop\"\n");
        Assert.Equal("EA fixture", Assert.Single(EaPrefixDiscovery.Discover([temporary.Path], default).Games).Name);
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(EaPrefixDiscovery.Discover([temporary.Path], default).Sources).State);
        var merged = ProviderDiscovery.Discover(new LinuxLibraryState { ProviderWinePrefixes = [temporary.Path] }, default, false);
        Assert.Equal(1, merged.Games.Count(game => game.Identity.Provider == GameProvider.Ea));
        Assert.True(
            merged.Games.All(game => game.Source is { } source && merged.Sources.Any(outcome => outcome.Kind == source.Kind && outcome.Path == source.Path)),
            "EA aggregate lost discovery-source associations");
        File.WriteAllText(metadata, "<game />");
        found = EaPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Empty(found.Games);
        Assert.Single(found.Warnings);
        File.WriteAllText(metadata, "<!DOCTYPE game [<!ENTITY name 'not allowed'>]><game><contentID>&name;</contentID></game>");
        found = EaPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Empty(found.Games);
        Assert.Single(found.Warnings);
        File.WriteAllText(systemPath, "WINE REGISTRY Version 2\n");
        Assert.Empty(EaPrefixDiscovery.Discover([temporary.Path], default).Games);
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(EaPrefixDiscovery.Discover([temporary.Path], default).Sources).State);
        Assert.Equal(
            DiscoverySourceState.Unavailable,
            Assert.Single(EaPrefixDiscovery.Discover([Path.Combine(temporary.Path, "missing-prefix")], default).Sources).State);
    }

    [Fact]
    public void UbisoftPrefixDiscovery_RegistryYamlAnd64BitVarint()
    {
        using var temporary = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Games", "Fixture"));
        var cacheDirectory = Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Launcher", "cache", "configuration")).FullName;
        var registry = Path.Combine(temporary.Path, "system.reg");
        File.WriteAllText(registry, """
            WINE REGISTRY Version 2
            [Software\\Wow6432Node\\Ubisoft\\Launcher] 1234
            "InstallDir"="C:\\Launcher"
            [Software\\Wow6432Node\\Ubisoft\\Launcher\\Installs\\42] 1234
            "InstallDir"="C:\\Games\\Fixture"
            [Software\\Wow6432Node\\Ubisoft\\Launcher\\Installs\\43] 1234
            "InstallDir"="C:\\Games\\Fixture"
            [Software\\Wow6432Node\\Ubisoft\\Launcher\\Installs\\44] 1234
            "InstallDir"="C:\\Games\\Fixture"
            """);
        static byte[] Varint(ulong number)
        {
            var bytes = new List<byte>();
            do
            {
                bytes.Add((byte)((number & 127) | (number > 127 ? 128UL : 0UL)));
                number >>= 7;
            }
            while (number > 0);
            return bytes.ToArray();
        }
        static byte[] Record(byte id, string yaml, ulong? unknownVarint = null)
        {
            var payload = Encoding.UTF8.GetBytes(yaml);
            var body = new List<byte>();
            if (unknownVarint is not null)
            {
                body.Add(80); // field 10, wire type 0 (varint)
                body.AddRange(Varint(unknownVarint.Value));
            }
            body.AddRange([8, id, 16, id, 26]);
            body.AddRange(Varint((ulong)payload.Length));
            body.AddRange(payload);
            return [10, ..Varint((ulong)body.Count), ..body];
        }

        var cache = Path.Combine(cacheDirectory, "configurations");
        byte[] data =
        [
            ..Record(44, "root: [invalid"),
            ..Record(43, "root:\n  installer:\n    game_identifier: DLC\n"),
            ..Record(42, "root:\n  logo_image: null\n  thumb_image: cover.PNG\n  installer:\n    game_identifier: 'Ubisoft fixture title'\n  start_game: {}\n", ulong.MaxValue),
        ];
        File.WriteAllBytes(cache, data);
        var before = File.ReadAllBytes(registry);
        var found = UbisoftPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Single(found.Games);
        Assert.Equal(new ProviderGameIdentity(GameProvider.Ubisoft, "42"), found.Games[0].Identity);
        Assert.Equal("Ubisoft fixture title", found.Games[0].Name);
        Assert.Single(found.Warnings);
        Assert.Equal(before, File.ReadAllBytes(registry));
        Assert.Equal(data, File.ReadAllBytes(cache));
        Assert.Equal("https://ubistatic3-a.akamaihd.net/orbit/uplay_launcher_3_0/assets/cover.PNG", found.Games[0].CoverUrl);
        var merged = ProviderDiscovery.Discover(new LinuxLibraryState { ProviderWinePrefixes = [temporary.Path] }, default, false);
        Assert.Equal(1, merged.Games.Count(game => game.Identity.Provider == GameProvider.Ubisoft));
        var local = Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Local", "Ubisoft Game Launcher", "cache", "configuration")).FullName;
        File.WriteAllText(Path.Combine(temporary.Path, "user.reg"), """
            WINE REGISTRY Version 2
            [Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Shell Folders] 1234
            "Local AppData"="C:\\Local"
            """);
        File.WriteAllBytes(Path.Combine(local, "configurations"), Record(42,
            "root:\n  installer:\n    game_identifier: 'Preferred local cache'\n  start_game: {}\n"));
        var preferredGames = UbisoftPrefixDiscovery.Discover([temporary.Path], default).Games;
        Assert.Equal("Preferred local cache", Assert.Single(preferredGames, game => game.Identity == new ProviderGameIdentity(GameProvider.Ubisoft, "42")).Name);
        File.WriteAllText(registry, File.ReadAllText(registry).Replace(@"Games\\Fixture", @"Games\\Unavailable", StringComparison.Ordinal));
        before = File.ReadAllBytes(registry);
        var unavailable = UbisoftPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Equal(new ProviderGameIdentity(GameProvider.Ubisoft, "42"), Assert.Single(unavailable.Games).Identity);
        Assert.EndsWith("Unavailable", unavailable.Games[0].InstallDirectory, StringComparison.Ordinal);
        Assert.Equal("Preferred local cache", unavailable.Games[0].Name);
        Assert.Contains(unavailable.Warnings, warning => warning.Contains("is unavailable", StringComparison.Ordinal));
        Assert.Equal(before, File.ReadAllBytes(registry));
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(found.Sources).State);
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(unavailable.Sources).State);
        File.WriteAllText(registry, "WINE REGISTRY Version 2\n");
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(UbisoftPrefixDiscovery.Discover([temporary.Path], default).Sources).State);
        Assert.Equal(
            DiscoverySourceState.Unavailable,
            Assert.Single(UbisoftPrefixDiscovery.Discover([Path.Combine(temporary.Path, "missing-prefix")], default).Sources).State);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => UbisoftPrefixDiscovery.Discover([temporary.Path], cancelled.Token));
    }

    [Fact]
    public void UbisoftConfigurationReader_FramingBoundsAndRecovery()
    {
        byte[] valid = [10, 9, 8, 42, 16, 0, 26, 3, 65, 66, 67];
        var parsed = UbisoftConfigurationReader.Read(valid);
        Assert.Empty(parsed.Warnings);
        Assert.True(
            Assert.Single(parsed.Records) is { InstallId: 42, LaunchId: 42, Offset: 8, Length: 3 },
            "Ubisoft framing lost identity, fallback launch ID or payload bounds");
        byte[] malformedThenValid = [10, 2, 26, 127, ..valid];
        parsed = UbisoftConfigurationReader.Read(malformedThenValid);
        Assert.Single(parsed.Records);
        Assert.Single(parsed.Warnings);
        for (var length = 1; length < valid.Length; length++)
        {
            Assert.Empty(UbisoftConfigurationReader.Read(valid.AsSpan(0, length)).Records);
        }

        parsed = UbisoftConfigurationReader.Read([10, 255, 255, 255, 255, 255]);
        Assert.Empty(parsed.Records);
        Assert.Single(parsed.Warnings);
    }

    [Fact]
    public void UbisoftConfigurationReader_Skips64BitUnknownVarint()
    {
        // Field 10 (tag 80), 10-byte varint for ulong.MaxValue, followed by installId=42, launchId=7, YAML="ABC".
        byte[] body = [80, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x01, 8, 42, 16, 7, 26, 3, 65, 66, 67];
        byte[] data = [10, (byte)body.Length, ..body];
        var parsed = UbisoftConfigurationReader.Read(data);
        Assert.Empty(parsed.Warnings);
        var record = Assert.Single(parsed.Records);
        Assert.Equal(42u, record.InstallId);
        Assert.Equal(7u, record.LaunchId);
        Assert.Equal("ABC", Encoding.UTF8.GetString(data, record.Offset, record.Length));

        // 10th byte > 1 overflows uint64 and must produce a warning instead of accepting the record.
        byte[] overflowBody = [80, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x02, 8, 42, 26, 3, 65, 66, 67];
        byte[] overflowData = [10, (byte)overflowBody.Length, ..overflowBody];
        var overflow = UbisoftConfigurationReader.Read(overflowData);
        Assert.Empty(overflow.Records);
        Assert.Single(overflow.Warnings);
    }

    [Fact]
    public void GogPrefixDiscovery_WineRegistryReadOnly()
    {
        using var temporary = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(temporary.Path, "drive_c", "Games", "Fixture"));
        var registry = Path.Combine(temporary.Path, "system.reg");
        File.WriteAllText(registry, """
            WINE REGISTRY Version 2
            [Software\\GOG.com\\Games\\broken] 1234
            "gameID"="bad"
            "gameName"="unterminated
            [Software\\Wow6432Node\\GOG.com\\Games\\123] 1234
            "gameID"="123"
            "gameName"="Caf\xe9 \106ixture \"quoted\""
            "path"="C:\\Games\\Fixture"
            [Software\\GOG.com\\Games\\456] 1234
            "gameID"="456"
            "gameName"="DLC"
            "path"="C:\\Games\\Fixture"
            "dependsOn"="123"
            """);
        var before = File.ReadAllBytes(registry);
        var found = GogPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Single(found.Games);
        Assert.Equal(new ProviderGameIdentity(GameProvider.Gog, "123"), found.Games[0].Identity);
        Assert.Equal("Café Fixture \"quoted\"", found.Games[0].Name);
        Assert.Single(found.Warnings);
        Assert.Equal(before, File.ReadAllBytes(registry));
        File.WriteAllText(registry, File.ReadAllText(registry).Replace(@"Games\\Fixture", @"Games\\Unavailable", StringComparison.Ordinal));
        before = File.ReadAllBytes(registry);
        var unavailable = GogPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Single(unavailable.Games);
        Assert.Equal(found.Games[0].Identity, unavailable.Games[0].Identity);
        Assert.EndsWith("Unavailable", unavailable.Games[0].InstallDirectory, StringComparison.Ordinal);
        Assert.Contains(unavailable.Warnings, warning => warning.Contains("is unavailable", StringComparison.Ordinal));
        Assert.Equal(before, File.ReadAllBytes(registry));
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(found.Sources).State);
        File.WriteAllText(registry, "WINE REGISTRY Version 2\n");
        var empty = GogPrefixDiscovery.Discover([temporary.Path], default);
        Assert.Empty(empty.Games);
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(empty.Sources).State);
        var missing = GogPrefixDiscovery.Discover([Path.Combine(temporary.Path, "missing-prefix")], default);
        Assert.Empty(missing.Games);
        Assert.Equal(DiscoverySourceState.Unavailable, Assert.Single(missing.Sources).State);
    }

    [Fact]
    public void HeroicGogDiscovery_PreservesInstallationsWithoutTitles()
    {
        using var temporary = new TemporaryDirectory();
        var heroic = Directory.CreateDirectory(Path.Combine(temporary.Path, "heroic")).FullName;
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var store = Directory.CreateDirectory(Path.Combine(heroic, "gog_store")).FullName;
        var cache = Directory.CreateDirectory(Path.Combine(heroic, "store_cache")).FullName;
        var installed = Path.Combine(store, "installed.json");
        File.WriteAllText(installed, JsonSerializer.Serialize(new
        {
            installed = new object[]
            {
                new { appName = "123", install_path = game },
                new { appName = "456", install_path = game, is_dlc = true },
                new { appName = "bad", install_path = "relative" },
            },
        }));
        var titlePath = Path.Combine(cache, "gog_library.json");
        File.WriteAllText(titlePath, "{\"games\":[{\"app_name\":\"123\",\"title\":\"GOG fixture\"}]}");
        var before = File.ReadAllBytes(installed);
        var result = HeroicGogDiscovery.Discover([heroic], default);
        Assert.Single(result.Games);
        Assert.Equal(new ProviderGameIdentity(GameProvider.Gog, "123"), result.Games[0].Identity);
        Assert.Equal("GOG fixture", result.Games[0].Name);
        Assert.Single(result.Warnings);
        var gogRequest = result.Games[0].Launch!.CreateStartInfo();
        Assert.Equal("heroic", gogRequest.FileName);
        Assert.Equal("heroic://launch?appName=123&runner=gog", Assert.Single(gogRequest.ArgumentList));
        Assert.Equal(temporary.Path, gogRequest.Environment["XDG_CONFIG_HOME"]);
        var flatpakRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, ".var", "app", "com.heroicgameslauncher.hgl", "config", "heroic")).FullName;
        Directory.CreateDirectory(Path.Combine(flatpakRoot, "gog_store"));
        File.Copy(installed, Path.Combine(flatpakRoot, "gog_store", "installed.json"));
        var flatpakGog = Assert.Single(HeroicGogDiscovery.Discover([flatpakRoot], default).Games).Launch!.CreateStartInfo();
        Assert.Equal("flatpak", flatpakGog.FileName);
        Assert.EndsWith("runner=gog", flatpakGog.ArgumentList[^1], StringComparison.Ordinal);
        File.WriteAllText(titlePath, "invalid optional metadata");
        result = HeroicGogDiscovery.Discover([heroic], default);
        Assert.Single(result.Games);
        Assert.Equal("GOG game 123", result.Games[0].Name);
        Assert.Equal(2, result.Warnings.Count);
        var shared = ProviderDiscovery.Discover(new LinuxLibraryState
            { LegendaryConfigDirectories = [Path.Combine(heroic, "legendaryConfig", "legendary")] }, default, false);
        Assert.Equal(GameProvider.Gog, Assert.Single(shared.Games).Identity.Provider);
        var explicitRoot = ProviderDiscovery.Discover(new LinuxLibraryState { HeroicConfigDirectories = [heroic] }, default, false);
        Assert.Equal(GameProvider.Gog, Assert.Single(explicitRoot.Games).Identity.Provider);
        Assert.Equal(before, File.ReadAllBytes(installed));
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(result.Sources).State);
        File.WriteAllText(installed, JsonSerializer.Serialize(new
        {
            installed = new[] { new { appName = "offline", install_path = Path.Combine(temporary.Path, "missing-game") } },
        }));
        var offline = HeroicGogDiscovery.Discover([heroic], default);
        Assert.Equal("offline", Assert.Single(offline.Games).Identity.Id);
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(offline.Sources).State);
        File.WriteAllText(installed, "{");
        Assert.Equal(DiscoverySourceState.Unavailable, Assert.Single(HeroicGogDiscovery.Discover([heroic], default).Sources).State);
    }

    [Fact]
    public void LegendaryDiscovery_InstalledMetadataAndLaunchRouting()
    {
        using var temporary = new TemporaryDirectory();
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var path = Path.Combine(temporary.Path, "installed.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["valid"] = new { app_name = "App42", title = "Legendary fixture", install_path = game },
            ["dlc"] = new { app_name = "DLC", title = "DLC", install_path = game, is_dlc = true },
            ["preload"] = new { app_name = "Preload", title = "Preload", install_path = game, is_preloaded = true },
            ["invalid"] = new { title = "Missing identity" },
        }));
        var before = File.ReadAllBytes(path);
        var result = LegendaryDiscovery.Discover([temporary.Path], default);
        var sharedDiscovery = ProviderDiscovery.Discover(new LinuxLibraryState { LegendaryConfigDirectories = [temporary.Path] }, default, false);
        Assert.Equal("app:App42", Assert.Single(sharedDiscovery.Games).Identity.Id);
        Assert.Single(result.Games);
        Assert.Single(result.Warnings);
        Assert.Equal("app:App42", result.Games[0].Identity.Id);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(DiscoverySourceState.Partial, Assert.Single(result.Sources).State);
        Assert.Contains(sharedDiscovery.Sources, source => source.Path == path && source.State == DiscoverySourceState.Partial);
        var disconnectedConfig = Directory.CreateDirectory(Path.Combine(temporary.Path, "disconnected-config")).FullName;
        var disconnectedRoot = Path.Combine(temporary.Path, "missing-game-directory");
        File.WriteAllText(Path.Combine(disconnectedConfig, "installed.json"), JsonSerializer.Serialize(new
        {
            installed = new { app_name = "Offline42", title = "Unavailable fixture", install_path = disconnectedRoot },
        }));
        var disconnected = LegendaryDiscovery.Discover([disconnectedConfig], default);
        Assert.Equal("app:Offline42", Assert.Single(disconnected.Games).Identity.Id);
        Assert.Equal(disconnectedRoot, disconnected.Games[0].InstallDirectory);
        Assert.Equal("Offline42", disconnected.Games[0].Launch?.AppName);
        Assert.Contains(disconnected.Warnings, warning => warning.Contains("unavailable", StringComparison.Ordinal));
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(disconnected.Sources).State);
        File.WriteAllText(Path.Combine(disconnectedConfig, "installed.json"), "{}");
        Assert.Equal(DiscoverySourceState.Complete, Assert.Single(LegendaryDiscovery.Discover([disconnectedConfig], default).Sources).State);
        File.WriteAllText(Path.Combine(disconnectedConfig, "installed.json"), "{");
        Assert.Equal(DiscoverySourceState.Unavailable, Assert.Single(LegendaryDiscovery.Discover([disconnectedConfig], default).Sources).State);
        Assert.Equal(
            DiscoverySourceState.Unavailable,
            Assert.Single(LegendaryDiscovery.Discover([Path.Combine(temporary.Path, "absent-config")], default).Sources).State);
        var metadata = Directory.CreateDirectory(Path.Combine(temporary.Path, "metadata")).FullName;
        var metadataPath = Path.Combine(metadata, "App42.json");
        File.WriteAllText(metadataPath, "{\"app_name\":\"App42\",\"metadata\":{\"id\":\"catalog42\"}}");
        var matched = Assert.Single(LegendaryDiscovery.Discover([temporary.Path], default).Games);
        Assert.Equal("catalog42", matched.Identity.Id);
        Assert.Equal("app:App42", Assert.Single(matched.IdentityAliases).Id);
        Assert.Equal("App42", matched.Launch?.AppName);
        File.WriteAllText(metadataPath, "{\"app_name\":\"OtherApp\",\"metadata\":{\"id\":\"wrong\"}}");
        var mismatched = LegendaryDiscovery.Discover([temporary.Path], default);
        Assert.Equal("app:App42", Assert.Single(mismatched.Games).Identity.Id);
        Assert.Equal(2, mismatched.Warnings.Count);
        var launch = result.Games[0].Launch!;
        var request = launch.CreateStartInfo();
        Assert.Equal("legendary", request.FileName);
        Assert.False(request.UseShellExecute);
        Assert.Equal(new[] { "launch", "App42" }, request.ArgumentList);
        Assert.Equal(temporary.Path, request.Environment["LEGENDARY_CONFIG_PATH"]);
        var heroicDirectory = Directory.CreateDirectory(Path.Combine(temporary.Path, "heroic", "legendaryConfig", "legendary")).FullName;
        File.Copy(path, Path.Combine(heroicDirectory, "installed.json"));
        var heroic = Assert.Single(LegendaryDiscovery.Discover([heroicDirectory], default).Games).Launch!;
        Assert.Equal(ProviderLauncher.Heroic, heroic.Launcher);
        Assert.Equal("heroic", heroic.CreateStartInfo().FileName);
        Assert.Equal("heroic://launch?appName=App42&runner=legendary", Assert.Single(heroic.CreateStartInfo().ArgumentList));
        var escaped = (heroic with { AppName = "Name & other=value" }).CreateStartInfo();
        Assert.Equal(temporary.Path, escaped.Environment["XDG_CONFIG_HOME"]);
        var executable = Path.Combine(temporary.Path, "Heroic fixture.AppImage");
        File.WriteAllText(executable, "fixture only; never executed");
        Assert.Equal(executable, heroic.CreateStartInfo(executable).FileName);
        Assert.Throws<InvalidOperationException>(() => heroic.CreateStartInfo(Path.Combine(temporary.Path, "missing.AppImage")));
        Assert.False(escaped.UseShellExecute);
        Assert.Contains("appName=Name%20%26%20other%3Dvalue&runner=legendary", Assert.Single(escaped.ArgumentList), StringComparison.Ordinal);
        var flatpakDirectory = Directory.CreateDirectory(Path.Combine(temporary.Path, ".var", "app", "com.heroicgameslauncher.hgl", "config", "heroic", "legendaryConfig", "legendary")).FullName;
        File.Copy(path, Path.Combine(flatpakDirectory, "installed.json"));
        var flatpakRequest = Assert.Single(LegendaryDiscovery.Discover([flatpakDirectory], default).Games).Launch!.CreateStartInfo();
        Assert.Equal("flatpak", flatpakRequest.FileName);
        Assert.Equal(new[] { "run", "com.heroicgameslauncher.hgl", "heroic://launch?appName=App42&runner=legendary" }, flatpakRequest.ArgumentList);
        foreach (var invalid in new[] { launch with { AppName = "--offline" }, launch with { ConfigurationDirectory = "relative" } })
        {
            Assert.Throws<InvalidOperationException>(() => invalid.CreateStartInfo());
        }
    }

    [Fact]
    public void WineRegistryReader_MultilineContinuationsDefaultValuesTypedStringsAndDeletions()
    {
        using var temporary = new TemporaryDirectory("lle-winereg-");
        var registryPath = Path.Combine(temporary.Path, "system.reg");
        File.WriteAllText(registryPath, """
            WINE REGISTRY Version 2

            [Software\\DeletedRoot] 1
            "Stay"="No"

            [Software\\DeletedRoot\\Child] 2
            "Nested"="Gone"

            [Software\\Keep] 3
            @="DefaultValue"
            "Multi"="LineOne \
              LineTwo"
            "EscapedTail"="EndsWithSlash\\"
            "Expanded"=str(2):"C:\\Program Files\\App"
            "MultiSzHex"=str(7):41,00,42,00,00,00,00,00

            [-Software\\DeletedRoot]
            """);

        var result = WineRegistryReader.Read(registryPath, _ => true, CancellationToken.None);
        Assert.Empty(result.Warnings);
        var kept = Assert.Single(result.Sections);
        Assert.Equal(@"Software\Keep", kept.Key);
        Assert.Equal("DefaultValue", kept.Values[string.Empty]);
        Assert.Equal("LineOne LineTwo", kept.Values["Multi"]);
        Assert.Equal(@"EndsWithSlash\", kept.Values["EscapedTail"]);
        Assert.Equal(@"C:\Program Files\App", kept.Values["Expanded"]);
        Assert.Equal("AB", kept.Values["MultiSzHex"]);
    }
}
