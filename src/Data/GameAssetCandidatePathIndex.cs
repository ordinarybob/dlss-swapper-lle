using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using DlssSwapper.Shared;

namespace DLSS_Swapper.Data;

internal static class GameAssetCandidatePathIndex
{
    static readonly string[] _directoryPatterns = ScanPatternRules.BuiltInPatterns
        .Select(pattern => pattern.Replace('/', Path.DirectorySeparatorChar)).ToArray();

    static readonly object _patternLock = new();

    internal static IReadOnlyList<string> GetBuiltInDirectoryPatterns()
    {
        return _directoryPatterns;
    }

    internal static string[] NormalizeCustomDirectoryPatterns(IEnumerable<string> patterns)
    {
        return FastScanPatternGraph.NormalizeCustomPatterns(
            patterns,
            separator: Path.DirectorySeparatorChar,
            lowerCase: false,
            ignoreCase: true);
    }

    internal static bool TryCreateAdaptiveDirectoryPattern(
        string installPath,
        string assetPath,
        out string pattern)
    {
        pattern = string.Empty;
        var assetDirectory = Path.GetDirectoryName(Path.GetFullPath(assetPath));
        if (assetDirectory is null)
        {
            return false;
        }

        var relativeDirectory = Path.GetRelativePath(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath)),
            assetDirectory);
        return ScanPatternRules.TryCreateAdaptivePattern(relativeDirectory, Path.DirectorySeparatorChar, false, out pattern);
    }

    internal static int AddAdaptiveDirectoryPatterns(IEnumerable<string> patterns)
    {
        lock (_patternLock)
        {
            var existingPatterns = Settings.Instance.CustomGameAssetDirectoryPatterns;
            var normalizedExistingPatterns = NormalizeCustomDirectoryPatterns(existingPatterns);
            var mergedPatterns = NormalizeCustomDirectoryPatterns(existingPatterns.Concat(patterns));
            var newPatternCount = mergedPatterns
                .Except(normalizedExistingPatterns, StringComparer.OrdinalIgnoreCase)
                .Count();

            if (existingPatterns.SequenceEqual(mergedPatterns, StringComparer.OrdinalIgnoreCase) == false)
            {
                Settings.Instance.CustomGameAssetDirectoryPatterns = mergedPatterns;
            }

            _ = FastScanPatternGraph.GetOrCreateCached(
                mergedPatterns,
                separator: Path.DirectorySeparatorChar,
                lowerCase: false,
                ignoreCase: true);
            return newPatternCount;
        }
    }

    internal static IReadOnlyList<DiscoveredGameAsset> EnumerateCandidates(
        string installPath,
        CancellationToken cancellationToken = default)
    {
        return GetPatternGraph()
            .EnumerateCandidateFiles<DiscoveredGameAsset>(
                installPath,
                static (string fullPath, out DiscoveredGameAsset result) =>
                {
                    if (GameAssetPathIndex.TryGetAssetType(Path.GetFileName(fullPath.AsSpan()), out var assetType))
                    {
                        result = new DiscoveredGameAsset(fullPath, assetType);
                        return true;
                    }

                    result = default;
                    return false;
                },
                shouldIncludeFileName: static fileName => GameAssetPathIndex.TryGetAssetType(fileName, out _),
                pathComparer: StringComparer.OrdinalIgnoreCase,
                cancellationToken: cancellationToken)
            .ToArray();
    }

    // Shared directory discovery for asset scanning and manual launch setup.
    internal static IEnumerable<string> EnumerateCandidateDirectories(
        string installPath, CancellationToken cancellationToken = default)
    {
        return GetPatternGraph().EnumerateCandidateDirectories(installPath, cancellationToken);
    }

    static FastScanPatternGraph.PatternGraph GetPatternGraph()
    {
        var configuredCustomPatterns = Settings.Instance.CustomGameAssetDirectoryPatterns;
        var graph = FastScanPatternGraph.GetOrCreateCached(
            configuredCustomPatterns,
            separator: Path.DirectorySeparatorChar,
            lowerCase: false,
            ignoreCase: true);
        var normalizedCustomPatterns = graph.NormalizedCustomPatterns;
        if (configuredCustomPatterns.SequenceEqual(normalizedCustomPatterns, StringComparer.OrdinalIgnoreCase) == false)
        {
            lock (_patternLock)
            {
                if (Settings.Instance.CustomGameAssetDirectoryPatterns.SequenceEqual(configuredCustomPatterns, StringComparer.OrdinalIgnoreCase))
                {
                    Settings.Instance.CustomGameAssetDirectoryPatterns = normalizedCustomPatterns.ToArray();
                }
            }
        }

        return graph;
    }
}
