using System.Text;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class UbisoftFallbackDiscoveryTests
{
    [Fact]
    public void UbisoftDiscovery_PrefersNewestCacheAndFallsBackToInstallStateAndFolderName()
    {
        using var temporary = new TemporaryDirectory("lle-ubisoft-fallback-");
        var prefix = temporary.Path;
        var launcherCacheDir = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Launcher", "cache", "configuration")).FullName;
        var localCacheDir = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Local", "Ubisoft Game Launcher", "cache", "configuration")).FullName;
        var game101 = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "ConfiguredDir")).FullName;
        var game102 = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "StateDir")).FullName;
        var game103 = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "Folder Fallback Game")).FullName;

        File.WriteAllText(Path.Combine(prefix, "user.reg"), """
            WINE REGISTRY Version 2
            [Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Shell Folders] 1234
            "Local AppData"="C:\\Local"
            """);
        File.WriteAllText(Path.Combine(prefix, "system.reg"), """
            WINE REGISTRY Version 2
            [Software\\Wow6432Node\\Ubisoft\\Launcher] 1234
            "InstallDir"="C:\\Launcher"
            [Software\\Wow6432Node\\Ubisoft\\Launcher\\Installs\\101] 1234
            "InstallDir"="C:\\Games\\ConfiguredDir"
            [Software\\Wow6432Node\\Ubisoft\\Launcher\\Installs\\102] 1234
            "InstallDir"="C:\\Games\\StateDir"
            [Software\\Wow6432Node\\Ubisoft\\Launcher\\Installs\\103] 1234
            "InstallDir"="C:\\Games\\Folder Fallback Game"
            """);

        var oldCache = Path.Combine(launcherCacheDir, "configurations");
        var newCache = Path.Combine(localCacheDir, "configurations");
        File.WriteAllBytes(oldCache, BuildConfigRecord(101, "root:\n  installer:\n    game_identifier: 'Older Cache Game'\n  start_game: {}\n"));
        File.WriteAllBytes(newCache, BuildConfigRecord(101, "root:\n  installer:\n    game_identifier: 'Newer Cache Game'\n  start_game: {}\n"));
        File.SetLastWriteTimeUtc(oldCache, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(newCache, DateTime.UtcNow);

        File.WriteAllBytes(Path.Combine(game102, "uplay_install.state"), BuildInstallStateField22("State Fallback Game"));

        var mixed = UbisoftPrefixDiscovery.Discover([prefix], CancellationToken.None);
        Assert.Equal(3, mixed.Games.Count);
        Assert.Equal("Newer Cache Game", mixed.Games.Single(game => game.Identity.Id == "101").Name);
        Assert.Equal(game101, mixed.Games.Single(game => game.Identity.Id == "101").InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal("State Fallback Game", mixed.Games.Single(game => game.Identity.Id == "102").Name);
        Assert.Equal(game102, mixed.Games.Single(game => game.Identity.Id == "102").InstallDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal("Folder Fallback Game", mixed.Games.Single(game => game.Identity.Id == "103").Name);
        Assert.Equal(game103, mixed.Games.Single(game => game.Identity.Id == "103").InstallDirectory, ignoreCase: OperatingSystem.IsWindows());

        File.Delete(oldCache);
        File.Delete(newCache);
        var noCache = UbisoftPrefixDiscovery.Discover([prefix], CancellationToken.None);
        Assert.Equal(3, noCache.Games.Count);
        Assert.Equal("ConfiguredDir", noCache.Games.Single(game => game.Identity.Id == "101").Name);
        Assert.Equal("State Fallback Game", noCache.Games.Single(game => game.Identity.Id == "102").Name);
        Assert.Equal("Folder Fallback Game", noCache.Games.Single(game => game.Identity.Id == "103").Name);
    }

    private static byte[] BuildConfigRecord(byte installId, string yaml)
    {
        var payload = Encoding.UTF8.GetBytes(yaml);
        var body = new List<byte> { 8, installId, 16, installId, 26 };
        body.AddRange(EncodeVarint((ulong)payload.Length));
        body.AddRange(payload);
        var record = new List<byte> { 10 };
        record.AddRange(EncodeVarint((ulong)body.Count));
        record.AddRange(body);
        return record.ToArray();
    }

    private static byte[] BuildInstallStateField22(string gameName)
    {
        var nameBytes = Encoding.UTF8.GetBytes(gameName);
        var data = new List<byte> { 0x08, 0x05 }; // unknown field 1 varint
        data.AddRange(EncodeVarint((22UL << 3) | 2UL)); // field 22, wire type 2
        data.AddRange(EncodeVarint((ulong)nameBytes.Length));
        data.AddRange(nameBytes);
        return data.ToArray();
    }

    private static IEnumerable<byte> EncodeVarint(ulong value)
    {
        do
        {
            var next = (byte)(value & 0x7F);
            value >>= 7;
            if (value > 0)
            {
                next |= 0x80;
            }
            yield return next;
        }
        while (value > 0);
    }
}
