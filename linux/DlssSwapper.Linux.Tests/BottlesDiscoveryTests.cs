using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class BottlesDiscoveryTests
{
    [Fact]
    public void BottlesDiscovery_NativeAndFlatpakProgramsAndLaunchStartInfo()
    {
        using var temporary = new TemporaryDirectory("lle-bottles-");
        var nativeRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "native-bottles")).FullName;
        var nativeBottle = Directory.CreateDirectory(Path.Combine(nativeRoot, "GamingBottle")).FullName;
        var wineGameDir = Directory.CreateDirectory(Path.Combine(nativeBottle, "drive_c", "Games", "WineGame")).FullName;
        var linuxGameDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "LinuxGame")).FullName;
        var linuxExe = Path.Combine(linuxGameDir, "game.exe");

        File.WriteAllText(Path.Combine(nativeBottle, "bottle.yml"), $"""
            Name: Gaming Bottle
            External_Programs:
              prog-wine:
                id: prog-wine
                name: Wine Game
                folder: 'C:\Games\WineGame'
              prog-linux:
                id: prog-linux
                name: Linux Path Game
                path: '{linuxExe}'
              prog-removed:
                id: prog-removed
                name: Removed Game
                folder: 'C:\Games\WineGame'
                removed: true
            """);

        var flatpakRoot = Directory.CreateDirectory(
            Path.Combine(temporary.Path, ".var", "app", "com.usebottles.bottles", "data", "bottles", "bottles")).FullName;
        var flatpakBottle = Directory.CreateDirectory(Path.Combine(flatpakRoot, "DeckBottle")).FullName;
        var flatpakGameDir = Directory.CreateDirectory(Path.Combine(flatpakBottle, "drive_c", "Games", "FlatpakGame")).FullName;
        File.WriteAllText(Path.Combine(flatpakBottle, "bottle.yml"), """
            Name: Deck Bottle
            External_Programs:
              prog-fp:
                id: prog-fp
                name: Flatpak Game
                folder: 'C:\Games\FlatpakGame'
            """);

        var result = BottlesDiscovery.Discover([nativeRoot, flatpakRoot], CancellationToken.None, includeDefaults: false);
        Assert.Equal(3, result.Games.Count);
        Assert.DoesNotContain(result.Games, game => game.Name == "Removed Game");

        var wineGame = result.Games.Single(game => game.Name == "Wine Game");
        Assert.Equal(GameProvider.Bottles, wineGame.Identity.Provider);
        Assert.Equal(wineGameDir, wineGame.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.False(wineGame.Launch!.IsFlatpak);

        var linuxGame = result.Games.Single(game => game.Name == "Linux Path Game");
        Assert.Equal(linuxGameDir, linuxGame.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());

        var flatpakGame = result.Games.Single(game => game.Name == "Flatpak Game");
        Assert.Equal(flatpakGameDir, flatpakGame.InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.True(flatpakGame.Launch!.IsFlatpak);

        var preset = new DlssPresetSelection { SuperResolution = "k" };
        var nativeStart = wineGame.Launch.CreateStartInfo(dlssPresets: preset);
        Assert.Equal("bottles-cli", nativeStart.FileName);
        Assert.Equal(new[] { "run", "-b", "Gaming Bottle", "-p", "Wine Game" }, nativeStart.ArgumentList);
        Assert.Equal(LinuxDlssPresets.BuildDrsSettingsValue(preset), nativeStart.Environment[LinuxDlssPresets.DrsSettingsEnvironmentVariable]);

        var flatpakStart = flatpakGame.Launch.CreateStartInfo(dlssPresets: preset);
        Assert.Equal("flatpak", flatpakStart.FileName);
        Assert.Equal(new[] { "run", "--command=bottles-cli", "com.usebottles.bottles", "run", "-b", "Deck Bottle", "-p", "Flatpak Game" }, flatpakStart.ArgumentList);
        Assert.Equal(LinuxDlssPresets.BuildDrsSettingsValue(preset), flatpakStart.Environment[LinuxDlssPresets.DrsSettingsEnvironmentVariable]);

        var missingLaunch = ProviderLaunch.ForBottles(Path.Combine(temporary.Path, "missing-bottle"), "Missing", "Game", isFlatpak: false);
        Assert.Throws<InvalidOperationException>(() => missingLaunch.CreateStartInfo());
    }
}
