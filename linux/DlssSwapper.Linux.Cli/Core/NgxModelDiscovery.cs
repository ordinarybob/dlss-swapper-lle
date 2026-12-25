using System.Reflection.PortableExecutable;
using System.Text.Json;
using DlssSwapper.Linux.Cli.Platform;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record NgxModelCandidate(string Path, DllType Type, string Version, long Size);
public sealed record NgxModelDiscoveryResult(string? ModelsPath, IReadOnlyList<NgxModelCandidate> Models,
    IReadOnlyList<string> Warnings);

public static class NgxModelDiscovery
{
    public static IEnumerable<string> ConfigurationPaths()
    {
        var explicitPath = Environment.GetEnvironmentVariable("__NGX_CONF_FILE");
        if (!string.IsNullOrWhiteSpace(explicitPath)) yield return explicitPath;
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(config)) config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        yield return Path.Combine(config, "nvidia-ngx-conf.json");
        yield return "/usr/share/nvidia/nvidia-ngx-conf.json";
    }

    public static NgxModelDiscoveryResult Discover(IEnumerable<string> configurationPaths, CancellationToken token, Translations? translations = null)
    {
        string T(string key, string fallback, params object?[] args) => translations?.Format(key, fallback, args) ?? string.Format(fallback, args);
        var warnings = new List<string>();
        foreach (var path in configurationPaths)
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path))
                return new(null, [], [T("Linux_NgxConfigRelative", "NGX configuration path is not absolute: {0}", path)]);
            if (!File.Exists(path)) continue;
            try
            {
                if (new FileInfo(path).Length > 1024 * 1024) throw new IOException(T("Linux_NgxConfigLarge", "NGX configuration exceeds 1 MiB."));
                using var input = File.OpenRead(path);
                using var json = JsonDocument.Parse(input);
                if (!json.RootElement.TryGetProperty("ngx_models_path", out var value)
                    || value.ValueKind != JsonValueKind.String || !Path.IsPathFullyQualified(value.GetString()!))
                    throw new IOException(T("Linux_NgxConfigModelsPath", "NGX configuration needs an absolute ngx_models_path."));
                return Scan(value.GetString()!, token, translations);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            { return new(null, [], [T("Linux_NgxConfigReadFailed", "Could not read NGX configuration {0}: {1}", path, error.Message)]); }
        }
        warnings.Add(T("Linux_NgxConfigMissing", "No NGX configuration was found. No driver settings were changed and the updater was not started."));
        return new(null, [], warnings);
    }

    public static NgxModelDiscoveryResult DiscoverAll(
        LinuxLibraryState state,
        IReadOnlyList<SteamGame> steamGames,
        CancellationToken token,
        Translations? translations = null) =>
        DiscoverAll(state, steamGames, ConfigurationPaths(), includeDefaultRoots: true, token, translations);

    internal static NgxModelDiscoveryResult DiscoverAll(
        LinuxLibraryState state,
        IReadOnlyList<SteamGame> steamGames,
        IEnumerable<string> configurationPaths,
        bool includeDefaultRoots,
        CancellationToken token,
        Translations? translations = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(steamGames);
        ArgumentNullException.ThrowIfNull(configurationPaths);
        string T(string key, string fallback, params object?[] args) =>
            translations?.Format(key, fallback, args) ?? string.Format(fallback, args);

        var candidateDirs = new List<string>();
        var seenDirs = new HashSet<string>(PathComparers.FileSystemPath);
        var configWarnings = new List<string>();
        string? configuredModelsPath = null;

        // 1. Native NVIDIA NGX configuration.
        foreach (var path in configurationPaths)
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path))
            {
                configWarnings.Add(T("Linux_NgxConfigRelative", "NGX configuration path is not absolute: {0}", path));
                continue;
            }

            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                if (new FileInfo(path).Length > 1024 * 1024)
                {
                    throw new IOException(T("Linux_NgxConfigLarge", "NGX configuration exceeds 1 MiB."));
                }

                using var input = File.OpenRead(path);
                using var json = JsonDocument.Parse(input);
                if (!json.RootElement.TryGetProperty("ngx_models_path", out var value)
                    || value.ValueKind != JsonValueKind.String
                    || !Path.IsPathFullyQualified(value.GetString()!))
                {
                    throw new IOException(T("Linux_NgxConfigModelsPath", "NGX configuration needs an absolute ngx_models_path."));
                }

                var rawModelsPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value.GetString()!));
                configuredModelsPath = rawModelsPath;
                if (!TryAddCandidateDirectory(rawModelsPath, candidateDirs, seenDirs))
                {
                    if (!Directory.Exists(rawModelsPath))
                    {
                        configWarnings.Add(T("Linux_NgxCacheMissing", "Model cache is missing or unavailable: {0}", rawModelsPath));
                    }
                }
            }
            catch (Exception error) when (error is IOException
                or UnauthorizedAccessException
                or JsonException
                or InvalidOperationException)
            {
                configWarnings.Add(T("Linux_NgxConfigReadFailed", "Could not read NGX configuration {0}: {1}", path, error.Message));
            }

            break;
        }

        // 2. Steam Proton compatdata prefixes.
        var steamRootCandidates = new List<string>();
        foreach (var game in steamGames)
        {
            if (!string.IsNullOrWhiteSpace(game.LibraryRoot))
            {
                steamRootCandidates.Add(game.LibraryRoot);
            }
        }

        if (state.AdditionalSteamRoots is not null)
        {
            steamRootCandidates.AddRange(state.AdditionalSteamRoots);
        }

        if (includeDefaultRoots)
        {
            steamRootCandidates.AddRange(SteamDiscovery.GetDefaultRoots(new SteamDiscoveryOptions()));
        }

        CollectProtonCompatdataModelDirectories(steamRootCandidates, candidateDirs, seenDirs, token);

        // 3. Configured Wine prefixes.
        if (state.ProviderWinePrefixes is not null)
        {
            foreach (var prefix in state.ProviderWinePrefixes)
            {
                token.ThrowIfCancellationRequested();
                TryAddPrefixModelsDirectory(prefix, candidateDirs, seenDirs);
            }
        }

        // 4. Bottles prefixes (configured + default native/Flatpak).
        var bottlesRootCandidates = new List<string>();
        if (state.BottlesDirectories is not null)
        {
            bottlesRootCandidates.AddRange(state.BottlesDirectories);
        }

        if (includeDefaultRoots)
        {
            bottlesRootCandidates.AddRange(BottlesDiscovery.DefaultRoots().Select(entry => entry.Directory));
        }

        CollectBottlesModelDirectories(bottlesRootCandidates, candidateDirs, seenDirs, token);

        var models = new List<NgxModelCandidate>();
        var seenModelPaths = new HashSet<string>(PathComparers.FileSystemPath);
        var warnings = new List<string>();

        foreach (var directory in candidateDirs)
        {
            token.ThrowIfCancellationRequested();
            var result = Scan(directory, token, translations);
            warnings.AddRange(result.Warnings);
            foreach (var model in result.Models)
            {
                var fullPath = Path.GetFullPath(model.Path);
                if (seenModelPaths.Add(fullPath))
                {
                    models.Add(model);
                }
            }
        }

        if (candidateDirs.Count == 0)
        {
            if (configWarnings.Count > 0)
            {
                warnings.AddRange(configWarnings);
            }
            else
            {
                warnings.Add(T(
                    "Linux_NgxNoModelsFound",
                    "No NGX model cache was found in the native NVIDIA configuration or in Steam Proton, Wine, or Bottles prefixes."));
            }

            return new(configuredModelsPath, models, warnings);
        }

        var primaryPath = configuredModelsPath is not null
            && seenDirs.Contains(configuredModelsPath)
            ? configuredModelsPath
            : candidateDirs[0];
        return new(primaryPath, models, warnings);
    }

    private static void CollectProtonCompatdataModelDirectories(
        IEnumerable<string> steamRoots,
        List<string> candidateDirs,
        HashSet<string> seenDirs,
        CancellationToken token)
    {
        var seenCompatDataDirs = new HashSet<string>(PathComparers.FileSystemPath);
        foreach (var rawRoot in steamRoots)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawRoot) || !Path.IsPathFullyQualified(rawRoot))
            {
                continue;
            }

            string canonicalRoot;
            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawRoot.Trim()));
                if (!Directory.Exists(full))
                {
                    continue;
                }

                var dirInfo = new DirectoryInfo(full);
                var resolved = dirInfo.ResolveLinkTarget(returnFinalTarget: true) as DirectoryInfo ?? dirInfo;
                canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved.FullName));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }

            var compatRoots = new List<string>();
            if (string.Equals(Path.GetFileName(canonicalRoot), "steamapps", StringComparison.OrdinalIgnoreCase))
            {
                if (TryFindNonLinkSubdirectory(canonicalRoot, "compatdata") is { } directCompat)
                {
                    compatRoots.Add(directCompat);
                }
            }
            else
            {
                if (TryFindNonLinkSubdirectory(canonicalRoot, "steamapps") is { } steamApps
                    && TryFindNonLinkSubdirectory(steamApps, "compatdata") is { } steamAppsCompat)
                {
                    compatRoots.Add(steamAppsCompat);
                }

                if (TryFindNonLinkSubdirectory(canonicalRoot, "compatdata") is { } directCompat)
                {
                    compatRoots.Add(directCompat);
                }
            }

            foreach (var compatDir in compatRoots)
            {
                if (!seenCompatDataDirs.Add(compatDir))
                {
                    continue;
                }

                IEnumerable<string> appDirs;
                try
                {
                    appDirs = Directory.EnumerateDirectories(compatDir).ToArray();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var appDir in appDirs)
                {
                    token.ThrowIfCancellationRequested();
                    if (IsReparsePoint(appDir))
                    {
                        continue;
                    }

                    var modelsDir = TryResolveNonLinkSubpath(
                        appDir,
                        "pfx",
                        "drive_c",
                        "ProgramData",
                        "NVIDIA",
                        "NGX",
                        "models");
                    if (modelsDir is not null)
                    {
                        TryAddCandidateDirectory(modelsDir, candidateDirs, seenDirs);
                    }
                }
            }
        }
    }

    private static void CollectBottlesModelDirectories(
        IEnumerable<string> bottlesRoots,
        List<string> candidateDirs,
        HashSet<string> seenDirs,
        CancellationToken token)
    {
        var seenBottleRoots = new HashSet<string>(PathComparers.FileSystemPath);
        foreach (var rawRoot in bottlesRoots)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawRoot) || !Path.IsPathFullyQualified(rawRoot))
            {
                continue;
            }

            string normalizedRoot;
            try
            {
                normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawRoot.Trim()));
                if (!Directory.Exists(normalizedRoot) || IsReparsePoint(normalizedRoot))
                {
                    continue;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }

            if (!seenBottleRoots.Add(normalizedRoot))
            {
                continue;
            }

            // Support pointing directly at a single bottle directory.
            TryAddPrefixModelsDirectory(normalizedRoot, candidateDirs, seenDirs);

            // Support a bottles parent directory containing bottle subdirectories.
            ScanImmediateBottleChildren(normalizedRoot, candidateDirs, seenDirs, token);

            // Support a top-level Bottles data directory containing a nested "bottles" directory.
            var nestedBottles = TryFindNonLinkSubdirectory(normalizedRoot, "bottles");
            if (nestedBottles is not null && seenBottleRoots.Add(nestedBottles))
            {
                ScanImmediateBottleChildren(nestedBottles, candidateDirs, seenDirs, token);
            }
        }
    }

    private static void ScanImmediateBottleChildren(
        string parentDirectory,
        List<string> candidateDirs,
        HashSet<string> seenDirs,
        CancellationToken token)
    {
        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateDirectories(parentDirectory).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var child in children)
        {
            token.ThrowIfCancellationRequested();
            TryAddPrefixModelsDirectory(child, candidateDirs, seenDirs);
        }
    }

    private static void TryAddPrefixModelsDirectory(
        string? prefixPath,
        List<string> candidateDirs,
        HashSet<string> seenDirs)
    {
        if (string.IsNullOrWhiteSpace(prefixPath) || !Path.IsPathFullyQualified(prefixPath))
        {
            return;
        }

        try
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(prefixPath.Trim()));
            if (!Directory.Exists(normalized) || IsReparsePoint(normalized))
            {
                return;
            }

            var modelsDir = TryResolveNonLinkSubpath(
                normalized,
                "drive_c",
                "ProgramData",
                "NVIDIA",
                "NGX",
                "models");
            if (modelsDir is not null)
            {
                TryAddCandidateDirectory(modelsDir, candidateDirs, seenDirs);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Ignore unreadable or invalid prefix paths.
        }
    }

    private static bool TryAddCandidateDirectory(
        string path,
        List<string> candidateDirs,
        HashSet<string> seenDirs)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Directory.Exists(full) || IsReparsePoint(full))
            {
                return false;
            }

            if (seenDirs.Add(full))
            {
                candidateDirs.Add(full);
            }

            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static string? TryResolveNonLinkSubpath(string root, params string[] segments)
    {
        var current = root;
        foreach (var segment in segments)
        {
            var next = TryFindNonLinkSubdirectory(current, segment);
            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    private static string? TryFindNonLinkSubdirectory(string parent, string expectedName)
    {
        try
        {
            var exact = Path.Combine(parent, expectedName);
            if (Directory.Exists(exact))
            {
                return IsReparsePoint(exact) ? null : exact;
            }

            if (!Directory.Exists(parent))
            {
                return null;
            }

            foreach (var child in Directory.EnumerateDirectories(parent))
            {
                if (string.Equals(Path.GetFileName(child), expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    return IsReparsePoint(child) ? null : child;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.LinkTarget is not null
                || (info.Attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static NgxModelDiscoveryResult Scan(string modelsPath, CancellationToken token, Translations? translations = null)
    {
        string T(string key, string fallback, params object?[] args) => translations?.Format(key, fallback, args) ?? string.Format(fallback, args);
        var models = new List<NgxModelCandidate>();
        var warnings = new List<string>();
        if (!Path.IsPathFullyQualified(modelsPath)) return new(null, [], [T("Linux_NgxCacheRelative", "The model-cache path must be absolute.")]);
        if (!Directory.Exists(modelsPath)) return new(modelsPath, [], [T("Linux_NgxCacheMissing", "Model cache is missing or unavailable: {0}", modelsPath)]);
        var pending = new Stack<(string Path, int Depth)>(); pending.Push((modelsPath, 0));
        var examined = 0;
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(current.Path))
                {
                    token.ThrowIfCancellationRequested();
                    if (++examined > 20000) return new(modelsPath, models, [.. warnings, T("Linux_NgxScanLimit", "Model scan stopped at its 20,000-entry limit; results are incomplete.")]);
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.ReparsePoint) != 0) { warnings.Add(T("Linux_NgxSkippedLink", "Skipped linked path: {0}", path)); continue; }
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (current.Depth < 16) pending.Push((path, current.Depth + 1));
                            else warnings.Add(T("Linux_NgxSkippedDepth", "Skipped deeply nested directory: {0}", path));
                            continue;
                        }
                        if (!path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                        using var input = File.OpenRead(path);
                        if (input.Length > 512L * 1024 * 1024) throw new IOException(T("Linux_NgxModelLarge", "Model exceeds the supported size limit."));
                        using var pe = new PEReader(input);
                        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64
                            || (pe.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) == 0
                            || pe.PEHeaders.PEHeader?.Magic != PEMagic.PE32Plus) continue;
                        var info = DlssSwapper.Shared.PeVersionInfo.Read(path);
                        var family = NgxModelIdentity.Identify(info.ProductName);
                        if (family is not null) models.Add(new(path, family.Type, info.FileVersion ?? T("Linux_Streamline_Unknown", "Unknown"), input.Length));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException)
                    { warnings.Add(T("Linux_NgxInspectFailed", "Could not inspect {0}: {1}", path, error.Message)); }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { warnings.Add(T("Linux_NgxScanFailed", "Could not scan {0}: {1}", current.Path, error.Message)); }
        }
        return new(modelsPath, models, warnings);
    }
}
