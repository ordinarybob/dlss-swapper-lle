using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using SQLite;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class LutrisDiscoveryTests
{
    [Fact]
    public void LutrisDiscovery_SqliteYamlEnrichmentCoverArtAndFallback()
    {
        using var temporary = new TemporaryDirectory("lle-lutris-");
        var lutrisDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "lutris")).FullName;
        var gamesConfigDir = Directory.CreateDirectory(Path.Combine(lutrisDir, "games")).FullName;
        var coverArtDir = Directory.CreateDirectory(Path.Combine(lutrisDir, "coverart")).FullName;

        var directGameDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "DirectGame")).FullName;
        var winePrefix = Directory.CreateDirectory(Path.Combine(temporary.Path, "WinePrefix")).FullName;
        var wineGameDir = Directory.CreateDirectory(Path.Combine(winePrefix, "drive_c", "Games", "WineLutris")).FullName;

        var jpgCover = Path.Combine(coverArtDir, "cyber-test.jpg");
        var pngCover = Path.Combine(coverArtDir, "wine-slug.png");
        File.WriteAllBytes(jpgCover, [0xFF, 0xD8, 0xFF, 0xD9]);
        File.WriteAllBytes(pngCover, [0x89, 0x50, 0x4E, 0x47]);

        File.WriteAllText(Path.Combine(gamesConfigDir, "yaml-wine-game.yml"), $"""
            name: Wine Lutris Game
            game:
              prefix: '{winePrefix}'
              exe: 'C:\Games\WineLutris\game.exe'
            """);

        var dbPath = Path.Combine(lutrisDir, "pga.db");
        using (var db = new SQLiteConnection(dbPath))
        {
            db.Execute("""
                CREATE TABLE games (
                    id INTEGER PRIMARY KEY,
                    name TEXT,
                    slug TEXT,
                    runner TEXT,
                    executable TEXT,
                    directory TEXT,
                    configpath TEXT,
                    installed INTEGER
                )
                """);
            db.Execute(
                "INSERT INTO games (id, name, slug, runner, executable, directory, configpath, installed) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                42, "Cyber Test", "cyber-test", "wine", "", directGameDir, "missing-config", 1);
            db.Execute(
                "INSERT INTO games (id, name, slug, runner, executable, directory, configpath, installed) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                43, "Wine Enriched", "wine-slug", "wine", "", "", "yaml-wine-game", 1);
            db.Execute(
                "INSERT INTO games (id, name, slug, runner, executable, directory, configpath, installed) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                44, "Uninstalled Game", "removed-game", "wine", "", directGameDir, "", 0);
        }

        var result = LutrisDiscovery.Discover([lutrisDir], CancellationToken.None, includeDefaults: false);
        Assert.Equal(2, result.Games.Count);
        Assert.DoesNotContain(result.Games, game => game.Name == "Uninstalled Game");

        var cyber = result.Games.Single(game => game.Identity.Id == "42");
        Assert.Equal(GameProvider.Lutris, cyber.Identity.Provider);
        Assert.Equal(directGameDir, cyber.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal(Path.GetFullPath(jpgCover), cyber.LocalIconPath);

        var wineGame = result.Games.Single(game => game.Identity.Id == "43");
        Assert.Equal("Wine Enriched", wineGame.Name);
        Assert.Equal(wineGameDir, wineGame.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal(Path.GetFullPath(winePrefix), wineGame.WinePrefix);
        Assert.Equal(Path.GetFullPath(pngCover), wineGame.LocalIconPath);

        var yamlOnlyDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "lutris-yaml-only")).FullName;
        var yamlOnlyGames = Directory.CreateDirectory(Path.Combine(yamlOnlyDir, "games")).FullName;
        var fallbackGameDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "FallbackGame")).FullName;
        File.WriteAllText(Path.Combine(yamlOnlyGames, "fallback-game.yml"), $"""
            name: Fallback YAML Game
            slug: fallback-game
            game:
              working_dir: '{fallbackGameDir}'
            """);

        var fallbackResult = LutrisDiscovery.Discover([yamlOnlyDir], CancellationToken.None, includeDefaults: false);
        var fallbackGame = Assert.Single(fallbackResult.Games);
        Assert.Equal("fallback-game", fallbackGame.Identity.Id);
        Assert.Equal("Fallback YAML Game", fallbackGame.Name);
        Assert.Equal(fallbackGameDir, fallbackGame.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());

        var preset = new DlssPresetSelection { SuperResolution = "l" };
        var nativeStart = ProviderLaunch.ForLutris("42", isFlatpak: false).CreateStartInfo(dlssPresets: preset);
        Assert.Equal("lutris", nativeStart.FileName);
        Assert.Equal(new[] { "lutris:rungameid/42" }, nativeStart.ArgumentList);
        Assert.Equal(LinuxDlssPresets.BuildDrsSettingsValue(preset), nativeStart.Environment[LinuxDlssPresets.DrsSettingsEnvironmentVariable]);

        var flatpakStart = ProviderLaunch.ForLutris("my-slug", isFlatpak: true).CreateStartInfo(dlssPresets: preset);
        Assert.Equal("flatpak", flatpakStart.FileName);
        Assert.Equal(new[] { "run", "net.lutris.Lutris", "lutris:rungame/my-slug" }, flatpakStart.ArgumentList);
        Assert.Equal(LinuxDlssPresets.BuildDrsSettingsValue(preset), flatpakStart.Environment[LinuxDlssPresets.DrsSettingsEnvironmentVariable]);
    }
}
