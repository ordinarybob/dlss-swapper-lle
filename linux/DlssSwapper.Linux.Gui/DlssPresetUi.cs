using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Gui;

public sealed record DlssPresetChoice(string? Value, string Label, bool IsNoChange = false)
{
    public override string ToString() => Label;
}

public static class DlssPresetUi
{
    public static string NormalizeGameKey(string rootPath) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath.Trim()));

    public static string FormatValue(string value) => value.Trim().ToLowerInvariant() switch
    {
        "default" => "Default (game)",
        "latest" => "Always use latest",
        var code => $"Preset {code.ToUpperInvariant()}",
    };

    public static DlssPresetChoice[] CreatePerGameChoices(DlssPresetFamily family) =>
    [
        new(null, "Inherit global"),
        ..LinuxDlssPresets.GetAllowedValues(family).Select(value => new DlssPresetChoice(value, FormatValue(value))),
    ];

    public static DlssPresetChoice[] CreateGlobalChoices(DlssPresetFamily family) =>
    [
        new(null, "Default (no override)"),
        ..LinuxDlssPresets.GetAllowedValues(family)
            .Where(value => value != "default")
            .Select(value => new DlssPresetChoice(value, FormatValue(value))),
    ];

    public static DlssPresetChoice[] CreateBatchChoices(DlssPresetFamily family) =>
    [
        new(null, "Don't change", IsNoChange: true),
        new(null, "Inherit global"),
        ..LinuxDlssPresets.GetAllowedValues(family).Select(value => new DlssPresetChoice(value, FormatValue(value))),
    ];

    public static string? GetValue(DlssPresetSelection? selection, DlssPresetFamily family) =>
        selection is null ? null : family switch
        {
            DlssPresetFamily.SuperResolution => selection.SuperResolution,
            DlssPresetFamily.RayReconstruction => selection.RayReconstruction,
            DlssPresetFamily.FrameGeneration => selection.FrameGeneration,
            _ => throw new ArgumentOutOfRangeException(nameof(family), family, "Unknown DLSS preset family."),
        };

    public static void SetValue(DlssPresetSelection selection, DlssPresetFamily family, string? value)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var normalized = LinuxDlssPresets.Normalize(value, family);
        switch (family)
        {
            case DlssPresetFamily.SuperResolution:
                selection.SuperResolution = normalized;
                break;
            case DlssPresetFamily.RayReconstruction:
                selection.RayReconstruction = normalized;
                break;
            case DlssPresetFamily.FrameGeneration:
                selection.FrameGeneration = normalized;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(family), family, "Unknown DLSS preset family.");
        }
    }

    public static int FindChoiceIndex(IReadOnlyList<DlssPresetChoice> choices, string? savedValue)
    {
        var normalized = string.IsNullOrWhiteSpace(savedValue) ? null : savedValue.Trim().ToLowerInvariant();
        if (normalized is null or "inherit" or "unset")
        {
            return 0;
        }

        for (var i = 0; i < choices.Count; i++)
        {
            if (!choices[i].IsNoChange && string.Equals(choices[i].Value, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return 0;
    }

    public static DlssPresetSelection? ResolveForGame(LinuxLibraryState? state, string rootPath)
    {
        if (state is null)
        {
            return null;
        }

        var perGame = state.GameDlssPresets.GetValueOrDefault(NormalizeGameKey(rootPath));
        return LinuxDlssPresets.ResolveEffective(perGame, state.GlobalDlssPresets);
    }
}
