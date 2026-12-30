using System.Diagnostics;
using System.Globalization;
using System.Text;
using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Cli.Platform;

public sealed record SteamLaunchSyncResult(
    int FilesExamined,
    int FilesModified,
    int AppsUpdated,
    IReadOnlyList<string> Details,
    IReadOnlyList<string> Warnings);

public static class SteamLaunchOptionsSync
{
    private const long MaximumLocalConfigBytes = 128L * 1024 * 1024;
    private const string BackupSuffix = ".lle-bak";

    private static readonly string[] TargetVdfPath =
    [
        "UserLocalConfigStore",
        "Software",
        "Valve",
        "Steam",
        "apps",
    ];

    public static bool IsSteamRunning(string? homeDirectory = null)
    {
        var home = ResolveHomeDirectory(homeDirectory);
        if (!string.IsNullOrWhiteSpace(home))
        {
            string[] pidFiles =
            [
                Path.Combine(home, ".steam", "steam.pid"),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".steam", "steam.pid"),
            ];

            foreach (var pidFile in pidFiles)
            {
                if (IsPidFileProcessRunning(pidFile))
                {
                    return true;
                }
            }
        }

        if (OperatingSystem.IsLinux() && Directory.Exists("/proc"))
        {
            try
            {
                foreach (var entry in Directory.EnumerateDirectories("/proc"))
                {
                    var name = Path.GetFileName(entry);
                    if (!IsAllAsciiDigits(name))
                    {
                        continue;
                    }

                    var commPath = Path.Combine(entry, "comm");
                    try
                    {
                        var comm = File.ReadAllText(commPath).Trim();
                        if (comm.Equals("steam", StringComparison.OrdinalIgnoreCase)
                            || comm.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        // Transient process exited or permission denied; skip.
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Unable to enumerate /proc; fall back to pid-file results.
            }
        }

        return false;
    }

    public static string MergeLaunchOptions(
        string? existingLaunchOptions,
        DlssPresetSelection? effectivePresets)
    {
        var tokens = TokenizeLaunchOptions(existingLaunchOptions);
        var remaining = new List<string>(tokens.Count);
        var existingDrsValues = new List<string>();
        foreach (var token in tokens)
        {
            if (TryExtractDrsValue(token, out var drsValue))
            {
                if (!string.IsNullOrWhiteSpace(drsValue))
                {
                    existingDrsValues.Add(drsValue);
                }
                continue;
            }

            remaining.Add(token);
        }

        var existingDrs = existingDrsValues.Count == 0 ? null : string.Join(',', existingDrsValues);
        var drs = LinuxDlssPresets.MergeDrsSettings(existingDrs, effectivePresets);
        if (string.IsNullOrWhiteSpace(drs))
        {
            if (remaining.Count == 0
                || remaining.All(token => string.Equals(token, "%command%", StringComparison.Ordinal)))
            {
                return string.Empty;
            }

            return string.Join(' ', remaining);
        }

        var result = new List<string>(remaining.Count + 2)
        {
            $"{LinuxDlssPresets.DrsSettingsEnvironmentVariable}=\"{drs}\"",
        };
        result.AddRange(remaining);
        if (!remaining.Any(token => string.Equals(token, "%command%", StringComparison.Ordinal)))
        {
            result.Add("%command%");
        }

        return string.Join(' ', result);
    }

    public static string UpdateLocalConfigVdfText(
        string vdfText,
        IReadOnlyDictionary<string, DlssPresetSelection?> presetsByAppId,
        out int changedCount)
    {
        ArgumentNullException.ThrowIfNull(vdfText);
        ArgumentNullException.ThrowIfNull(presetsByAppId);

        var scanner = new VdfSpanEditor(vdfText, presetsByAppId);
        var edits = scanner.CollectEdits(out changedCount);
        if (edits.Count == 0)
        {
            return vdfText;
        }

        edits.Sort(static (left, right) =>
        {
            var startOrder = left.Start.CompareTo(right.Start);
            return startOrder != 0 ? startOrder : left.End.CompareTo(right.End);
        });

        var delta = 0;
        foreach (var edit in edits)
        {
            delta += edit.Replacement.Length - (edit.End - edit.Start);
        }

        var builder = new StringBuilder(Math.Max(0, vdfText.Length + delta));
        var cursor = 0;
        foreach (var edit in edits)
        {
            if (edit.Start < cursor)
            {
                throw new InvalidOperationException("Overlapping VDF span edits were generated.");
            }

            if (edit.Start > cursor)
            {
                builder.Append(vdfText, cursor, edit.Start - cursor);
            }

            builder.Append(edit.Replacement);
            cursor = edit.End;
        }

        if (cursor < vdfText.Length)
        {
            builder.Append(vdfText, cursor, vdfText.Length - cursor);
        }

        return builder.ToString();
    }

    public static IReadOnlyList<string> DiscoverLocalConfigPaths(
        LinuxLibraryState state,
        string? homeDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        return DiscoverLocalConfigPaths(
            state.AdditionalSteamRoots ?? [],
            includeDefaultRoots: true,
            homeDirectory);
    }

    internal static IReadOnlyList<string> DiscoverLocalConfigPaths(
        IEnumerable<string> additionalSteamRoots,
        bool includeDefaultRoots,
        string? homeDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(additionalSteamRoots);
        var candidates = new List<string>();
        if (includeDefaultRoots)
        {
            var options = new SteamDiscoveryOptions
            {
                HomeDirectory = homeDirectory,
                XdgDataHome = string.IsNullOrWhiteSpace(homeDirectory)
                    ? null
                    : Path.Combine(homeDirectory, ".local", "share"),
            };
            candidates.AddRange(SteamDiscovery.GetDefaultRoots(options));
        }

        candidates.AddRange(additionalSteamRoots);

        var canonicalRoots = new HashSet<string>(PathComparers.FileSystemPath);
        foreach (var rawCandidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(rawCandidate))
            {
                continue;
            }

            try
            {
                var normalized = NormalizeSteamRootCandidate(rawCandidate);
                if (!Directory.Exists(normalized))
                {
                    continue;
                }

                canonicalRoots.Add(CanonicalizeDirectory(normalized));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                // Ignore inaccessible candidate root.
            }
        }

        var localConfigs = new HashSet<string>(PathComparers.FileSystemPath);
        foreach (var steamRoot in canonicalRoots)
        {
            try
            {
                var userData = FindChildDirectoryIgnoreCase(steamRoot, "userdata");
                if (userData is null)
                {
                    continue;
                }

                foreach (var accountDir in Directory.EnumerateDirectories(userData))
                {
                    var configDir = FindChildDirectoryIgnoreCase(accountDir, "config");
                    if (configDir is null)
                    {
                        continue;
                    }

                    var vdfPath = FindChildFileIgnoreCase(configDir, "localconfig.vdf");
                    if (vdfPath is null)
                    {
                        continue;
                    }

                    localConfigs.Add(CanonicalizeFile(vdfPath));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Ignore inaccessible userdata directories.
            }
        }

        return localConfigs
            .OrderBy(path => path, PathComparers.FileSystemPath)
            .ToArray();
    }

    public static SteamLaunchSyncResult Sync(
        LinuxLibraryState state,
        IReadOnlyList<SteamGame> steamGames,
        bool dryRun = false,
        Func<bool>? isSteamRunning = null,
        IEnumerable<string>? explicitLocalConfigPaths = null,
        string? singleAppId = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(steamGames);

        var checkSteamRunning = isSteamRunning ?? (() => IsSteamRunning());
        if (!dryRun && checkSteamRunning())
        {
            throw new InvalidOperationException(
                "Steam is currently running. Close Steam completely before syncing Launch Options so Steam does not overwrite localconfig.vdf.");
        }

        var details = new List<string>();
        var warnings = new List<string>();
        if (dryRun && checkSteamRunning())
        {
            warnings.Add("Steam appears to be running; close Steam completely before applying Launch Options changes.");
        }

        var normalizedSingleAppId = string.IsNullOrWhiteSpace(singleAppId) ? null : singleAppId.Trim();
        var presetsByAppId = BuildPresetsByAppId(state, steamGames, normalizedSingleAppId, warnings);

        IReadOnlyList<string> paths = explicitLocalConfigPaths is not null
            ? explicitLocalConfigPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(path.Trim()))
                .Distinct(PathComparers.FileSystemPath)
                .ToArray()
            : DiscoverLocalConfigPaths(state);

        if (paths.Count == 0)
        {
            warnings.Add("No Steam localconfig.vdf files were found.");
            return new SteamLaunchSyncResult(0, 0, 0, details, warnings);
        }

        var filesExamined = 0;
        var filesModified = 0;
        var appsUpdated = 0;

        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                warnings.Add($"localconfig.vdf was not found: {path}");
                continue;
            }

            try
            {
                var info = new FileInfo(path);
                if (info.Length > MaximumLocalConfigBytes)
                {
                    warnings.Add($"Skipped {path}: file exceeds the 128 MiB safety limit.");
                    continue;
                }

                filesExamined++;
                var rawBytes = File.ReadAllBytes(path);
                var hasBom = rawBytes.Length >= 3
                    && rawBytes[0] == 0xEF
                    && rawBytes[1] == 0xBB
                    && rawBytes[2] == 0xBF;
                var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom);
                var vdfText = encoding.GetString(hasBom ? rawBytes.AsSpan(3) : rawBytes.AsSpan());

                var updatedText = UpdateLocalConfigVdfText(vdfText, presetsByAppId, out var changedCount);
                if (changedCount == 0)
                {
                    details.Add($"No Launch Options changes needed in {path}");
                    continue;
                }

                appsUpdated += changedCount;
                if (dryRun)
                {
                    details.Add($"[dry-run] Would update {changedCount} app(s) in {path}");
                    continue;
                }

                var backupPath = path + BackupSuffix;
                if (!File.Exists(backupPath))
                {
                    WriteBytesAtomically(backupPath, rawBytes);
                }
                WriteBytesAtomically(path, encoding.GetBytes(updatedText));
                filesModified++;
                details.Add($"Updated {changedCount} app(s) in {path} (backup: {backupPath})");
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or FormatException
                or InvalidDataException)
            {
                warnings.Add($"Could not update {path}: {exception.Message}");
            }
        }

        return new SteamLaunchSyncResult(
            filesExamined,
            filesModified,
            appsUpdated,
            details,
            warnings);
    }

    private static Dictionary<string, DlssPresetSelection?> BuildPresetsByAppId(
        LinuxLibraryState state,
        IReadOnlyList<SteamGame> steamGames,
        string? singleAppId,
        List<string> warnings)
    {
        var presetsByAppId = new Dictionary<string, DlssPresetSelection?>(StringComparer.OrdinalIgnoreCase);
        var matchedSingle = false;

        foreach (var game in steamGames)
        {
            if (singleAppId is not null
                && !string.Equals(game.AppId, singleAppId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matchedSingle = true;
            var perGame = FindGamePreset(state, game.InstallDirectory, game.AppId);
            var effective = LinuxDlssPresets.ResolveEffective(perGame, state.GlobalDlssPresets);
            presetsByAppId[game.AppId] = effective;
        }

        if (singleAppId is not null && !matchedSingle)
        {
            if (state.GameDlssPresets is not null
                && state.GameDlssPresets.TryGetValue(singleAppId, out var directPreset))
            {
                presetsByAppId[singleAppId] = LinuxDlssPresets.ResolveEffective(directPreset, state.GlobalDlssPresets);
            }
            else
            {
                warnings.Add($"Steam app ID '{singleAppId}' was not found in discovered Steam games.");
            }
        }

        return presetsByAppId;
    }

    private static DlssPresetSelection? FindGamePreset(
        LinuxLibraryState state,
        string installDirectory,
        string appId)
    {
        if (state.GameDlssPresets is null || state.GameDlssPresets.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(installDirectory))
        {
            var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory.Trim()));
            if (state.GameDlssPresets.TryGetValue(normalizedPath, out var byPath))
            {
                return byPath;
            }

            if (OperatingSystem.IsWindows())
            {
                foreach (var (key, value) in state.GameDlssPresets)
                {
                    if (PathComparers.FileSystemPath.Equals(key, normalizedPath))
                    {
                        return value;
                    }
                }
            }
        }

        if (state.GameDlssPresets.TryGetValue(appId, out var byAppId))
        {
            return byAppId;
        }

        return null;
    }

    private static void WriteBytesAtomically(string targetPath, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new IOException($"Target path has no parent directory: {targetPath}");
        var tempPath = Path.Combine(
            directory,
            $".{Path.GetFileName(targetPath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static bool IsPidFileProcessRunning(string pidFile)
    {
        if (!File.Exists(pidFile))
        {
            return false;
        }

        try
        {
            var text = File.ReadAllText(pidFile).Trim();
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
                || pid <= 0)
            {
                return false;
            }

            if (OperatingSystem.IsLinux())
            {
                return Directory.Exists($"/proc/{pid}");
            }

            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsAllAsciiDigits(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static string ResolveHomeDirectory(string? homeDirectory)
    {
        if (!string.IsNullOrWhiteSpace(homeDirectory))
        {
            return homeDirectory;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
        }

        return home;
    }

    private static string NormalizeSteamRootCandidate(string candidate)
    {
        var expanded = candidate.Trim();
        if (expanded == "~" || expanded.StartsWith("~/", StringComparison.Ordinal))
        {
            var home = ResolveHomeDirectory(null);
            expanded = expanded.Length == 1
                ? home
                : Path.Combine(home, expanded[2..]);
        }

        var fullPath = Path.GetFullPath(expanded);
        if (File.Exists(fullPath)
            && string.Equals(
                Path.GetFileName(fullPath),
                "libraryfolders.vdf",
                StringComparison.OrdinalIgnoreCase))
        {
            return Directory.GetParent(fullPath)?.Parent?.FullName ?? fullPath;
        }

        if (string.Equals(
                Path.GetFileName(Path.TrimEndingDirectorySeparator(fullPath)),
                "steamapps",
                StringComparison.OrdinalIgnoreCase))
        {
            return Directory.GetParent(Path.TrimEndingDirectorySeparator(fullPath))?.FullName ?? fullPath;
        }

        return fullPath;
    }

    private static string CanonicalizeDirectory(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = new DirectoryInfo(fullPath);
        var resolved = directory.ResolveLinkTarget(returnFinalTarget: true) as DirectoryInfo
            ?? directory;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved.FullName));
    }

    private static string CanonicalizeFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var file = new FileInfo(fullPath);
        var resolved = file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo
            ?? file;
        return Path.GetFullPath(resolved.FullName);
    }

    private static string? FindChildDirectoryIgnoreCase(string parent, string expectedName)
    {
        var exact = Path.Combine(parent, expectedName);
        if (Directory.Exists(exact))
        {
            return exact;
        }

        if (!Directory.Exists(parent))
        {
            return null;
        }

        return Directory.EnumerateDirectories(parent)
            .FirstOrDefault(path => string.Equals(
                Path.GetFileName(path),
                expectedName,
                StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindChildFileIgnoreCase(string parent, string expectedName)
    {
        var exact = Path.Combine(parent, expectedName);
        if (File.Exists(exact))
        {
            return exact;
        }

        if (!Directory.Exists(parent))
        {
            return null;
        }

        return Directory.EnumerateFiles(parent)
            .FirstOrDefault(path => string.Equals(
                Path.GetFileName(path),
                expectedName,
                StringComparison.OrdinalIgnoreCase));
    }

    internal static List<string> TokenizeLaunchOptions(string? input)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(input))
        {
            return tokens;
        }

        var length = input.Length;
        var index = 0;
        while (index < length)
        {
            while (index < length && char.IsWhiteSpace(input[index]))
            {
                index++;
            }

            if (index >= length)
            {
                break;
            }

            var start = index;
            char activeQuote = '\0';
            while (index < length)
            {
                var ch = input[index];
                if (activeQuote != '\0')
                {
                    if (ch == '\\'
                        && index + 1 < length
                        && (activeQuote == '"' || input[index + 1] == activeQuote || input[index + 1] == '\\'))
                    {
                        index += 2;
                        continue;
                    }

                    if (ch == activeQuote)
                    {
                        activeQuote = '\0';
                    }

                    index++;
                }
                else
                {
                    if (char.IsWhiteSpace(ch))
                    {
                        break;
                    }

                    if (ch is '"' or '\'')
                    {
                        activeQuote = ch;
                        index++;
                        continue;
                    }

                    if (ch == '\\' && index + 1 < length)
                    {
                        index += 2;
                        continue;
                    }

                    index++;
                }
            }

            tokens.Add(input[start..index]);
        }

        return tokens;
    }

    private static bool TryExtractDrsValue(string token, out string value)
    {
        var span = token.AsSpan();
        if (span.Length >= 2
            && ((span[0] == '"' && span[^1] == '"')
                || (span[0] == '\'' && span[^1] == '\'')))
        {
            span = span[1..^1];
        }

        var prefix = $"{LinuxDlssPresets.DrsSettingsEnvironmentVariable}=";
        if (!span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = string.Empty;
            return false;
        }

        var rawValue = span[prefix.Length..];
        if (rawValue.Length >= 2
            && ((rawValue[0] == '"' && rawValue[^1] == '"')
                || (rawValue[0] == '\'' && rawValue[^1] == '\'')))
        {
            rawValue = rawValue[1..^1];
        }

        value = rawValue.ToString();
        return true;
    }

    internal static string EscapeVdfString(string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\':
                    builder.Append(@"\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append(@"\n");
                    break;
                case '\r':
                    builder.Append(@"\r");
                    break;
                case '\t':
                    builder.Append(@"\t");
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        return builder.ToString();
    }

    private enum TokenKind
    {
        End,
        String,
        OpenBrace,
        CloseBrace,
    }

    private readonly record struct VdfToken(TokenKind Kind, string Value, int Start, int End);

    private readonly record struct TextEdit(int Start, int End, string Replacement);

    private sealed class VdfSpanEditor
    {
        private const int MaximumDepth = 64;
        private const int MaximumTokenLength = 2 * 1024 * 1024;

        private readonly string _text;
        private readonly IReadOnlyDictionary<string, DlssPresetSelection?> _presetsByAppId;
        private readonly string _newline;
        private readonly List<TextEdit> _edits = [];
        private int _position;
        private int _changedCount;

        internal VdfSpanEditor(
            string text,
            IReadOnlyDictionary<string, DlssPresetSelection?> presetsByAppId)
        {
            _text = text;
            _presetsByAppId = presetsByAppId;
            _newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        }

        internal List<TextEdit> CollectEdits(out int changedCount)
        {
            if (_text.Length > 0 && _text[0] == '\uFEFF')
            {
                _position = 1;
            }

            ScanObject(
                expectClosingBrace: false,
                depth: 0,
                onTargetPath: true,
                isTargetApp: false,
                targetPreset: null);

            changedCount = _changedCount;
            return _edits;
        }

        private void ScanObject(
            bool expectClosingBrace,
            int depth,
            bool onTargetPath,
            bool isTargetApp,
            DlssPresetSelection? targetPreset)
        {
            if (depth > MaximumDepth)
            {
                throw Error($"KeyValues nesting exceeds {MaximumDepth} levels.", _position);
            }

            var foundLaunchOptions = false;
            string? firstEntryIndent = null;

            while (true)
            {
                var key = ReadToken();
                if (key.Kind == TokenKind.End)
                {
                    if (expectClosingBrace)
                    {
                        throw Error("Unexpected end of file; expected '}'.", key.Start);
                    }

                    return;
                }

                if (key.Kind == TokenKind.CloseBrace)
                {
                    if (!expectClosingBrace)
                    {
                        throw Error("Unexpected '}'.", key.Start);
                    }

                    if (isTargetApp && !foundLaunchOptions)
                    {
                        var merged = MergeLaunchOptions(null, targetPreset);
                        if (!string.IsNullOrEmpty(merged))
                        {
                            AddInsertLaunchOptionsEdit(key.Start, firstEntryIndent, merged);
                            _changedCount++;
                        }
                    }

                    return;
                }

                if (key.Kind != TokenKind.String)
                {
                    throw Error("Expected a key.", key.Start);
                }

                if (isTargetApp && firstEntryIndent is null)
                {
                    firstEntryIndent = TryGetLineIndent(key.Start);
                }

                var value = ReadToken();
                switch (value.Kind)
                {
                    case TokenKind.String:
                        if (isTargetApp
                            && string.Equals(key.Value, "LaunchOptions", StringComparison.OrdinalIgnoreCase))
                        {
                            foundLaunchOptions = true;
                            var merged = MergeLaunchOptions(value.Value, targetPreset);
                            if (!string.Equals(merged, value.Value, StringComparison.Ordinal))
                            {
                                if (string.IsNullOrEmpty(merged))
                                {
                                    AddRemoveEntryEdit(key.Start, value.End);
                                }
                                else
                                {
                                    _edits.Add(new TextEdit(
                                        value.Start,
                                        value.End,
                                        $"\"{EscapeVdfString(merged)}\""));
                                }

                                _changedCount++;
                            }
                        }

                        break;

                    case TokenKind.OpenBrace:
                        if (onTargetPath && depth < TargetVdfPath.Length)
                        {
                            var matchesSegment = string.Equals(
                                key.Value,
                                TargetVdfPath[depth],
                                StringComparison.OrdinalIgnoreCase);
                            ScanObject(
                                expectClosingBrace: true,
                                depth: depth + 1,
                                onTargetPath: matchesSegment,
                                isTargetApp: false,
                                targetPreset: null);
                        }
                        else if (onTargetPath && depth == TargetVdfPath.Length)
                        {
                            var matchesApp = _presetsByAppId.TryGetValue(key.Value, out var preset);
                            ScanObject(
                                expectClosingBrace: true,
                                depth: depth + 1,
                                onTargetPath: false,
                                isTargetApp: matchesApp,
                                targetPreset: matchesApp ? preset : null);
                        }
                        else
                        {
                            ScanObject(
                                expectClosingBrace: true,
                                depth: depth + 1,
                                onTargetPath: false,
                                isTargetApp: false,
                                targetPreset: null);
                        }

                        break;

                    default:
                        throw Error($"Missing value for key '{key.Value}'.", value.Start);
                }
            }
        }

        private string? TryGetLineIndent(int tokenStart)
        {
            var lineStart = tokenStart;
            while (lineStart > 0 && _text[lineStart - 1] is ' ' or '\t')
            {
                lineStart--;
            }

            if (lineStart == 0 || _text[lineStart - 1] is '\n' or '\r')
            {
                return _text[lineStart..tokenStart];
            }

            return null;
        }

        private void AddInsertLaunchOptionsEdit(int closeBraceStart, string? firstEntryIndent, string mergedValue)
        {
            var escaped = EscapeVdfString(mergedValue);
            var closeLineStart = closeBraceStart;
            while (closeLineStart > 0 && _text[closeLineStart - 1] is ' ' or '\t')
            {
                closeLineStart--;
            }

            if (closeLineStart == 0 || _text[closeLineStart - 1] is '\n' or '\r')
            {
                var closeIndent = _text[closeLineStart..closeBraceStart];
                var innerIndent = firstEntryIndent ?? (closeIndent + "\t");
                _edits.Add(new TextEdit(
                    closeLineStart,
                    closeLineStart,
                    $"{innerIndent}\"LaunchOptions\"\t\t\"{escaped}\"{_newline}"));
            }
            else
            {
                var leadingSpace = closeBraceStart > 0 && char.IsWhiteSpace(_text[closeBraceStart - 1])
                    ? string.Empty
                    : " ";
                _edits.Add(new TextEdit(
                    closeBraceStart,
                    closeBraceStart,
                    $"{leadingSpace}\"LaunchOptions\" \"{escaped}\" "));
            }
        }

        private void AddRemoveEntryEdit(int keyStart, int valueEnd)
        {
            var lineStart = keyStart;
            while (lineStart > 0 && _text[lineStart - 1] is ' ' or '\t')
            {
                lineStart--;
            }

            var ownsLinePrefix = lineStart == 0 || _text[lineStart - 1] is '\n' or '\r';

            var afterValue = valueEnd;
            while (afterValue < _text.Length && _text[afterValue] is ' ' or '\t')
            {
                afterValue++;
            }

            var ownsLineSuffix = false;
            var lineEnd = afterValue;
            if (afterValue >= _text.Length)
            {
                ownsLineSuffix = true;
            }
            else if (_text[afterValue] == '\r'
                     && afterValue + 1 < _text.Length
                     && _text[afterValue + 1] == '\n')
            {
                ownsLineSuffix = true;
                lineEnd = afterValue + 2;
            }
            else if (_text[afterValue] is '\n' or '\r')
            {
                ownsLineSuffix = true;
                lineEnd = afterValue + 1;
            }

            if (ownsLinePrefix && ownsLineSuffix)
            {
                _edits.Add(new TextEdit(lineStart, lineEnd, string.Empty));
                return;
            }

            var deleteStart = keyStart;
            var deleteEnd = afterValue;
            if (deleteEnd == valueEnd && deleteStart > 0 && _text[deleteStart - 1] is ' ' or '\t')
            {
                while (deleteStart > 0 && _text[deleteStart - 1] is ' ' or '\t')
                {
                    deleteStart--;
                }
            }

            _edits.Add(new TextEdit(deleteStart, deleteEnd, string.Empty));
        }

        private VdfToken ReadToken()
        {
            SkipTrivia();
            if (_position >= _text.Length)
            {
                return new VdfToken(TokenKind.End, string.Empty, _position, _position);
            }

            var start = _position;
            return _text[_position] switch
            {
                '{' => SingleCharacterToken(TokenKind.OpenBrace, start),
                '}' => SingleCharacterToken(TokenKind.CloseBrace, start),
                '"' => ReadQuotedToken(),
                _ => ReadBareToken(),
            };
        }

        private VdfToken SingleCharacterToken(TokenKind kind, int start)
        {
            _position++;
            return new VdfToken(kind, _text[start].ToString(), start, _position);
        }

        private VdfToken ReadQuotedToken()
        {
            var start = _position++;
            var value = new StringBuilder();
            while (_position < _text.Length)
            {
                var current = _text[_position++];
                if (current == '"')
                {
                    return new VdfToken(TokenKind.String, value.ToString(), start, _position);
                }

                if (current != '\\')
                {
                    value.Append(current);
                    EnsureTokenLength(value.Length, start);
                    continue;
                }

                if (_position >= _text.Length)
                {
                    throw Error("Unterminated escape sequence.", _position - 1);
                }

                var escaped = _text[_position++];
                value.Append(escaped switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '"' => '"',
                    '\\' => '\\',
                    _ => '\\',
                });
                if (escaped is not ('n' or 'r' or 't' or '"' or '\\'))
                {
                    value.Append(escaped);
                }

                EnsureTokenLength(value.Length, start);
            }

            throw Error("Unterminated quoted string.", start);
        }

        private VdfToken ReadBareToken()
        {
            var start = _position;
            while (_position < _text.Length
                   && !char.IsWhiteSpace(_text[_position])
                   && _text[_position] is not ('{' or '}' or '"')
                   && !(_text[_position] == '/'
                        && _position + 1 < _text.Length
                        && _text[_position + 1] == '/'))
            {
                _position++;
                EnsureTokenLength(_position - start, start);
            }

            if (_position == start)
            {
                throw Error($"Unexpected character '{_text[_position]}'.", _position);
            }

            return new VdfToken(TokenKind.String, _text[start.._position], start, _position);
        }

        private void SkipTrivia()
        {
            while (_position < _text.Length)
            {
                if (char.IsWhiteSpace(_text[_position]) || _text[_position] == '\uFEFF')
                {
                    _position++;
                    continue;
                }

                if (_text[_position] == '/'
                    && _position + 1 < _text.Length
                    && _text[_position + 1] == '/')
                {
                    _position += 2;
                    while (_position < _text.Length && _text[_position] is not ('\r' or '\n'))
                    {
                        _position++;
                    }

                    continue;
                }

                break;
            }
        }

        private static void EnsureTokenLength(int length, int position)
        {
            if (length > MaximumTokenLength)
            {
                throw Error($"Token exceeds {MaximumTokenLength:N0} characters.", position);
            }
        }

        private static FormatException Error(string message, int position) =>
            new($"{message} Character {position}.");
    }
}
