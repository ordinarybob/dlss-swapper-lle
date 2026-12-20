using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record CandidateFileResult(
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Warnings);

public static class FastScanPatternIndex
{
    public static IReadOnlyList<string> BuiltInPatterns => ScanPatternRules.BuiltInPatterns;

    public static IReadOnlyList<string> NormalizeCustomPatterns(
        IEnumerable<string> patterns) =>
        FastScanPatternGraph.NormalizeCustomPatterns(
            patterns,
            separator: '/',
            lowerCase: true,
            ignoreCase: true);

    public static bool TryNormalizePattern(string? pattern, out string normalized) =>
        FastScanPatternGraph.TryNormalizePattern(
            pattern,
            out normalized,
            separator: '/',
            lowerCase: true);

    public static CandidateFileResult EnumerateFastCandidates(
        string gameRoot,
        IEnumerable<string>? customPatterns = null,
        CancellationToken cancellationToken = default)
    {
        var root = ValidateRoot(gameRoot);
        var warnings = new List<string>();
        var graph = FastScanPatternGraph.GetOrCreateCached(
            customPatterns,
            separator: '/',
            lowerCase: true,
            ignoreCase: true,
            includeBuiltInPatterns: true);
        var files = graph.EnumerateCandidateFiles<string>(
                root,
                static (string fullPath, out string result) =>
                {
                    result = fullPath;
                    return true;
                },
                static fileName => IsSupportedFileName(fileName),
                PathComparers.FileSystemPath,
                warnings.Add,
                cancellationToken)
            .OrderBy(path => path, PathComparers.FileSystemPath)
            .ToArray();

        return new CandidateFileResult(files, warnings);
    }

    public static CandidateFileResult EnumerateDeepCandidates(
        string gameRoot,
        CancellationToken cancellationToken = default)
    {
        var root = ValidateRoot(gameRoot);
        var warnings = new List<string>();
        var files = new HashSet<string>(PathComparers.FileSystemPath);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProbeCandidateDirectory(current, files, warnings);
            foreach (var directory in EnumerateDirectories(current, warnings))
            {
                pending.Push(directory);
            }
        }

        return new CandidateFileResult(
            files.OrderBy(path => path, PathComparers.FileSystemPath).ToArray(),
            warnings);
    }

    public static bool TryCreateAdaptivePattern(
        string gameRoot,
        string assetPath,
        out string pattern)
    {
        var root = ValidateRoot(gameRoot);
        var directory = Path.GetDirectoryName(Path.GetFullPath(assetPath));
        pattern = string.Empty;
        if (directory is null)
        {
            return false;
        }

        var relative = Path.GetRelativePath(root, directory);
        return ScanPatternRules.TryCreateAdaptivePattern(relative, '/', true, out pattern);
    }

    private static bool IsSupportedFileName(ReadOnlySpan<char> fileName)
    {
        var name = fileName.ToString();
        return DllTypes.TryFromFileName(name, out _)
            || DLSS_Swapper.Data.Streamline.StreamlineComponentSet.FileNames.Contains(
                name,
                StringComparer.OrdinalIgnoreCase);
    }

    private static string ValidateRoot(string gameRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Game directory does not exist: {root}");
        }

        return root;
    }

    private static IEnumerable<string> EnumerateDirectories(
        string path,
        List<string> warnings)
    {
        string[] directories;
        try
        {
            directories = Directory.GetDirectories(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Could not enumerate '{path}': {exception.Message}");
            yield break;
        }

        foreach (var directory in directories)
        {
            bool isLink;
            try
            {
                isLink = PathSafety.IsSymbolicLink(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not inspect '{directory}': {exception.Message}");
                continue;
            }

            if (isLink)
            {
                warnings.Add($"Skipped symbolic link '{directory}'.");
                continue;
            }

            yield return directory;
        }
    }

    private static void ProbeCandidateDirectory(
        string directory,
        HashSet<string> files,
        List<string> warnings)
    {
        string[] candidates;
        try
        {
            candidates = Directory.GetFiles(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Could not inspect candidate directory '{directory}': {exception.Message}");
            return;
        }

        foreach (var path in candidates)
        {
            if (!IsSupportedFileName(Path.GetFileName(path.AsSpan())))
            {
                continue;
            }

            try
            {
                if (PathSafety.IsSymbolicLink(path))
                {
                    warnings.Add($"Skipped symbolic link '{path}'.");
                    continue;
                }

                files.Add(Path.GetFullPath(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not inspect '{path}': {exception.Message}");
            }
        }
    }
}
