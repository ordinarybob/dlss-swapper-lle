using System.Text.Json;
using System.Text.Json.Serialization;

namespace DlssSwapper.Linux.Cli.Core;

public enum DlssPresetFamily
{
    SuperResolution,
    RayReconstruction,
    FrameGeneration,
}

public sealed class DlssPresetSelection
{
    public string? SuperResolution { get; set; }

    public string? RayReconstruction { get; set; }

    public string? FrameGeneration { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    [JsonIgnore]
    public bool IsEmpty => SuperResolution is null && RayReconstruction is null && FrameGeneration is null;

    public DlssPresetSelection Clone() => new()
    {
        SuperResolution = SuperResolution,
        RayReconstruction = RayReconstruction,
        FrameGeneration = FrameGeneration,
        AdditionalData = AdditionalData is null
            ? null
            : new Dictionary<string, JsonElement>(AdditionalData),
    };
}

public static class LinuxDlssPresets
{
    public const string DrsSettingsEnvironmentVariable = "DXVK_NVAPI_DRS_SETTINGS";

    private static readonly string[] SuperResolutionAllowed =
        ["default", "a", "b", "c", "d", "e", "f", "j", "k", "l", "m", "latest"];

    private static readonly string[] RayReconstructionAllowed =
        ["default", "a", "b", "c", "d", "e", "f", "latest"];

    private static readonly string[] FrameGenerationAllowed =
        ["default", "a", "b", "c", "latest"];

    private static readonly HashSet<string> ManagedDrsKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "NGX_DLSS_SR_OVERRIDE",
        "NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION",
        "NGX_DLSS_RR_OVERRIDE",
        "NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION",
        "NGX_DLSS_FG_OVERRIDE",
        "NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION",
    };

    public static IReadOnlyList<string> GetAllowedValues(DlssPresetFamily family) => family switch
    {
        DlssPresetFamily.SuperResolution => SuperResolutionAllowed,
        DlssPresetFamily.RayReconstruction => RayReconstructionAllowed,
        DlssPresetFamily.FrameGeneration => FrameGenerationAllowed,
        _ => throw new ArgumentOutOfRangeException(nameof(family), family, "Unknown DLSS preset family."),
    };

    public static string? Normalize(string? value, DlssPresetFamily family)
    {
        var allowed = GetAllowedValues(family);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (normalized is "inherit" or "unset")
        {
            return null;
        }

        if (!allowed.Contains(normalized, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Invalid {family} DLSS preset '{value}'. Allowed values: {string.Join(", ", allowed)}.",
                nameof(value));
        }

        return normalized;
    }

    public static DlssPresetSelection ResolveEffective(DlssPresetSelection? perGame, DlssPresetSelection? global) => new()
    {
        SuperResolution = perGame?.SuperResolution ?? global?.SuperResolution,
        RayReconstruction = perGame?.RayReconstruction ?? global?.RayReconstruction,
        FrameGeneration = perGame?.FrameGeneration ?? global?.FrameGeneration,
    };

    public static string? BuildDrsSettingsValue(DlssPresetSelection? effective)
    {
        if (effective is null)
        {
            return null;
        }

        var pairs = new List<string>(6);
        AppendPresetPairs(
            pairs,
            "NGX_DLSS_SR_OVERRIDE",
            "NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION",
            Normalize(effective.SuperResolution, DlssPresetFamily.SuperResolution));
        AppendPresetPairs(
            pairs,
            "NGX_DLSS_RR_OVERRIDE",
            "NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION",
            Normalize(effective.RayReconstruction, DlssPresetFamily.RayReconstruction));
        AppendPresetPairs(
            pairs,
            "NGX_DLSS_FG_OVERRIDE",
            "NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION",
            Normalize(effective.FrameGeneration, DlssPresetFamily.FrameGeneration));
        return pairs.Count == 0 ? null : string.Join(',', pairs);
    }

    public static string? MergeDrsSettings(string? existingDrs, DlssPresetSelection? effective)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(existingDrs))
        {
            foreach (var rawToken in existingDrs.Split(','))
            {
                var token = rawToken.Trim();
                if (token.Length == 0)
                {
                    continue;
                }

                var separator = token.IndexOf('=');
                var key = (separator >= 0 ? token[..separator] : token).Trim();
                if (ManagedDrsKeys.Contains(key))
                {
                    continue;
                }

                parts.Add(token);
            }
        }

        var managed = BuildDrsSettingsValue(effective);
        if (managed is not null)
        {
            parts.Add(managed);
        }

        return parts.Count == 0 ? null : string.Join(',', parts);
    }

    public static void ApplyToEnvironment(IDictionary<string, string?> environment, DlssPresetSelection? effective)
    {
        ArgumentNullException.ThrowIfNull(environment);
        environment.TryGetValue(DrsSettingsEnvironmentVariable, out var existing);
        var merged = MergeDrsSettings(existing, effective);
        if (merged is null)
        {
            environment.Remove(DrsSettingsEnvironmentVariable);
        }
        else
        {
            environment[DrsSettingsEnvironmentVariable] = merged;
        }
    }

    public static string BuildSteamLaunchOptions(DlssPresetSelection? effective)
    {
        var value = BuildDrsSettingsValue(effective);
        return value is null ? string.Empty : $"{DrsSettingsEnvironmentVariable}=\"{value}\" %command%";
    }

    private static void AppendPresetPairs(List<string> pairs, string enableKey, string presetKey, string? preset)
    {
        if (preset is null || preset == "default")
        {
            return;
        }

        pairs.Add(enableKey + "=on");
        pairs.Add(presetKey + "=render_preset_" + preset);
    }
}
