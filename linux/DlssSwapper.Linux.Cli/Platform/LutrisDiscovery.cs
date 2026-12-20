using System.Collections;
using System.Globalization;
using DlssSwapper.Linux.Cli.Core;
using SQLite;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace DlssSwapper.Linux.Cli.Platform;

public static class LutrisDiscovery
{
    private const long MaximumConfigYamlBytes = 4L * 1024 * 1024;

    private sealed class LutrisDbRow
    {
        public int id { get; set; }
        public string? name { get; set; }
        public string? slug { get; set; }
        public string? runner { get; set; }
        public string? executable { get; set; }
        public string? directory { get; set; }
        public string? configpath { get; set; }
        public int installed { get; set; }
    }

    private sealed record LutrisProfile(
        string? DataDirectory,
        IReadOnlyList<string> ConfigDirectories,
        IReadOnlyList<string> CoverArtDirectories,
        bool IsFlatpak);

    public static ProviderDiscoveryResult Discover(
        IEnumerable<string>? customDirectories,
        CancellationToken token,
        bool includeDefaults = true)
    {
        var profiles = new List<LutrisProfile>();
        if (includeDefaults)
        {
            profiles.AddRange(GetDefaultProfiles());
        }

        if (customDirectories is not null)
        {
            foreach (var rawDirectory in customDirectories)
            {
                if (string.IsNullOrWhiteSpace(rawDirectory))
                {
                    continue;
                }

                if (!Path.IsPathFullyQualified(rawDirectory))
                {
                    profiles.Add(new(rawDirectory, [], [], false));
                    continue;
                }

                var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawDirectory));
                var isFlatpak = directory.Contains("net.lutris.Lutris", StringComparison.OrdinalIgnoreCase);
                var hasDb = File.Exists(Path.Combine(directory, "pga.db"));
                var configDirs = new List<string>();
                var coverDirs = new List<string>();

                var gamesChild = Path.Combine(directory, "games");
                if (Directory.Exists(gamesChild))
                {
                    configDirs.Add(gamesChild);
                }

                if (Directory.Exists(directory) && HasYamlFiles(directory))
                {
                    configDirs.Add(directory);
                }

                var coverChild = Path.Combine(directory, "coverart");
                if (Directory.Exists(coverChild))
                {
                    coverDirs.Add(coverChild);
                }

                var parent = Directory.GetParent(directory)?.FullName;
                if (parent is not null)
                {
                    var siblingCover = Path.Combine(parent, "coverart");
                    if (Directory.Exists(siblingCover))
                    {
                        coverDirs.Add(siblingCover);
                    }
                }

                profiles.Add(new(
                    hasDb ? directory : null,
                    configDirs.Distinct(PathComparers.FileSystemPath).ToArray(),
                    coverDirs.Distinct(PathComparers.FileSystemPath).ToArray(),
                    isFlatpak));
            }
        }

        return DiscoverProfiles(profiles, token);
    }

    private static IReadOnlyList<LutrisProfile> GetDefaultProfiles()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            return [];
        }

        var xdgData = GetXdgDirectory("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));
        var xdgConfig = GetXdgDirectory("XDG_CONFIG_HOME", Path.Combine(home, ".config"));
        var xdgCache = GetXdgDirectory("XDG_CACHE_HOME", Path.Combine(home, ".cache"));

        var flatpakBase = Path.Combine(home, ".var", "app", "net.lutris.Lutris");
        return
        [
            new(
                Path.Combine(xdgData, "lutris"),
                [Path.Combine(xdgConfig, "lutris", "games")],
                [Path.Combine(xdgCache, "lutris", "coverart"), Path.Combine(xdgData, "lutris", "coverart")],
                false),
            new(
                Path.Combine(flatpakBase, "data", "lutris"),
                [Path.Combine(flatpakBase, "config", "lutris", "games")],
                [Path.Combine(flatpakBase, "cache", "lutris", "coverart"), Path.Combine(flatpakBase, "data", "lutris", "coverart")],
                true),
        ];
    }

    private static ProviderDiscoveryResult DiscoverProfiles(
        IEnumerable<LutrisProfile> profiles,
        CancellationToken token)
    {
        var games = new List<ProviderGame>();
        var warnings = new List<string>();
        var sources = new List<DiscoverySourceOutcome>();
        var seen = new HashSet<(string Id, string Root)>();
        var deserializer = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();

        foreach (var profile in profiles)
        {
            token.ThrowIfCancellationRequested();
            if (profile.DataDirectory is not null && !Path.IsPathFullyQualified(profile.DataDirectory))
            {
                warnings.Add($"Lutris directory must be absolute: {profile.DataDirectory}");
                sources.Add(new("Lutris", profile.DataDirectory, DiscoverySourceState.Unavailable, "Lutris directory is not absolute."));
                continue;
            }

            var dbPath = profile.DataDirectory is not null
                ? Path.Combine(profile.DataDirectory, "pga.db")
                : null;
            var loadedFromDb = false;

            if (dbPath is not null && File.Exists(dbPath))
            {
                try
                {
                    using var connection = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadOnly);
                    var rows = connection.Query<LutrisDbRow>(
                        "SELECT id, name, slug, runner, executable, directory, configpath, installed FROM games WHERE installed = 1");
                    loadedFromDb = true;
                    var complete = true;

                    foreach (var row in rows)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var yamlMap = LoadGameConfig(profile.ConfigDirectories, row.configpath, deserializer, warnings);
                            var (gameRoot, winePrefix) = ResolveDbGameRoot(row, yamlMap);
                            if (gameRoot is null || !Directory.Exists(gameRoot))
                            {
                                continue;
                            }

                            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
                            var slug = string.IsNullOrWhiteSpace(row.slug) ? null : row.slug.Trim();
                            var id = row.id > 0
                                ? row.id.ToString(CultureInfo.InvariantCulture)
                                : slug ?? Path.GetFileName(normalizedRoot);
                            if (string.IsNullOrWhiteSpace(id))
                            {
                                continue;
                            }

                            if (!seen.Add((id, NormalizeRootKey(normalizedRoot))))
                            {
                                continue;
                            }

                            var title = !string.IsNullOrWhiteSpace(row.name)
                                ? row.name.Trim()
                                : (yamlMap is not null ? BottlesDiscovery.GetString(yamlMap, "name") : null)
                                    ?? slug
                                    ?? Path.GetFileName(normalizedRoot);
                            var iconPath = ResolveCoverArt(profile.CoverArtDirectories, slug);

                            games.Add(new(
                                new(GameProvider.Lutris, id),
                                title,
                                normalizedRoot,
                                dbPath,
                                winePrefix)
                            {
                                Source = new("Lutris", dbPath),
                                LocalIconPath = iconPath,
                                Launch = ProviderLaunch.ForLutris(id, profile.IsFlatpak),
                            });
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or YamlException or ArgumentException)
                        {
                            complete = false;
                            warnings.Add($"Could not read Lutris game '{row.name ?? row.slug ?? row.id.ToString(CultureInfo.InvariantCulture)}' in {dbPath}: {error.Message}");
                        }
                    }

                    sources.Add(new("Lutris", dbPath, complete ? DiscoverySourceState.Complete : DiscoverySourceState.Partial));
                }
                catch (Exception error) when (error is SQLiteException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    warnings.Add($"Could not read Lutris database {dbPath}, falling back to YAML configs: {error.Message}");
                    sources.Add(new("Lutris", dbPath, DiscoverySourceState.Unavailable, error.Message));
                }
            }

            if (!loadedFromDb)
            {
                ScanYamlConfigs(profile, deserializer, games, warnings, sources, seen, token);
            }
        }

        return new(games, warnings) { Sources = sources };
    }

    private static void ScanYamlConfigs(
        LutrisProfile profile,
        IDeserializer deserializer,
        List<ProviderGame> games,
        List<string> warnings,
        List<DiscoverySourceOutcome> sources,
        HashSet<(string Id, string Root)> seen,
        CancellationToken token)
    {
        foreach (var configDir in profile.ConfigDirectories.Distinct(PathComparers.FileSystemPath))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(configDir))
            {
                continue;
            }

            var complete = true;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(configDir, "*.yml").ToArray();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not enumerate Lutris config directory {configDir}: {error.Message}");
                sources.Add(new("Lutris", configDir, DiscoverySourceState.Unavailable, error.Message));
                continue;
            }

            foreach (var yamlPath in files)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var map = ReadYamlFile(yamlPath, deserializer);
                    if (map is null)
                    {
                        continue;
                    }

                    var (gameRoot, winePrefix) = ResolveYamlGameRoot(map);
                    if (gameRoot is null || !Directory.Exists(gameRoot))
                    {
                        continue;
                    }

                    var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
                    var stem = Path.GetFileNameWithoutExtension(yamlPath);
                    var slug = BottlesDiscovery.GetString(map, "slug")
                        ?? BottlesDiscovery.GetString(map, "game_slug")
                        ?? stem;
                    if (string.IsNullOrWhiteSpace(slug))
                    {
                        continue;
                    }

                    if (!seen.Add((slug, NormalizeRootKey(normalizedRoot))))
                    {
                        continue;
                    }

                    var title = BottlesDiscovery.GetString(map, "name")
                        ?? slug
                        ?? Path.GetFileName(normalizedRoot);
                    var iconPath = ResolveCoverArt(profile.CoverArtDirectories, slug);

                    games.Add(new(
                        new(GameProvider.Lutris, slug),
                        title,
                        normalizedRoot,
                        yamlPath,
                        winePrefix)
                    {
                        Source = new("Lutris", yamlPath),
                        LocalIconPath = iconPath,
                        Launch = ProviderLaunch.ForLutris(slug, profile.IsFlatpak),
                    });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or YamlException or ArgumentException)
                {
                    complete = false;
                    warnings.Add($"Could not read Lutris config {yamlPath}: {error.Message}");
                }
            }

            sources.Add(new("Lutris", configDir, complete ? DiscoverySourceState.Complete : DiscoverySourceState.Partial));
        }
    }

    private static IDictionary? LoadGameConfig(
        IReadOnlyList<string> configDirectories,
        string? configPath,
        IDeserializer deserializer,
        List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(configPath))
        {
            return null;
        }

        var trimmed = configPath.Trim();
        if (!IsSafeFileStem(trimmed))
        {
            warnings.Add($"Ignoring unsafe Lutris config path '{trimmed}'.");
            return null;
        }

        var fileName = trimmed.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + ".yml";

        foreach (var configDir in configDirectories)
        {
            var fullPath = Path.Combine(configDir, fileName);
            if (!File.Exists(fullPath))
            {
                continue;
            }

            try
            {
                return ReadYamlFile(fullPath, deserializer);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or YamlException)
            {
                warnings.Add($"Could not read Lutris config {fullPath}: {error.Message}");
            }
        }

        return null;
    }

    private static IDictionary? ReadYamlFile(string yamlPath, IDeserializer deserializer)
    {
        if (new FileInfo(yamlPath).Length > MaximumConfigYamlBytes)
        {
            throw new IOException("Lutris config exceeds 4 MiB.");
        }

        var text = File.ReadAllText(yamlPath);
        return deserializer.Deserialize<object?>(text) as IDictionary;
    }

    private static (string? Root, string? WinePrefix) ResolveDbGameRoot(LutrisDbRow row, IDictionary? yamlMap)
    {
        var winePrefix = yamlMap is not null ? ExtractWinePrefix(yamlMap) : null;

        if (!string.IsNullOrWhiteSpace(row.directory))
        {
            var directory = row.directory.Trim();
            if (Path.IsPathFullyQualified(directory) && Directory.Exists(directory))
            {
                return (directory, winePrefix);
            }
        }

        if (yamlMap is not null)
        {
            var (yamlRoot, yamlPrefix) = ResolveYamlGameRoot(yamlMap);
            winePrefix ??= yamlPrefix;
            if (yamlRoot is not null)
            {
                return (yamlRoot, winePrefix);
            }
        }

        if (!string.IsNullOrWhiteSpace(row.executable))
        {
            var exe = row.executable.Trim();
            if (BottlesDiscovery.IsWindowsDrivePath(exe) && winePrefix is not null)
            {
                var parent = BottlesDiscovery.GetParentDirectory(exe);
                if (parent is not null)
                {
                    var mapped = EpicDiscovery.ResolveWinePath(winePrefix, parent);
                    if (Directory.Exists(mapped))
                    {
                        return (mapped, winePrefix);
                    }
                }
            }
            else if (Path.IsPathFullyQualified(exe))
            {
                var parent = Path.GetDirectoryName(exe);
                if (parent is not null && Directory.Exists(parent))
                {
                    return (parent, winePrefix);
                }
            }
        }

        return (null, winePrefix);
    }

    private static string? ExtractWinePrefix(IDictionary map)
    {
        if (BottlesDiscovery.GetValue(map, "game") is not IDictionary game)
        {
            return null;
        }

        var rawPrefix = BottlesDiscovery.GetString(game, "prefix");
        return rawPrefix is not null && Path.IsPathFullyQualified(rawPrefix)
            ? Path.GetFullPath(rawPrefix)
            : null;
    }

    private static (string? Root, string? WinePrefix) ResolveYamlGameRoot(IDictionary map)
    {
        if (BottlesDiscovery.GetValue(map, "game") is not IDictionary game)
        {
            return (null, null);
        }

        var rawPrefix = BottlesDiscovery.GetString(game, "prefix");
        string? winePrefix = rawPrefix is not null && Path.IsPathFullyQualified(rawPrefix)
            ? Path.GetFullPath(rawPrefix)
            : null;

        var workingDir = BottlesDiscovery.GetString(game, "working_dir");
        if (workingDir is not null)
        {
            if (BottlesDiscovery.IsWindowsDrivePath(workingDir) && winePrefix is not null)
            {
                var mapped = EpicDiscovery.ResolveWinePath(winePrefix, workingDir);
                if (Directory.Exists(mapped))
                {
                    return (mapped, winePrefix);
                }
            }
            else if (Path.IsPathFullyQualified(workingDir) && Directory.Exists(workingDir))
            {
                return (workingDir, winePrefix);
            }
        }

        var exe = BottlesDiscovery.GetString(game, "exe");
        if (exe is not null)
        {
            var parent = BottlesDiscovery.GetParentDirectory(exe);
            if (parent is not null)
            {
                if (BottlesDiscovery.IsWindowsDrivePath(parent) && winePrefix is not null)
                {
                    var mapped = EpicDiscovery.ResolveWinePath(winePrefix, parent);
                    if (Directory.Exists(mapped))
                    {
                        return (mapped, winePrefix);
                    }
                }
                else if (Path.IsPathFullyQualified(parent) && Directory.Exists(parent))
                {
                    return (parent, winePrefix);
                }
            }
        }

        if (winePrefix is not null && Directory.Exists(winePrefix))
        {
            return (winePrefix, winePrefix);
        }

        return (null, winePrefix);
    }

    private static string? ResolveCoverArt(IReadOnlyList<string> coverArtDirectories, string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug) || !IsSafeFileStem(slug))
        {
            return null;
        }

        foreach (var directory in coverArtDirectories)
        {
            foreach (var extension in new[] { ".jpg", ".png" })
            {
                var candidate = Path.Combine(directory, slug + extension);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }

    private static bool IsSafeFileStem(string value) =>
        value.Length > 0
        && value is not ("." or "..")
        && value.IndexOfAny(['/', '\\', ':']) < 0
        && !value.Any(char.IsControl);

    private static bool HasYamlFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.yml").Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string GetXdgDirectory(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return !string.IsNullOrWhiteSpace(value) && Path.IsPathRooted(value) ? value : fallback;
    }

    private static string NormalizeRootKey(string path) =>
        OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
}
