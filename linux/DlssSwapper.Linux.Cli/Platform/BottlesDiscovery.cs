using System.Collections;
using DlssSwapper.Linux.Cli.Core;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace DlssSwapper.Linux.Cli.Platform;

public static class BottlesDiscovery
{
    private const long MaximumBottleYamlBytes = 16L * 1024 * 1024;

    public static IReadOnlyList<(string Directory, bool IsFlatpak)> DefaultRoots()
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

        var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var dataHome = !string.IsNullOrWhiteSpace(xdgDataHome) && Path.IsPathRooted(xdgDataHome)
            ? xdgDataHome
            : Path.Combine(home, ".local", "share");

        return
        [
            (Path.Combine(dataHome, "bottles", "bottles"), false),
            (Path.Combine(home, ".var", "app", "com.usebottles.bottles", "data", "bottles", "bottles"), true),
        ];
    }

    public static ProviderDiscoveryResult Discover(
        IEnumerable<string>? customDirectories,
        CancellationToken token,
        bool includeDefaults = true)
    {
        var roots = new List<(string Directory, bool IsFlatpak)>();
        if (includeDefaults)
        {
            roots.AddRange(DefaultRoots());
        }

        if (customDirectories is not null)
        {
            foreach (var directory in customDirectories)
            {
                if (string.IsNullOrWhiteSpace(directory))
                {
                    continue;
                }

                var isFlatpak = directory.Contains("com.usebottles.bottles", StringComparison.OrdinalIgnoreCase);
                roots.Add((directory, isFlatpak));
            }
        }

        return DiscoverRoots(roots, token);
    }

    public static ProviderDiscoveryResult DiscoverRoots(
        IEnumerable<(string Directory, bool IsFlatpak)> roots,
        CancellationToken token)
    {
        var games = new List<ProviderGame>();
        var warnings = new List<string>();
        var sources = new List<DiscoverySourceOutcome>();
        var seenRoots = new HashSet<string>(PathComparers.FileSystemPath);
        var seenGames = new HashSet<(string Id, string Root)>();
        var deserializer = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();

        foreach (var (rawRoot, isFlatpak) in roots)
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(rawRoot))
            {
                warnings.Add($"Bottles directory must be absolute: {rawRoot}");
                sources.Add(new("Bottles", rawRoot, DiscoverySourceState.Unavailable, "Bottles directory is not absolute."));
                continue;
            }

            var rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawRoot));
            if (!seenRoots.Add(rootPath))
            {
                continue;
            }

            if (!Directory.Exists(rootPath))
            {
                sources.Add(new("Bottles", rootPath, DiscoverySourceState.Unavailable, "Bottles directory is missing or inaccessible."));
                continue;
            }

            var bottleDirectories = EnumerateBottleDirectories(rootPath);
            if (bottleDirectories.Count == 0)
            {
                sources.Add(new("Bottles", rootPath, DiscoverySourceState.Complete));
                continue;
            }

            foreach (var bottleDir in bottleDirectories)
            {
                token.ThrowIfCancellationRequested();
                var yamlPath = Path.Combine(bottleDir, "bottle.yml");
                var complete = true;
                try
                {
                    if (new FileInfo(yamlPath).Length > MaximumBottleYamlBytes)
                    {
                        throw new IOException("bottle.yml exceeds 16 MiB.");
                    }

                    var text = File.ReadAllText(yamlPath);
                    if (deserializer.Deserialize<object?>(text) is not IDictionary map)
                    {
                        sources.Add(new("Bottles", yamlPath, DiscoverySourceState.Complete));
                        continue;
                    }

                    var bottleName = GetString(map, "Name")
                        ?? GetString(map, "name")
                        ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(bottleDir));
                    if (string.IsNullOrWhiteSpace(bottleName))
                    {
                        bottleName = Path.GetFileName(bottleDir);
                    }

                    foreach (var sectionName in new[] { "External_Programs", "programs" })
                    {
                        if (GetValue(map, sectionName) is not IDictionary programs)
                        {
                            continue;
                        }

                        foreach (DictionaryEntry entry in programs)
                        {
                            token.ThrowIfCancellationRequested();
                            var key = entry.Key?.ToString();
                            if (string.IsNullOrWhiteSpace(key) || entry.Value is not IDictionary program)
                            {
                                continue;
                            }

                            if (GetBool(program, "removed"))
                            {
                                continue;
                            }

                            try
                            {
                                var programName = GetString(program, "name") ?? key;
                                var programId = GetString(program, "id") ?? key;
                                var gameRoot = ResolveProgramRoot(bottleDir, program);
                                if (gameRoot is null || !Directory.Exists(gameRoot))
                                {
                                    continue;
                                }

                                var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
                                var identityId = $"{bottleName}:{programId}";
                                if (!seenGames.Add((identityId, NormalizeRootKey(normalizedRoot))))
                                {
                                    continue;
                                }

                                games.Add(new(
                                    new(GameProvider.Bottles, identityId),
                                    programName,
                                    normalizedRoot,
                                    yamlPath,
                                    Path.GetFullPath(bottleDir))
                                {
                                    Source = new("Bottles", yamlPath),
                                    Launch = ProviderLaunch.ForBottles(bottleDir, bottleName, programName, isFlatpak),
                                });
                            }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                            {
                                complete = false;
                                warnings.Add($"Could not read Bottles program '{key}' in {yamlPath}: {error.Message}");
                            }
                        }
                    }

                    sources.Add(new("Bottles", yamlPath, complete ? DiscoverySourceState.Complete : DiscoverySourceState.Partial));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or YamlException or ArgumentException)
                {
                    warnings.Add($"Could not read Bottles configuration {yamlPath}: {error.Message}");
                    sources.Add(new("Bottles", yamlPath, DiscoverySourceState.Unavailable, error.Message));
                }
            }
        }

        return new(games, warnings) { Sources = sources };
    }

    private static List<string> EnumerateBottleDirectories(string rootPath)
    {
        var results = new List<string>();
        if (File.Exists(Path.Combine(rootPath, "bottle.yml")))
        {
            results.Add(rootPath);
            return results;
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(rootPath))
            {
                if (File.Exists(Path.Combine(directory, "bottle.yml")))
                {
                    results.Add(directory);
                }
            }

            if (results.Count == 0)
            {
                var nested = Path.Combine(rootPath, "bottles");
                if (Directory.Exists(nested))
                {
                    foreach (var directory in Directory.EnumerateDirectories(nested))
                    {
                        if (File.Exists(Path.Combine(directory, "bottle.yml")))
                        {
                            results.Add(directory);
                        }
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Handled via empty bottle list.
        }

        return results;
    }

    private static string? ResolveProgramRoot(string bottleDir, IDictionary program)
    {
        var candidate = GetString(program, "folder");
        if (string.IsNullOrWhiteSpace(candidate))
        {
            var executablePath = GetString(program, "path");
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return null;
            }

            candidate = GetParentDirectory(executablePath);
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        if (IsWindowsDrivePath(candidate))
        {
            return EpicDiscovery.ResolveWinePath(bottleDir, candidate);
        }

        return Path.IsPathFullyQualified(candidate)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate))
            : null;
    }

    internal static bool IsWindowsDrivePath(string path) =>
        path.Length >= 3
        && char.IsAsciiLetter(path[0])
        && path[1] == ':'
        && path[2] is '\\' or '/';

    internal static string? GetParentDirectory(string path)
    {
        if (IsWindowsDrivePath(path))
        {
            var trimmed = path.TrimEnd('\\', '/');
            var separator = trimmed.LastIndexOfAny(['\\', '/']);
            if (separator <= 2)
            {
                return trimmed.Length >= 3 ? trimmed[..3] : null;
            }

            return trimmed[..separator];
        }

        return Path.GetDirectoryName(path);
    }

    internal static object? GetValue(IDictionary map, string key)
    {
        foreach (DictionaryEntry entry in map)
        {
            if (string.Equals(entry.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Value;
            }
        }

        return null;
    }

    internal static string? GetString(IDictionary map, string key)
    {
        var value = GetValue(map, key);
        var text = value?.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    internal static bool GetBool(IDictionary map, string key)
    {
        var value = GetValue(map, key);
        return value switch
        {
            bool flag => flag,
            string text => bool.TryParse(text.Trim(), out var parsed) && parsed,
            _ => false,
        };
    }

    private static string NormalizeRootKey(string path) =>
        OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
}
