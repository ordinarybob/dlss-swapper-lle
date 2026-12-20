using System.Text.Json;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class EpicDiscoveryV2Tests
{
    [Fact]
    public void EpicDiscoveryV2_LastLineWinsFilteringArtworkAndLegacyDedup()
    {
        using var temporary = new TemporaryDirectory("lle-epic-v2-");
        var prefix = temporary.Path;
        var manifests = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "ProgramData", "Epic", "EpicGamesLauncher", "Data", "Manifests")).FullName;
        var legacyDir = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "LegacyGame")).FullName;
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "One"));
        var gameTwoDir = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "Two")).FullName;
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "Tool"));
        var gameSixDir = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "Six")).FullName;

        File.WriteAllText(Path.Combine(manifests, "legacy.item"), JsonSerializer.Serialize(new
        {
            AppCategories = new[] { "games" },
            CatalogItemId = "legacy-dup",
            DisplayName = "Legacy Game",
            InstallLocation = @"C:\Games\LegacyGame",
        }));

        var v2Dir = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "steamuser", "AppData", "Local", "com.epicgames.eglv2")).FullName;
        var cacheDir = Directory.CreateDirectory(Path.Combine(v2Dir, "cache", "prod")).FullName;
        var imagesDir = Directory.CreateDirectory(Path.Combine(v2Dir, "images")).FullName;
        var imageMd5 = "abcdef0123456789abcdef0123456789";
        var iconPath = Path.Combine(imagesDir, imageMd5 + ".jpg");
        File.WriteAllBytes(iconPath, [0xFF, 0xD8, 0xFF, 0xD9]);

        File.WriteAllText(Path.Combine(cacheDir, "catalog-cache.json"), JsonSerializer.Serialize(new
        {
            items = new Dictionary<string, object>
            {
                ["ns2:item-2"] = new
                {
                    title = "Game Two",
                    categories = new object[] { new { path = "games" } },
                    keyImages = new object[]
                    {
                        new { type = "DieselGameBoxTall", url = "https://example.invalid/two.jpg", md5 = imageMd5 },
                    },
                },
                ["tool-1"] = new
                {
                    title = "Editor Tool",
                    categories = new object[] { new { path = "applications" } },
                },
                ["item-6"] = new
                {
                    title = "Game Six",
                    categories = new[] { "games" },
                },
            },
        }));

        var lines = new[]
        {
            JsonSerializer.Serialize(new { installationId = "inst-1", complete = true, itemId = "item-1", @namespace = "ns1", appName = "AppOne", dir = @"C:\Games\One" }),
            JsonSerializer.Serialize(new { installationId = "inst-1", complete = false, itemId = "item-1", @namespace = "ns1", appName = "AppOne", dir = @"C:\Games\One" }),
            JsonSerializer.Serialize(new { installationId = "inst-2", complete = true, itemId = "item-2", @namespace = "ns2", appName = "AppTwo", dir = @"C:\Games\Two" }),
            JsonSerializer.Serialize(new { installationId = "inst-3", complete = true, parentInstallationId = "inst-2", itemId = "dlc-1", dir = @"C:\Games\Two" }),
            JsonSerializer.Serialize(new { installationId = "inst-4", complete = true, itemId = "tool-1", dir = @"C:\Games\Tool" }),
            JsonSerializer.Serialize(new { installationId = "inst-5", complete = true, itemId = "legacy-dup", @namespace = "ns-dup", dir = @"C:\Games\LegacyGame" }),
            JsonSerializer.Serialize(new { installationId = "inst-6", complete = true, itemId = "item-6", dir = @"C:\Games\Six" }),
        };
        File.WriteAllLines(Path.Combine(v2Dir, "installations.jsonl"), lines);

        var result = EpicDiscovery.Discover([prefix], CancellationToken.None);
        Assert.Equal(3, result.Games.Count);

        var legacy = result.Games.Single(game => game.Identity.Id == "legacy-dup");
        Assert.Equal("Legacy Game", legacy.Name);
        Assert.Equal(legacyDir, legacy.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());

        var gameTwo = result.Games.Single(game => game.Identity.Id == "item-2");
        Assert.Equal("Game Two", gameTwo.Name);
        Assert.Equal(gameTwoDir, gameTwo.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal(Path.GetFullPath(iconPath), gameTwo.LocalIconPath);
        Assert.Equal("https://example.invalid/two.jpg", gameTwo.CoverUrl);

        var gameSix = result.Games.Single(game => game.Identity.Id == "item-6");
        Assert.Equal("Game Six", gameSix.Name);
        Assert.Equal(gameSixDir, gameSix.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.DoesNotContain(result.Games, game => game.Identity.Id is "item-1" or "dlc-1" or "tool-1");
    }
}
