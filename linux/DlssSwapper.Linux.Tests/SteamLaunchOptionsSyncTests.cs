using System.Text;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class SteamLaunchOptionsSyncTests
{
    private const string PresetKDrs =
        "NGX_DLSS_SR_OVERRIDE=on,NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_k";

    private const string PresetEDrs =
        "NGX_DLSS_RR_OVERRIDE=on,NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_e";

    [Fact]
    public void MergeLaunchOptions_EmptyInput_ProducesDrsAndCommand()
    {
        var preset = new DlssPresetSelection { SuperResolution = "k" };

        var mergedFromNull = SteamLaunchOptionsSync.MergeLaunchOptions(null, preset);
        var mergedFromEmpty = SteamLaunchOptionsSync.MergeLaunchOptions("   ", preset);

        var expected = $"DXVK_NVAPI_DRS_SETTINGS=\"{PresetKDrs}\" %command%";
        Assert.Equal(expected, mergedFromNull);
        Assert.Equal(expected, mergedFromEmpty);
    }

    [Fact]
    public void MergeLaunchOptions_PreservesWrappersEnvVarsAndPostCommandArgs()
    {
        var preset = new DlssPresetSelection { SuperResolution = "k" };
        const string existing = "PROTON_ENABLE_NVAPI=1 mangohud gamemoderun %command% --launcher-skip -fullscreen";

        var merged = SteamLaunchOptionsSync.MergeLaunchOptions(existing, preset);

        Assert.Equal(
            $"DXVK_NVAPI_DRS_SETTINGS=\"{PresetKDrs}\" PROTON_ENABLE_NVAPI=1 mangohud gamemoderun %command% --launcher-skip -fullscreen",
            merged);
    }

    [Theory]
    [InlineData("DXVK_NVAPI_DRS_SETTINGS=\"NGX_DLSS_RR_OVERRIDE=on,NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_a,CUSTOM_KEY=1,OTHER=2\" mangohud %command%")]
    [InlineData("DXVK_NVAPI_DRS_SETTINGS=CUSTOM_KEY=1,OTHER=2 mangohud %command%")]
    [InlineData("DXVK_NVAPI_DRS_SETTINGS='NGX_DLSS_RR_OVERRIDE=on,CUSTOM_KEY=1,OTHER=2' mangohud %command%")]
    public void MergeLaunchOptions_ReplacesExistingQuotedUnquotedAndSingleQuotedDrs(string existing)
    {
        var preset = new DlssPresetSelection { RayReconstruction = "e" };

        var merged = SteamLaunchOptionsSync.MergeLaunchOptions(existing, preset);

        Assert.Equal($"DXVK_NVAPI_DRS_SETTINGS=\"CUSTOM_KEY=1,OTHER=2,{PresetEDrs}\" mangohud %command%", merged);
        Assert.DoesNotContain("render_preset_a", merged, StringComparison.Ordinal);
        Assert.Contains("CUSTOM_KEY=1,OTHER=2", merged, StringComparison.Ordinal);

        var cleared = SteamLaunchOptionsSync.MergeLaunchOptions(merged, null);
        Assert.Equal("DXVK_NVAPI_DRS_SETTINGS=\"CUSTOM_KEY=1,OTHER=2\" mangohud %command%", cleared);
        Assert.DoesNotContain("NGX_DLSS_RR_OVERRIDE", cleared, StringComparison.Ordinal);
    }

    [Fact]
    public void MergeLaunchOptions_ClearingReturnsEmptyWhenOnlyCommandRemains_AndPreservesWrappersOtherwise()
    {
        var clearedOnly = SteamLaunchOptionsSync.MergeLaunchOptions(
            $"DXVK_NVAPI_DRS_SETTINGS=\"{PresetKDrs}\" %command%",
            null);
        Assert.Equal(string.Empty, clearedOnly);

        var clearedDefault = SteamLaunchOptionsSync.MergeLaunchOptions(
            $"DXVK_NVAPI_DRS_SETTINGS=\"{PresetKDrs}\" %command%",
            new DlssPresetSelection { SuperResolution = "default" });
        Assert.Equal(string.Empty, clearedDefault);

        var clearedWithWrappers = SteamLaunchOptionsSync.MergeLaunchOptions(
            $"DXVK_NVAPI_DRS_SETTINGS=\"{PresetKDrs}\" mangohud gamemoderun %command% --skip-intro",
            null);
        Assert.Equal("mangohud gamemoderun %command% --skip-intro", clearedWithWrappers);
    }

    [Fact]
    public void UpdateLocalConfigVdfText_PreservesCommentsUnrelatedAppsNestedObjectsAndLargeTokens()
    {
        var largeToken = new string('X', 80 * 1024);
        var original =
            "// Leading Steam localconfig comment\n" +
            "\"UserLocalConfigStore\"\n" +
            "{\n" +
            "\t\"Software\"\n" +
            "\t{\n" +
            "\t\t\"Valve\"\n" +
            "\t\t{\n" +
            "\t\t\t\"Steam\"\n" +
            "\t\t\t{\n" +
            "\t\t\t\t\"BigBlob\"\t\t\"" + largeToken + "\"\n" +
            "\t\t\t\t\"apps\"\n" +
            "\t\t\t\t{\n" +
            "\t\t\t\t\t// Unrelated app comment\n" +
            "\t\t\t\t\t\"9999\"\n" +
            "\t\t\t\t\t{\n" +
            "\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000000\"\n" +
            "\t\t\t\t\t\t\"LaunchOptions\"\t\t\"mangohud %command%\"\n" +
            "\t\t\t\t\t\t\"autocloud\"\n" +
            "\t\t\t\t\t\t{\n" +
            "\t\t\t\t\t\t\t\"lastlaunch\"\t\t\"1700000001\"\n" +
            "\t\t\t\t\t\t}\n" +
            "\t\t\t\t\t}\n" +
            "\t\t\t\t\t\"1001\"\n" +
            "\t\t\t\t\t{\n" +
            "\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000010\"\n" +
            "\t\t\t\t\t\t\"autocloud\"\n" +
            "\t\t\t\t\t\t{\n" +
            "\t\t\t\t\t\t\t\"lastexit\"\t\t\"1700000020\"\n" +
            "\t\t\t\t\t\t}\n" +
            "\t\t\t\t\t}\n" +
            "\t\t\t\t\t\"1002\"\n" +
            "\t\t\t\t\t{\n" +
            "\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000030\"\n" +
            "\t\t\t\t\t\t\"LaunchOptions\"\t\t\"gamemoderun %command% -dx12\"\n" +
            "\t\t\t\t\t}\n" +
            "\t\t\t\t\t\"1003\"\n" +
            "\t\t\t\t\t{\n" +
            "\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000040\"\n" +
            "\t\t\t\t\t\t\"LaunchOptions\"\t\t\"DXVK_NVAPI_DRS_SETTINGS=\\\"NGX_DLSS_SR_OVERRIDE=on\\\" %command%\"\n" +
            "\t\t\t\t\t}\n" +
            "\t\t\t\t}\n" +
            "\t\t\t}\n" +
            "\t\t}\n" +
            "\t}\n" +
            "}\n";

        var presets = new Dictionary<string, DlssPresetSelection?>(StringComparer.Ordinal)
        {
            ["1001"] = new DlssPresetSelection { SuperResolution = "k" },
            ["1002"] = new DlssPresetSelection { RayReconstruction = "e" },
            ["1003"] = null,
        };

        var updated = SteamLaunchOptionsSync.UpdateLocalConfigVdfText(original, presets, out var changedCount);

        Assert.Equal(3, changedCount);
        Assert.Contains("// Leading Steam localconfig comment\n", updated, StringComparison.Ordinal);
        Assert.Contains("// Unrelated app comment\n", updated, StringComparison.Ordinal);
        Assert.Contains($"\"BigBlob\"\t\t\"{largeToken}\"\n", updated, StringComparison.Ordinal);
        Assert.Contains(
            "\t\t\t\t\t\"9999\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000000\"\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"mangohud %command%\"\n\t\t\t\t\t\t\"autocloud\"\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\t\"lastlaunch\"\t\t\"1700000001\"\n\t\t\t\t\t\t}\n\t\t\t\t\t}\n",
            updated,
            StringComparison.Ordinal);

        // App 1001: inserted LaunchOptions with matching 6-tab indentation and preserved autocloud.
        Assert.Contains(
            $"\t\t\t\t\t\t\"LaunchOptions\"\t\t\"DXVK_NVAPI_DRS_SETTINGS=\\\"{PresetKDrs}\\\" %command%\"\n\t\t\t\t\t}}\n",
            updated,
            StringComparison.Ordinal);
        Assert.Contains("\"lastexit\"\t\t\"1700000020\"", updated, StringComparison.Ordinal);

        // App 1002: updated existing LaunchOptions preserving gamemoderun and -dx12.
        Assert.Contains(
            $"\t\t\t\t\t\t\"LaunchOptions\"\t\t\"DXVK_NVAPI_DRS_SETTINGS=\\\"{PresetEDrs}\\\" gamemoderun %command% -dx12\"\n",
            updated,
            StringComparison.Ordinal);

        // App 1003: removed LaunchOptions line cleanly when cleared to empty.
        Assert.Contains(
            "\t\t\t\t\t\"1003\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000040\"\n\t\t\t\t\t}\n",
            updated,
            StringComparison.Ordinal);

        // Re-running with identical presets makes zero edits and returns byte-identical text.
        var secondPass = SteamLaunchOptionsSync.UpdateLocalConfigVdfText(updated, presets, out var secondChanges);
        Assert.Equal(0, secondChanges);
        Assert.Equal(updated, secondPass);
    }

    [Fact]
    public void Sync_WritesBackupAndAtomicallyUpdates_RespectsDryRun_AndRefusesWhenSteamRunning()
    {
        using var temp = new TemporaryDirectory("lle-steam-sync-");
        var gameDir = Directory.CreateDirectory(Path.Combine(temp.Path, "steamapps", "common", "SyncGame")).FullName;
        var configDir = Directory.CreateDirectory(Path.Combine(temp.Path, "userdata", "4242", "config")).FullName;
        var vdfPath = Path.Combine(configDir, "localconfig.vdf");
        var originalVdf =
            "\"UserLocalConfigStore\"\n" +
            "{\n" +
            "\t\"Software\"\n" +
            "\t{\n" +
            "\t\t\"Valve\"\n" +
            "\t\t{\n" +
            "\t\t\t\"Steam\"\n" +
            "\t\t\t{\n" +
            "\t\t\t\t\"apps\"\n" +
            "\t\t\t\t{\n" +
            "\t\t\t\t\t\"1091500\"\n" +
            "\t\t\t\t\t{\n" +
            "\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000000\"\n" +
            "\t\t\t\t\t}\n" +
            "\t\t\t\t}\n" +
            "\t\t\t}\n" +
            "\t\t}\n" +
            "\t}\n" +
            "}\n";
        var originalBytes = Encoding.UTF8.GetBytes(originalVdf);
        File.WriteAllBytes(vdfPath, originalBytes);

        var state = new LinuxLibraryState
        {
            GlobalDlssPresets = new DlssPresetSelection { SuperResolution = "k" },
        };
        var steamGames = new[]
        {
            new SteamGame("1091500", "SyncGame", gameDir, temp.Path, Path.Combine(temp.Path, "steamapps", "appmanifest_1091500.acf")),
        };

        // 1. Live write refused when Steam is running.
        var runningError = Assert.Throws<InvalidOperationException>(() =>
            SteamLaunchOptionsSync.Sync(
                state,
                steamGames,
                dryRun: false,
                isSteamRunning: () => true,
                explicitLocalConfigPaths: [vdfPath]));
        Assert.Contains("Steam is currently running", runningError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalBytes, File.ReadAllBytes(vdfPath));
        Assert.False(File.Exists(vdfPath + ".lle-bak"));

        // 2. Dry-run succeeds even if Steam is running, writes nothing and creates no backup.
        var dryRun = SteamLaunchOptionsSync.Sync(
            state,
            steamGames,
            dryRun: true,
            isSteamRunning: () => true,
            explicitLocalConfigPaths: [vdfPath]);
        Assert.Equal(1, dryRun.FilesExamined);
        Assert.Equal(0, dryRun.FilesModified);
        Assert.Equal(1, dryRun.AppsUpdated);
        Assert.Contains(dryRun.Warnings, warning => warning.Contains("Steam appears to be running", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(originalBytes, File.ReadAllBytes(vdfPath));
        Assert.False(File.Exists(vdfPath + ".lle-bak"));

        // 3. Live write when Steam is closed creates .lle-bak with exact original bytes and updates localconfig.vdf.
        var applied = SteamLaunchOptionsSync.Sync(
            state,
            steamGames,
            dryRun: false,
            isSteamRunning: () => false,
            explicitLocalConfigPaths: [vdfPath]);
        Assert.Equal(1, applied.FilesExamined);
        Assert.Equal(1, applied.FilesModified);
        Assert.Equal(1, applied.AppsUpdated);
        Assert.True(File.Exists(vdfPath + ".lle-bak"));
        Assert.Equal(originalBytes, File.ReadAllBytes(vdfPath + ".lle-bak"));
        var writtenText = File.ReadAllText(vdfPath);
        Assert.Contains(PresetKDrs, writtenText, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(configDir, "*.tmp"));

        // 4. A second modifying sync updates localconfig.vdf without overwriting the original pre-LLE .lle-bak.
        state.GlobalDlssPresets = new DlssPresetSelection { SuperResolution = "j" };
        var secondApply = SteamLaunchOptionsSync.Sync(
            state,
            steamGames,
            dryRun: false,
            isSteamRunning: () => false,
            explicitLocalConfigPaths: [vdfPath]);
        Assert.Equal(1, secondApply.FilesModified);
        Assert.Contains("render_preset_j", File.ReadAllText(vdfPath), StringComparison.Ordinal);
        Assert.Equal(originalBytes, File.ReadAllBytes(vdfPath + ".lle-bak"));
    }
}
