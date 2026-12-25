using DLSS_Swapper.Data.Streamline;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record GameTriageCriteria(
    bool OnlyOutdated = false,
    bool OnlyModified = false,
    IReadOnlySet<string>? Families = null,
    IReadOnlyCollection<string>? SelectedTags = null,
    bool IncludeUntagged = false)
{
    public bool IsActive =>
        OnlyOutdated
        || OnlyModified
        || (Families is { Count: > 0 })
        || (SelectedTags is { Count: > 0 })
        || IncludeUntagged;
}

public static class GameTriageFilter
{
    private const string BackupSuffix = StreamlineComponentSet.BackupSuffix;

    public static bool HasBackups(ScanResult? scan, string gameRoot)
    {
        if (scan is not null)
        {
            foreach (var dll in scan.Dlls)
            {
                if (!string.IsNullOrWhiteSpace(dll.Path)
                    && File.Exists(dll.Path + BackupSuffix))
                {
                    return true;
                }
            }

            foreach (var streamlinePath in scan.StreamlineFiles)
            {
                if (!string.IsNullOrWhiteSpace(streamlinePath)
                    && File.Exists(streamlinePath + BackupSuffix))
                {
                    return true;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(gameRoot))
        {
            return false;
        }

        try
        {
            if (!Directory.Exists(gameRoot) || PathSafety.IsSymbolicLink(gameRoot))
            {
                return false;
            }

            foreach (var installed in StreamlineComponentSet.FindInstalled(gameRoot))
            {
                if (File.Exists(installed + BackupSuffix))
                {
                    return true;
                }
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }

        return false;
    }

    public static bool HasUpdatesAvailable(ScanResult? scan, DllCatalog? catalog)
    {
        if (scan is null || catalog is null)
        {
            return false;
        }

        foreach (var dll in scan.Dlls)
        {
            if (string.IsNullOrWhiteSpace(dll.Version)
                || string.Equals(dll.Version, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isDlssV1 = dll.Type == DllType.Dlss
                && dll.Version.StartsWith("1.", StringComparison.Ordinal);
            var entries = catalog.GetEntries(dll.Type);
            var latest = entries.FirstOrDefault(entry => dll.Type != DllType.Dlss
                || entry.Version.StartsWith("1.", StringComparison.Ordinal) == isDlssV1);
            if (latest is null || string.IsNullOrWhiteSpace(latest.Version))
            {
                continue;
            }

            if (dll.HasHash && latest.Md5.Equals(dll.Md5, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (dll.Type is DllType.Fsr31Dx12 or DllType.Fsr31Vulkan)
            {
                var currentInternal = ResolveFsr31InternalVersion(dll, catalog, entries);
                var latestInternal = latest.InternalName ?? latest.Version;
                if (!string.IsNullOrWhiteSpace(currentInternal) && !string.IsNullOrWhiteSpace(latestInternal))
                {
                    var internalComparison = VersionTextComparer.Instance.Compare(latestInternal, currentInternal);
                    if (internalComparison != 0)
                    {
                        if (internalComparison > 0)
                        {
                            return true;
                        }

                        continue;
                    }
                }
            }

            if (VersionTextComparer.Instance.Compare(latest.Version, dll.Version) > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveFsr31InternalVersion(
        DetectedDll dll,
        DllCatalog catalog,
        IReadOnlyList<DllCatalogEntry> entries)
    {
        if (dll.HasHash)
        {
            var matchedByHash = catalog.FindByHash(dll.Type, dll.Md5);
            if (!string.IsNullOrWhiteSpace(matchedByHash?.InternalName))
            {
                return matchedByHash.InternalName;
            }
        }

        string? matchedByVersion = null;
        foreach (var entry in entries)
        {
            if (!entry.Version.Equals(dll.Version, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(entry.InternalName))
            {
                continue;
            }

            if (matchedByVersion is null)
            {
                matchedByVersion = entry.InternalName;
            }
            else if (!matchedByVersion.Equals(entry.InternalName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return matchedByVersion;
    }

    public static bool MatchesFamilies(ScanResult? scan, IReadOnlySet<string>? families)
    {
        if (families is null || families.Count == 0)
        {
            return true;
        }

        if (scan is null)
        {
            return false;
        }

        foreach (var family in families)
        {
            if (!string.IsNullOrWhiteSpace(family) && MatchesFamily(scan, family))
            {
                return true;
            }
        }

        return false;
    }

    public static bool Matches(
        ScanResult? scan,
        string gameRoot,
        IReadOnlyList<string>? gameTags,
        DllCatalog? catalog,
        GameTriageCriteria criteria)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        if (!criteria.IsActive)
        {
            return true;
        }

        if (!GameTagRules.MatchesFilter(gameTags, criteria.SelectedTags, criteria.IncludeUntagged))
        {
            return false;
        }

        if (!MatchesFamilies(scan, criteria.Families))
        {
            return false;
        }

        if (criteria.OnlyOutdated && !HasUpdatesAvailable(scan, catalog))
        {
            return false;
        }

        if (criteria.OnlyModified && !HasBackups(scan, gameRoot))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesFamily(ScanResult scan, string rawFamily)
    {
        var key = rawFamily.Trim().ToLowerInvariant();
        return key switch
        {
            "dlss" => scan.Dlls.Any(dll => dll.Type == DllType.Dlss),
            "dlss_g" or "dlssg" => scan.Dlls.Any(dll => dll.Type == DllType.DlssFrameGeneration),
            "dlss_d" or "dlssd" => scan.Dlls.Any(dll => dll.Type == DllType.DlssRayReconstruction),
            "fsr31" or "fsr_31" or "fsr" => scan.Dlls.Any(dll =>
                dll.Type is DllType.Fsr31Dx12 or DllType.Fsr31Vulkan),
            "fsr_31_dx12" or "fsr31_dx12" => scan.Dlls.Any(dll => dll.Type == DllType.Fsr31Dx12),
            "fsr_31_vk" or "fsr31_vk" => scan.Dlls.Any(dll => dll.Type == DllType.Fsr31Vulkan),
            "xess" => scan.Dlls.Any(dll =>
                dll.Type is DllType.XeSs or DllType.XeLl or DllType.XeSsFrameGeneration or DllType.XeSsDx11),
            "xell" => scan.Dlls.Any(dll => dll.Type == DllType.XeLl),
            "xess_fg" => scan.Dlls.Any(dll => dll.Type == DllType.XeSsFrameGeneration),
            "xess_dx11" => scan.Dlls.Any(dll => dll.Type == DllType.XeSsDx11),
            "streamline" => scan.StreamlineFiles.Count > 0,
            _ => DllTypes.TryFromManifestKey(key, out var definition)
                && scan.Dlls.Any(dll => dll.Type == definition.Type),
        };
    }
}
