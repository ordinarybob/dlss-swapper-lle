using DlssSwapper.Linux.Cli;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class LinuxDlssPresetsTests
{
    [Fact]
    public void NormalizeAndResolveEffective_RespectPerGameDefaultOverride()
    {
        Assert.Null(LinuxDlssPresets.Normalize(null, DlssPresetFamily.SuperResolution));
        Assert.Null(LinuxDlssPresets.Normalize("   ", DlssPresetFamily.SuperResolution));
        Assert.Null(LinuxDlssPresets.Normalize("inherit", DlssPresetFamily.SuperResolution));
        Assert.Null(LinuxDlssPresets.Normalize("UNSET", DlssPresetFamily.RayReconstruction));
        Assert.Equal("k", LinuxDlssPresets.Normalize(" K ", DlssPresetFamily.SuperResolution));
        Assert.Equal("m", LinuxDlssPresets.Normalize("m", DlssPresetFamily.SuperResolution));
        Assert.Throws<ArgumentException>(() => LinuxDlssPresets.Normalize("m", DlssPresetFamily.RayReconstruction));
        Assert.Throws<ArgumentException>(() => LinuxDlssPresets.Normalize("m", DlssPresetFamily.FrameGeneration));
        Assert.Throws<ArgumentException>(() => LinuxDlssPresets.Normalize("z", DlssPresetFamily.SuperResolution));

        var global = new DlssPresetSelection { SuperResolution = "k", RayReconstruction = "e", FrameGeneration = "latest" };
        var perGame = new DlssPresetSelection { SuperResolution = "default", RayReconstruction = null, FrameGeneration = "b" };
        var effective = LinuxDlssPresets.ResolveEffective(perGame, global);

        Assert.Equal("default", effective.SuperResolution);
        Assert.Equal("e", effective.RayReconstruction);
        Assert.Equal("b", effective.FrameGeneration);

        var drs = LinuxDlssPresets.BuildDrsSettingsValue(effective);
        Assert.Equal(
            "NGX_DLSS_RR_OVERRIDE=on,NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_e," +
            "NGX_DLSS_FG_OVERRIDE=on,NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_b",
            drs);
    }

    [Fact]
    public void MergeDrsSettingsAndSteamLaunchOptions_PreserveUnrelatedKeys()
    {
        var effective = new DlssPresetSelection { SuperResolution = "k" };
        var merged = LinuxDlssPresets.MergeDrsSettings(
            "FOO=bar,ngx_dlss_sr_override=off,NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_a,CUSTOM_KEY=1",
            effective);
        Assert.Equal(
            "FOO=bar,CUSTOM_KEY=1,NGX_DLSS_SR_OVERRIDE=on,NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_k",
            merged);

        var cleared = LinuxDlssPresets.MergeDrsSettings(
            "FOO=bar,ngx_dlss_sr_override=on,NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_k",
            new DlssPresetSelection { SuperResolution = "default" });
        Assert.Equal("FOO=bar", cleared);

        Assert.Equal(
            "DXVK_NVAPI_DRS_SETTINGS=\"NGX_DLSS_SR_OVERRIDE=on,NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_k\" %command%",
            LinuxDlssPresets.BuildSteamLaunchOptions(effective));
        Assert.Equal(string.Empty, LinuxDlssPresets.BuildSteamLaunchOptions(new DlssPresetSelection { SuperResolution = "default" }));
    }

    [Fact]
    public void LaunchRequests_InjectDrsEnvironmentVariable()
    {
        using var temporary = new TemporaryDirectory("lle-presets-launch-");
        var executable = Path.Combine(temporary.Path, "game.exe");
        var runner = Path.Combine(temporary.Path, "wine");
        File.WriteAllText(executable, "fixture");
        File.WriteAllText(runner, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(runner, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        var preset = new DlssPresetSelection { SuperResolution = "j", FrameGeneration = "latest" };
        var manual = new ManualGameLaunch(executable, temporary.Path, [], ManualLaunchKind.Wine, runner, temporary.Path);
        var manualStart = manual.CreateStartInfo(preset);
        Assert.Equal(LinuxDlssPresets.BuildDrsSettingsValue(preset), manualStart.Environment[LinuxDlssPresets.DrsSettingsEnvironmentVariable]);

        var provider = ProviderLaunch.ForLutris("123", isFlatpak: false);
        var providerStart = provider.CreateStartInfo(dlssPresets: preset);
        Assert.Equal(LinuxDlssPresets.BuildDrsSettingsValue(preset), providerStart.Environment[LinuxDlssPresets.DrsSettingsEnvironmentVariable]);
    }

    [Fact]
    public void CliParser_ValidatesPresetCommands()
    {
        var show = CliParser.Parse(["preset", "show", "global"]);
        Assert.Equal("preset", show.Command);
        Assert.Equal(new[] { "show", "global" }, show.Operands);

        var set = CliParser.Parse(["preset", "set", "/tmp/game", "--sr", "k", "--rr", "latest", "--fg", "a"]);
        Assert.Equal("k", set.PresetSr);
        Assert.Equal("latest", set.PresetRr);
        Assert.Equal("a", set.PresetFg);

        var clear = CliParser.Parse(["preset", "clear", "global"]);
        Assert.Equal(new[] { "clear", "global" }, clear.Operands);

        Assert.Throws<UsageException>(() => CliParser.Parse(["preset", "set", "global"]));
        Assert.Throws<UsageException>(() => CliParser.Parse(["preset", "show", "global", "--sr", "k"]));
        Assert.Throws<UsageException>(() => CliParser.Parse(["preset", "show"]));
        Assert.Throws<UsageException>(() => CliParser.Parse(["scan", "--sr", "k"]));
    }
}
