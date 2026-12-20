using DLSS_Swapper.Data.ManuallyAdded;
using Xunit;

namespace DllRegistry.Tests;

public sealed class ExecutableRankingTests
{
    static readonly ManualLaunchManifest.ExecutableMetadata EmptyMetadata = new("", "", "");

    static void AssertFirst(string title, string expected, params string[] names)
    {
        var candidates = names.Select(name => new ManualLaunchManifest.Candidate(name, name)).ToArray();
        foreach (var order in new[] { candidates, candidates.Reverse().ToArray() })
        {
            var ranked = ManualLaunchManifest.RankCandidates(order, title, _ => EmptyMetadata);
            Assert.NotEmpty(ranked);
            Assert.Equal(expected, ranked[0].Path);
        }
    }

    [Fact]
    public void RankCandidates_PrefersBestTitleAndAcronymMatchesOverHelpers()
    {
        AssertFirst("Resident Evil 9", "re9.exe", "InstallerMessage.exe", "watchdog.exe", "re9.exe", "re8.exe", "steamclient_loader_x64.exe");
        AssertFirst("Silver River 12", "sr12.exe", "SilverRiver2.exe", "sr12.exe", "SilverRiver12Helper.exe", "random.exe");
        AssertFirst("Northern Sky IV", "ns4.exe", "ns5.exe", "NorthernSkyEditor.exe", "ns4.exe");
        AssertFirst("Baldurs Gate 3", "bg3.exe", "BaldursGate3Updater.exe", "bg3.exe", "launcher.exe");
        AssertFirst("Baldur's Gate 3", "bg3.exe", "bg2.exe", "BaldursGate3Updater.exe", "bg3.exe", "launcher.exe");
        AssertFirst("Alan Wake 2", "AlanWake2-Win64-Shipping.exe", "AlanWake2Helper.exe", "AlanWake2-Win64-Shipping.exe", "AlanWake2Launcher.exe");
        AssertFirst("Alan Wake 2", "Wake-Win64-Shipping.exe", "Launcher.exe", "Wake-Win64-Shipping.exe");
        AssertFirst("Unrelated game", "citron.exe", "citron-cmd.exe", "citron.exe");
        AssertFirst("Crash Bandicoot", "CrashBandicoot.exe", "CrashReport.exe", "CrashBandicoot.exe", "other.exe");
        AssertFirst("Example Remastered", "example.exe", "other.exe", "example.exe");
        AssertFirst("Unrelated adventure", "emu.exe", "QtWebEngineProcess.exe", "shader_tool.exe",
            "emu-room.exe", "emu-cmd.exe", "emu.exe", "netImguiServer.exe", "crs-uploader.exe");
        AssertFirst("Unrelated adventure", "emu_ea.exe", "emu-room_ea.exe", "emu-cmd_ea.exe", "emu_ea.exe");
        AssertFirst("Unrelated adventure", "emu.exe", "emu-server.exe", "emu-dedicated.exe", "emu-console.exe", "emu.exe");
        AssertFirst("Silent Hill 2 Enhanced Edition", "sh2pc.exe", "SH2Config.exe", "sh2pc.exe");
        AssertFirst("Test game", "Game.exe", "gamelaunchhelper.exe", "CefSharp.BrowserSubprocess.exe",
            "GamingRepairTool.exe", "UnityCrashHandler64.exe", "Game.exe");
    }

    [Fact]
    public void RankCandidates_HandlesWave1To2UtilitiesChainedCompanionsTieBreaksAndLeadingRomanNumerals()
    {
        // vcredist / dxsetup filtered
        AssertFirst("Action Game", "ActionGame.exe", "vcredist_x64.exe", "DXSETUP.exe", "ActionGame.exe");
        Assert.Empty(ManualLaunchManifest.RankCandidates(
            [new("vcredist_x64.exe", "vcredist_x64.exe"), new("dxsetup.exe", "dxsetup.exe")],
            "Action Game",
            _ => EmptyMetadata));

        // Chained companion stripping: app-server-dedicated.exe excluded when app.exe exists
        var chained = ManualLaunchManifest.RankCandidates(
            [new("app.exe", "app.exe"), new("app-server-dedicated.exe", "app-server-dedicated.exe")],
            "App",
            _ => EmptyMetadata);
        Assert.Single(chained);
        Assert.Equal("app.exe", chained[0].Path);

        // win64/x64/dx12 tie-break over win32/dx11
        AssertFirst("Chronicle", "Chronicle-Win64.exe", "Chronicle-Win32.exe", "Chronicle-Win64.exe");
        AssertFirst("Chronicle", "Chronicle-x64.exe", "Chronicle-x86.exe", "Chronicle-x64.exe");
        AssertFirst("Chronicle", "Chronicle-DX12.exe", "Chronicle-DX11.exe", "Chronicle-DX12.exe");

        // Leading "V" and "X" must not be mangled into "5" or "10"
        AssertFirst("V Rising", "VRising.exe", "5Rising.exe", "VRising.exe");
        AssertFirst("X-COM", "XCOM.exe", "10COM.exe", "XCOM.exe");
    }

    [Theory]
    [InlineData("QtWebEngineProcess.exe")]
    [InlineData("CefSharp.BrowserSubprocess.exe")]
    [InlineData("shader_tool.exe")]
    [InlineData("ShaderCompiler.exe")]
    [InlineData("GamingRepairTool.exe")]
    [InlineData("SH2Config.exe")]
    [InlineData("netImguiServer.exe")]
    [InlineData("crs-uploader.exe")]
    [InlineData("gamelaunchhelper.exe")]
    [InlineData("UnityCrashHandler64.exe")]
    public void RankCandidates_RejectsStandaloneHelpers(string helper)
    {
        var helperOnly = ManualLaunchManifest.RankCandidates(
            [new(helper, helper)],
            Path.GetFileNameWithoutExtension(helper),
            _ => EmptyMetadata);
        Assert.Empty(helperOnly);
    }

    [Fact]
    public void RankCandidates_HandlesCompanionsCounterexamplesAndMetadata()
    {
        var companions = ManualLaunchManifest.RankCandidates(
            new[] { "emu.exe", "emu-room.exe", "emu-server.exe", "emu-dedicated.exe", "emu-console.exe", "emu-cmd.exe" }
                .Select(name => new ManualLaunchManifest.Candidate(name, name)),
            "Unrelated adventure",
            _ => EmptyMetadata);
        Assert.True(companions.Select(c => c.Path).ToHashSet().SetEquals(["emu.exe", "emu-console.exe", "emu-cmd.exe"]));

        foreach (var title in new[] { "The Room", "Process", "Shader", "Tool", "Server", "Console", "Repair", "Control" })
        {
            AssertFirst(title, title + ".exe", title + ".exe");
        }

        AssertFirst("App", "app.exe", "backup/app.exe", "app.exe");

        var qtGame = ManualLaunchManifest.RankCandidates(
            [new("MyGame.exe", "MyGame.exe")],
            "My Game",
            _ => new("Qt5", "C++ Application Development Framework", ""));
        Assert.Single(qtGame);

        var unrelatedRoom = ManualLaunchManifest.RankCandidates(
            [new("other/emu.exe", "other/emu.exe"), new("emu-room.exe", "emu-room.exe")],
            "Emu Room",
            _ => EmptyMetadata);
        Assert.Contains(unrelatedRoom, c => c.Path == "emu-room.exe");

        var renamedHelper = ManualLaunchManifest.RankCandidates(
            [new("renamed.exe", "renamed.exe"), new("game.exe", "game.exe")],
            "Game",
            path => path == "renamed.exe" ? new("Game", "Game", "QtWebEngineProcess.exe") : EmptyMetadata);
        Assert.Single(renamedHelper);
        Assert.Equal("game.exe", renamedHelper[0].Path);

        var metadataCandidates = new[] { "random.exe", "bh7.exe", "BeyondHorizonHelper.exe", "tool.exe" }
            .Select(name => new ManualLaunchManifest.Candidate(name, name));
        var metadataRank = ManualLaunchManifest.RankCandidates(
            metadataCandidates,
            "Beyond Horizon",
            path => path == "bh7.exe"
                ? new("Beyond Horizon", "Beyond Horizon", "")
                : path == "tool.exe"
                    ? new("Beyond Horizon", "Crash Reporter", "")
                    : EmptyMetadata);
        Assert.Equal("bh7.exe", metadataRank[0].Path);
        Assert.DoesNotContain(metadataRank, c => c.Path == "tool.exe");
    }

    [Fact]
    public void FindCandidates_DiscoversDeepAndLateEntriesWhileSkippingSupportDirectories()
    {
        var root = Directory.CreateTempSubdirectory("lle-executable-ranking-").FullName;
        try
        {
            var deep = root;
            for (var i = 0; i < 9; i++)
            {
                deep = Directory.CreateDirectory(Path.Combine(deep, "nested")).FullName;
            }

            var target = Path.Combine(deep, "DeepGame.exe");
            File.WriteAllBytes(target, []);
            for (var i = 0; i < 1005; i++)
            {
                File.WriteAllBytes(Path.Combine(root, $"extra{i:D4}.exe"), []);
            }

            var found = ManualLaunchManifest.FindCandidates(root, "Deep Game");
            Assert.Equal(1006, found.Count);
            Assert.Equal(target, found[0].Path);

            var artbook = Directory.CreateDirectory(Path.Combine(root, "Digital Artbook")).FullName;
            File.WriteAllBytes(Path.Combine(artbook, "DeepGame.exe"), []);
            var redist = Directory.CreateDirectory(Path.Combine(root, "_Redist")).FullName;
            File.WriteAllBytes(Path.Combine(redist, "DeepGame.exe"), []);

            found = ManualLaunchManifest.FindCandidates(root, "Deep Game", [artbook, redist]);
            Assert.Equal(1006, found.Count);
            Assert.Equal(target, found[0].Path);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
