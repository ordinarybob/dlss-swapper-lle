using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Cli.Platform;

public sealed record ProviderDiscoveryResult(IReadOnlyList<ProviderGame> Games, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<DiscoverySourceOutcome> Sources { get; init; } = [];
}

public static class EpicDiscovery
{
    private const long MaximumInstallationsBytes = 32L * 1024 * 1024;
    private const long MaximumCatalogCacheBytes = 64L * 1024 * 1024;

    private sealed record EpicV2Installation(
        string InstallationId,
        bool Complete,
        string? ParentInstallationId,
        string? Dir,
        string? ItemId,
        string? Namespace,
        string? AppName,
        string? DisplayName);

    private sealed record EpicV2CatalogItem(
        string? Title,
        bool IsGame,
        string? LocalIconPath,
        string? CoverUrl);

    public static ProviderDiscoveryResult Discover(IEnumerable<string> winePrefixes, CancellationToken token)
    {
        var games = new List<ProviderGame>(); var warnings = new List<string>();
        var sources = new List<DiscoverySourceOutcome>();
        foreach (var prefix in winePrefixes.Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var foundAnySource = false;
                var complete = true;
                var seen = new HashSet<(string Id, string Root)>();

                var manifests = ResolveWinePath(prefix, @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests");
                if (Directory.Exists(manifests))
                {
                    foundAnySource = true;
                    foreach (var file in Directory.EnumerateFiles(manifests).Where(path => path.EndsWith(".item", StringComparison.OrdinalIgnoreCase)))
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            if (new FileInfo(file).Length > 4 * 1024 * 1024) throw new IOException("Manifest exceeds 4 MiB.");
                            using var input = File.OpenRead(file); using var document = JsonDocument.Parse(input);
                            var item = document.RootElement;
                            if (!item.TryGetProperty("AppCategories", out var categories)
                                || categories.ValueKind != JsonValueKind.Array || !categories.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == "games")) continue;
                            if (item.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) continue;
                            var id = Required(item, "CatalogItemId");
                            var name = Required(item, "DisplayName");
                            var windowsInstall = Required(item, "InstallLocation");
                            var install = ResolveWinePath(prefix, windowsInstall);
                            if (!Directory.Exists(install)) warnings.Add($"Epic game {name} is unavailable at {install}");
                            var aliases = item.TryGetProperty("AppName", out var app) && app.ValueKind == JsonValueKind.String
                                && !string.IsNullOrWhiteSpace(app.GetString())
                                ? new[] { new ProviderGameIdentity(GameProvider.Epic, "app:" + app.GetString()) } : [];
                            seen.Add((id, NormalizeRootKey(install)));
                            games.Add(new(new(GameProvider.Epic, id), name, install, file, Path.GetFullPath(prefix))
                            { Source = new("EpicPrefix", prefix), IdentityAliases = aliases, Launch = ProviderLaunch.ForEpic(prefix, id, windowsInstall) });
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
                        { complete = false; warnings.Add($"Could not read Epic manifest {file}: {error.Message}"); }
                    }
                }

                var v2Directories = FindEpicV2Directories(prefix, token, warnings, out var userRegHadIssues);
                if (userRegHadIssues) complete = false;
                foreach (var v2Directory in v2Directories)
                {
                    token.ThrowIfCancellationRequested();
                    var installationsPath = Path.Combine(v2Directory, "installations.jsonl");
                    if (!File.Exists(installationsPath))
                    {
                        continue;
                    }

                    foundAnySource = true;
                    var catalog = ReadEpicV2CatalogCache(v2Directory, warnings, out var catalogPartial);
                    if (catalogPartial) complete = false;
                    var discoveredV2 = ReadEpicV2Installations(prefix, installationsPath, catalog, seen, warnings, token, out var v2Partial);
                    if (v2Partial) complete = false;
                    games.AddRange(discoveredV2);
                }

                if (!foundAnySource)
                {
                    sources.Add(new("EpicPrefix", prefix, DiscoverySourceState.Unavailable, "Manifest directory is missing or inaccessible."));
                    continue;
                }

                sources.Add(new("EpicPrefix", prefix, complete ? DiscoverySourceState.Complete : DiscoverySourceState.Partial));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { warnings.Add($"Could not scan Epic prefix {prefix}: {error.Message}"); sources.Add(new("EpicPrefix", prefix, DiscoverySourceState.Unavailable, error.Message)); }
        }
        return new(games, warnings) { Sources = sources };
    }

    internal static IReadOnlyList<string> ResolveLocalAppDataPaths(
        string prefix,
        CancellationToken token,
        List<string> warnings,
        out bool hasIssues)
    {
        var results = new List<string>();
        hasIssues = false;
        var userRegPath = Path.Combine(prefix, "user.reg");
        if (!File.Exists(userRegPath))
        {
            return results;
        }

        var user = WineRegistryReader.Read(userRegPath, key =>
            key.Equals(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", StringComparison.OrdinalIgnoreCase), token);
        warnings.AddRange(user.Warnings);
        if (user.Warnings.Count > 0) hasIssues = true;

        foreach (var section in user.Sections)
        {
            if (!section.Values.TryGetValue("Local AppData", out var directory) || string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            try
            {
                results.Add(ResolveWinePath(prefix, directory));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                hasIssues = true;
                warnings.Add($"Invalid Local AppData path in {userRegPath}: {error.Message}");
            }
        }

        return results.Distinct(PathComparers.FileSystemPath).ToArray();
    }

    private static IReadOnlyList<string> FindEpicV2Directories(
        string prefix,
        CancellationToken token,
        List<string> warnings,
        out bool hasIssues)
    {
        var candidates = new List<string>();
        foreach (var localAppData in ResolveLocalAppDataPaths(prefix, token, warnings, out hasIssues))
        {
            candidates.Add(Path.Combine(localAppData, "com.epicgames.eglv2"));
        }

        var usersDirectory = Path.Combine(prefix, "drive_c", "users");
        if (Directory.Exists(usersDirectory))
        {
            try
            {
                foreach (var userDirectory in Directory.EnumerateDirectories(usersDirectory))
                {
                    token.ThrowIfCancellationRequested();
                    candidates.Add(Path.Combine(userDirectory, "AppData", "Local", "com.epicgames.eglv2"));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                hasIssues = true;
                warnings.Add($"Could not enumerate Wine users in {prefix}: {error.Message}");
            }
        }

        return candidates
            .Distinct(PathComparers.FileSystemPath)
            .Where(Directory.Exists)
            .ToArray();
    }

    private static Dictionary<string, EpicV2CatalogItem> ReadEpicV2CatalogCache(
        string eglv2Directory,
        List<string> warnings,
        out bool partial)
    {
        partial = false;
        var map = new Dictionary<string, EpicV2CatalogItem>(StringComparer.Ordinal);
        var catalogPath = Path.Combine(eglv2Directory, "cache", "prod", "catalog-cache.json");
        if (!File.Exists(catalogPath))
        {
            return map;
        }

        try
        {
            if (new FileInfo(catalogPath).Length > MaximumCatalogCacheBytes)
            {
                throw new IOException("Epic v2 catalog cache exceeds 64 MiB.");
            }

            using var input = File.OpenRead(catalogPath);
            using var document = JsonDocument.Parse(input);
            if (!document.RootElement.TryGetProperty("items", out var itemsElement))
            {
                return map;
            }

            var imagesDirectory = Path.Combine(eglv2Directory, "images");
            if (itemsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in itemsElement.EnumerateObject())
                {
                    AddCatalogEntry(map, property.Name, property.Value, imagesDirectory);
                }
            }
            else if (itemsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in itemsElement.EnumerateArray())
                {
                    AddCatalogEntry(map, null, element, imagesDirectory);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            partial = true;
            warnings.Add($"Could not read Epic v2 catalog cache {catalogPath}: {error.Message}");
        }

        return map;
    }

    private static void AddCatalogEntry(
        Dictionary<string, EpicV2CatalogItem> map,
        string? propertyKey,
        JsonElement entry,
        string imagesDirectory)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var item = entry.TryGetProperty("item", out var inner) && inner.ValueKind == JsonValueKind.Object
            ? inner
            : entry;

        var title = OptionalString(item, "title") ?? OptionalString(entry, "title");
        var isGame = HasGamesCategory(item, entry);
        var (localIconPath, coverUrl) = ExtractCoverImage(item, imagesDirectory);
        var catalogItem = new EpicV2CatalogItem(title, isGame, localIconPath, coverUrl);

        if (!string.IsNullOrWhiteSpace(propertyKey))
        {
            map[propertyKey] = catalogItem;
        }

        var id = OptionalString(item, "id") ?? OptionalString(entry, "id");
        var ns = OptionalString(item, "namespace") ?? OptionalString(entry, "namespace");
        if (id is not null)
        {
            map[id] = catalogItem;
            if (ns is not null)
            {
                map[$"{ns}:{id}"] = catalogItem;
            }
        }
    }

    private static bool HasGamesCategory(JsonElement item, JsonElement wrapper)
    {
        JsonElement categories;
        if (item.TryGetProperty("categories", out var itemCategories) && itemCategories.ValueKind == JsonValueKind.Array)
        {
            categories = itemCategories;
        }
        else if (wrapper.TryGetProperty("categories", out var wrapperCategories) && wrapperCategories.ValueKind == JsonValueKind.Array)
        {
            categories = wrapperCategories;
        }
        else
        {
            return true;
        }

        foreach (var category in categories.EnumerateArray())
        {
            if (category.ValueKind == JsonValueKind.String
                && string.Equals(category.GetString(), "games", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (category.ValueKind == JsonValueKind.Object
                && category.TryGetProperty("path", out var pathProperty)
                && pathProperty.ValueKind == JsonValueKind.String
                && string.Equals(pathProperty.GetString(), "games", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static (string? LocalIconPath, string? CoverUrl) ExtractCoverImage(JsonElement item, string imagesDirectory)
    {
        if (!item.TryGetProperty("keyImages", out var keyImages) || keyImages.ValueKind != JsonValueKind.Array)
        {
            return (null, null);
        }

        string? tallLocal = null;
        string? tallUrl = null;
        string? boxLocal = null;
        string? boxUrl = null;

        foreach (var image in keyImages.EnumerateArray())
        {
            if (image.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var type = OptionalString(image, "type");
            if (string.Equals(type, "DieselGameBoxTall", StringComparison.OrdinalIgnoreCase))
            {
                tallUrl ??= OptionalString(image, "url");
                tallLocal ??= ResolveLocalCatalogImage(imagesDirectory, OptionalString(image, "md5"));
            }
            else if (string.Equals(type, "DieselGameBox", StringComparison.OrdinalIgnoreCase))
            {
                boxUrl ??= OptionalString(image, "url");
                boxLocal ??= ResolveLocalCatalogImage(imagesDirectory, OptionalString(image, "md5"));
            }
        }

        return (tallLocal ?? boxLocal, tallUrl ?? boxUrl);
    }

    private static string? ResolveLocalCatalogImage(string imagesDirectory, string? md5)
    {
        if (string.IsNullOrWhiteSpace(md5) || md5.Any(character => !Uri.IsHexDigit(character)))
        {
            return null;
        }

        var lower = md5.ToLowerInvariant();
        foreach (var candidate in new[]
        {
            Path.Combine(imagesDirectory, md5 + ".jpg"),
            Path.Combine(imagesDirectory, lower + ".jpg"),
            Path.Combine(imagesDirectory, md5 + ".png"),
            Path.Combine(imagesDirectory, lower + ".png"),
        })
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static List<ProviderGame> ReadEpicV2Installations(
        string prefix,
        string installationsPath,
        IReadOnlyDictionary<string, EpicV2CatalogItem> catalog,
        HashSet<(string Id, string Root)> seen,
        List<string> warnings,
        CancellationToken token,
        out bool partial)
    {
        partial = false;
        var results = new List<ProviderGame>();
        var installations = new Dictionary<string, EpicV2Installation>(StringComparer.Ordinal);

        try
        {
            if (new FileInfo(installationsPath).Length > MaximumInstallationsBytes)
            {
                throw new IOException("Epic v2 installations.jsonl exceeds 32 MiB.");
            }

            foreach (var rawLine in File.ReadLines(installationsPath))
            {
                token.ThrowIfCancellationRequested();
                var line = rawLine.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                try
                {
                    using var document = JsonDocument.Parse(line);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var root = document.RootElement;
                    var installationId = OptionalString(root, "installationId");
                    if (installationId is null)
                    {
                        continue;
                    }

                    var isComplete = root.TryGetProperty("complete", out var completeElement)
                        && completeElement.ValueKind == JsonValueKind.True;
                    installations[installationId] = new EpicV2Installation(
                        installationId,
                        isComplete,
                        OptionalString(root, "parentInstallationId"),
                        OptionalString(root, "dir"),
                        OptionalString(root, "itemId"),
                        OptionalString(root, "namespace"),
                        OptionalString(root, "appName"),
                        OptionalString(root, "displayName") ?? OptionalString(root, "title"));
                }
                catch (JsonException error)
                {
                    partial = true;
                    warnings.Add($"Could not parse line in Epic v2 manifest {installationsPath}: {error.Message}");
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            partial = true;
            warnings.Add($"Could not read Epic v2 manifest {installationsPath}: {error.Message}");
            return results;
        }

        foreach (var record in installations.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!record.Complete
                || !string.IsNullOrWhiteSpace(record.ParentInstallationId)
                || string.IsNullOrWhiteSpace(record.Dir)
                || string.IsNullOrWhiteSpace(record.ItemId))
            {
                continue;
            }

            try
            {
                EpicV2CatalogItem? catalogItem = null;
                if (!string.IsNullOrWhiteSpace(record.Namespace))
                {
                    catalog.TryGetValue($"{record.Namespace}:{record.ItemId}", out catalogItem);
                }

                if (catalogItem is null)
                {
                    catalog.TryGetValue(record.ItemId, out catalogItem);
                }

                if (catalogItem is not null && !catalogItem.IsGame)
                {
                    continue;
                }

                var install = ResolveWinePath(prefix, record.Dir);
                var normalizedInstall = Path.TrimEndingDirectorySeparator(Path.GetFullPath(install));
                if (!seen.Add((record.ItemId, NormalizeRootKey(normalizedInstall))))
                {
                    continue;
                }

                var name = catalogItem?.Title
                    ?? record.DisplayName
                    ?? Path.GetFileName(normalizedInstall);
                if (!Directory.Exists(normalizedInstall))
                {
                    warnings.Add($"Epic game {name} is unavailable at {normalizedInstall}");
                }

                var aliases = !string.IsNullOrWhiteSpace(record.AppName)
                    ? new[] { new ProviderGameIdentity(GameProvider.Epic, "app:" + record.AppName) }
                    : [];
                results.Add(new(new(GameProvider.Epic, record.ItemId), name, normalizedInstall, installationsPath, Path.GetFullPath(prefix))
                {
                    Source = new("EpicPrefix", prefix),
                    IdentityAliases = aliases,
                    LocalIconPath = catalogItem?.LocalIconPath,
                    CoverUrl = catalogItem?.CoverUrl,
                    Launch = ProviderLaunch.ForEpic(prefix, record.ItemId, record.Dir),
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                partial = true;
                warnings.Add($"Could not read Epic v2 installation {record.InstallationId} in {installationsPath}: {error.Message}");
            }
        }

        return results;
    }

    public static string ResolveWinePath(string prefix, string windowsPath)
    {
        if (!Path.IsPathFullyQualified(prefix)) throw new IOException("Wine prefix must be an absolute path.");
        var normalized = windowsPath.Replace('\\', '/');
        if (normalized.Length < 3 || !char.IsAsciiLetter(normalized[0]) || normalized[1] != ':' || normalized[2] != '/')
            throw new IOException("Expected an absolute Windows drive path.");
        var drive = char.ToLowerInvariant(normalized[0]);
        var root = drive == 'c' ? Path.Combine(prefix, "drive_c") : Path.Combine(prefix, "dosdevices", drive + ":");
        if (drive != 'c') root = new DirectoryInfo(root).ResolveLinkTarget(true)?.FullName
            ?? throw new IOException($"Wine drive {drive}: has no readable mapping.");
        foreach (var part in normalized[3..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is "." or ".." || part.Contains(':')) throw new IOException("Unsupported path component in Epic manifest.");
            var exact = Path.Combine(root, part);
            if (Directory.Exists(exact) || File.Exists(exact) || !Directory.Exists(root)) { root = exact; continue; }
            var matches = Directory.EnumerateFileSystemEntries(root)
                .Where(path => Path.GetFileName(path).Equals(part, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length > 1) throw new IOException("Ambiguous Windows path casing in Wine prefix.");
            root = matches.Length == 1 ? matches[0] : exact;
        }
        return Path.GetFullPath(root);
    }

    private static string NormalizeRootKey(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() ? normalized.ToUpperInvariant() : normalized;
    }

    private static string? OptionalString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    private static string Required(JsonElement item, string name) => item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
        ? value.GetString()! : throw new IOException($"Missing {name}.");
}
