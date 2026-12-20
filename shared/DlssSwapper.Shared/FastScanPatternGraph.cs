using System.IO.Enumeration;
using System.Security;
using System.Text;

namespace DlssSwapper.Shared;

public delegate bool FileNamePredicate(ReadOnlySpan<char> fileName);

public delegate bool CandidateFileSelector<TResult>(string fullPath, out TResult result);

/// <summary>Shared canonicalized directory-pattern DAG/trie built on <see cref="ScanPatternRules"/>.</summary>
public static class FastScanPatternGraph
{
    private const int EnumerationBufferSize = 64 * 1024;
    private const string Wildcard = "*";

    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, CacheEntry> Cache = new();

    private readonly record struct CacheKey(char Separator, bool LowerCase, bool IgnoreCase, bool IncludeBuiltInPatterns);
    private sealed record CacheEntry(string[] RawPatterns, PatternGraph Graph);

    public static bool TryNormalizePattern(
        string? pattern,
        out string normalized,
        char? separator = null,
        bool lowerCase = false)
    {
        var value = NormalizePatternCore(pattern, separator ?? Path.DirectorySeparatorChar, lowerCase);
        normalized = value ?? string.Empty;
        return value is not null;
    }

    public static string[] NormalizeCustomPatterns(
        IEnumerable<string> patterns,
        char? separator = null,
        bool lowerCase = false,
        bool? ignoreCase = null)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        var sep = separator ?? Path.DirectorySeparatorChar;
        var resolvedIgnoreCase = ignoreCase ?? OperatingSystem.IsWindows();
        var comparer = resolvedIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var builtIns = ScanPatternRules.BuiltInPatterns
            .Select(pattern => NormalizePatternCore(pattern, sep, lowerCase)!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return ScanPatternRules.RemoveSubsumed(
                ScanPatternRules.BuiltInPatterns.Concat(patterns),
                pattern => NormalizePatternCore(pattern, sep, lowerCase),
                sep)
            .Where(pattern => !builtIns.Contains(pattern))
            .OrderBy(static pattern => pattern, comparer)
            .ToArray();
    }

    public static PatternGraph CreateGraph(
        IEnumerable<string>? customPatterns = null,
        char? separator = null,
        bool lowerCase = false,
        bool? ignoreCase = null,
        bool includeBuiltInPatterns = true)
    {
        var sep = separator ?? Path.DirectorySeparatorChar;
        var resolvedIgnoreCase = ignoreCase ?? OperatingSystem.IsWindows();
        var comparer = resolvedIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var rawCustom = customPatterns is null ? [] : customPatterns.ToArray();

        string[] normalizedCustom;
        string[] effectivePatterns;
        if (includeBuiltInPatterns)
        {
            var builtIns = ScanPatternRules.BuiltInPatterns
                .Select(pattern => NormalizePatternCore(pattern, sep, lowerCase)!)
                .ToArray();
            var builtInSet = builtIns.ToHashSet(StringComparer.OrdinalIgnoreCase);
            effectivePatterns = ScanPatternRules.RemoveSubsumed(
                builtIns.Concat(rawCustom),
                pattern => NormalizePatternCore(pattern, sep, lowerCase),
                sep);
            normalizedCustom = effectivePatterns
                .Where(pattern => !builtInSet.Contains(pattern))
                .OrderBy(static pattern => pattern, comparer)
                .ToArray();
        }
        else
        {
            effectivePatterns = ScanPatternRules.RemoveSubsumed(
                rawCustom,
                pattern => NormalizePatternCore(pattern, sep, lowerCase),
                sep);
            normalizedCustom = effectivePatterns
                .OrderBy(static pattern => pattern, comparer)
                .ToArray();
        }

        var root = BuildCanonicalGraph(effectivePatterns, sep, resolvedIgnoreCase, comparer);
        return new PatternGraph(root, normalizedCustom, sep, resolvedIgnoreCase, comparer);
    }

    public static PatternGraph GetOrCreateCached(
        IEnumerable<string>? customPatterns,
        char? separator = null,
        bool lowerCase = false,
        bool? ignoreCase = null,
        bool includeBuiltInPatterns = true)
    {
        var sep = separator ?? Path.DirectorySeparatorChar;
        var resolvedIgnoreCase = ignoreCase ?? OperatingSystem.IsWindows();
        var comparer = resolvedIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var rawSnapshot = customPatterns is null ? [] : customPatterns.ToArray();
        var key = new CacheKey(sep, lowerCase, resolvedIgnoreCase, includeBuiltInPatterns);

        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var cached)
                && cached.RawPatterns.SequenceEqual(rawSnapshot, comparer))
            {
                return cached.Graph;
            }
        }

        var compiled = CreateGraph(rawSnapshot, sep, lowerCase, resolvedIgnoreCase, includeBuiltInPatterns);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var cached)
                && cached.RawPatterns.SequenceEqual(rawSnapshot, comparer))
            {
                return cached.Graph;
            }

            Cache[key] = new CacheEntry(rawSnapshot, compiled);
            return compiled;
        }
    }

    private static string? NormalizePatternCore(string? pattern, char separator, bool lowerCase)
    {
        if (pattern is null)
        {
            return null;
        }

        if (pattern.Length == 0)
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        var normalized = pattern.Trim()
            .Replace('\\', separator)
            .Replace('/', separator)
            .Trim(separator);
        if (normalized.Length == 0)
        {
            return null;
        }

        var components = normalized.Split(separator, StringSplitOptions.RemoveEmptyEntries);
        if (components.Length == 0
            || components.Any(static component => component is "." or ".."
                || component.Contains(':', StringComparison.Ordinal)))
        {
            return null;
        }

        var joined = string.Join(separator, components);
        return lowerCase ? joined.ToLowerInvariant() : joined;
    }

    private static PatternNode BuildCanonicalGraph(
        IEnumerable<string> patterns,
        char separator,
        bool ignoreCase,
        StringComparer comparer)
    {
        var root = new PatternNode(comparer);
        foreach (var pattern in patterns)
        {
            var current = root;
            if (pattern.Length > 0)
            {
                foreach (var component in pattern.Split(separator, StringSplitOptions.RemoveEmptyEntries))
                {
                    current = component == Wildcard
                        ? current.WildcardChild ??= new PatternNode(comparer)
                        : current.GetOrAddLiteral(component);
                }
            }

            current.IsCandidate = true;
        }

        return CanonicalizePatternTree(root, ignoreCase, comparer);
    }

    private static PatternNode CanonicalizePatternTree(PatternNode root, bool ignoreCase, StringComparer comparer)
    {
        var canonicalNodes = new Dictionary<string, PatternNode>(StringComparer.Ordinal);
        var canonicalNodeIds = new Dictionary<PatternNode, int>(ReferenceEqualityComparer.Instance);

        PatternNode Canonicalize(PatternNode node)
        {
            var wildcardChild = node.WildcardChild is null
                ? null
                : Canonicalize(node.WildcardChild);
            var literalChildren = node.LiteralChildren
                .OrderBy(static pair => pair.Key, comparer)
                .Select(pair => new KeyValuePair<string, PatternNode>(pair.Key, Canonicalize(pair.Value)))
                .ToArray();

            var signature = new StringBuilder()
                .Append(node.IsCandidate ? '1' : '0')
                .Append('|')
                .Append(wildcardChild is null ? -1 : canonicalNodeIds[wildcardChild])
                .Append('|')
                .Append(literalChildren.Length)
                .Append('|');
            foreach (var child in literalChildren)
            {
                var normalizedName = ignoreCase ? child.Key.ToUpperInvariant() : child.Key;
                signature.Append(normalizedName.Length)
                    .Append(':')
                    .Append(normalizedName)
                    .Append(':')
                    .Append(canonicalNodeIds[child.Value])
                    .Append('|');
            }

            var signatureText = signature.ToString();
            if (canonicalNodes.TryGetValue(signatureText, out var canonicalNode))
            {
                return canonicalNode;
            }

            node.WildcardChild = wildcardChild;
            node.LiteralChildren.Clear();
            foreach (var child in literalChildren)
            {
                node.LiteralChildren.Add(child.Key, child.Value);
            }

            canonicalNodes.Add(signatureText, node);
            canonicalNodeIds.Add(node, canonicalNodeIds.Count);
            return node;
        }

        return Canonicalize(root);
    }

    private readonly record struct PendingDirectory(string Path, List<PatternNode> States);

    internal sealed class PatternNode(StringComparer comparer)
    {
        private readonly StringComparer _comparer = comparer;

        internal Dictionary<string, PatternNode> LiteralChildren { get; } = new(comparer);
        internal PatternNode? WildcardChild { get; set; }
        internal bool IsCandidate { get; set; }
        internal bool HasChildren => LiteralChildren.Count > 0 || WildcardChild is not null;

        internal PatternNode GetOrAddLiteral(string component)
        {
            if (!LiteralChildren.TryGetValue(component, out var child))
            {
                child = new PatternNode(_comparer);
                LiteralChildren.Add(component, child);
            }

            return child;
        }
    }

    public sealed class PatternGraph
    {
        private readonly PatternNode _root;
        private readonly StringComparer _comparer;

        internal PatternGraph(
            PatternNode root,
            string[] normalizedCustomPatterns,
            char separator,
            bool ignoreCase,
            StringComparer comparer)
        {
            _root = root;
            NormalizedCustomPatterns = Array.AsReadOnly(normalizedCustomPatterns);
            Separator = separator;
            IgnoreCase = ignoreCase;
            _comparer = comparer;
        }

        public IReadOnlyList<string> NormalizedCustomPatterns { get; }
        public char Separator { get; }
        public bool IgnoreCase { get; }
        public bool IsRootCandidate => _root.IsCandidate;

        public IEnumerable<string> EnumerateCandidateDirectories(
            string installPath,
            CancellationToken cancellationToken = default,
            Action<string>? onWarning = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(installPath))
            {
                yield break;
            }

            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
            if (!Directory.Exists(root))
            {
                yield break;
            }

            if (IsDirectoryReparsePoint(root, out var rootError))
            {
                onWarning?.Invoke(rootError is null
                    ? $"Skipped symbolic link '{root}'."
                    : $"Could not inspect '{root}': {rootError}");
                yield break;
            }

            if (_root.IsCandidate)
            {
                yield return root;
            }

            var pending = new Stack<PendingDirectory>();
            pending.Push(new PendingDirectory(root, [_root]));
            while (pending.TryPop(out var current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var directory in EnumerateNextDirectories(current, onWarning, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var nextStates = GetNextStates(current.States, Path.GetFileName(directory));
                    if (nextStates.Count == 0)
                    {
                        continue;
                    }

                    if (nextStates.Exists(static node => node.IsCandidate))
                    {
                        yield return directory;
                    }

                    if (nextStates.Exists(static node => node.HasChildren))
                    {
                        pending.Push(new PendingDirectory(directory, nextStates));
                    }
                }
            }
        }

        public IEnumerable<TResult> EnumerateCandidateFiles<TResult>(
            string installPath,
            CandidateFileSelector<TResult> selector,
            FileNamePredicate? shouldIncludeFileName = null,
            IEqualityComparer<string>? pathComparer = null,
            Action<string>? onWarning = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(selector);
            return EnumerateCandidateFilesCore(
                installPath,
                selector,
                shouldIncludeFileName,
                pathComparer ?? _comparer,
                onWarning,
                cancellationToken);
        }

        private IEnumerable<TResult> EnumerateCandidateFilesCore<TResult>(
            string installPath,
            CandidateFileSelector<TResult> selector,
            FileNamePredicate? shouldIncludeFileName,
            IEqualityComparer<string> pathComparer,
            Action<string>? onWarning,
            CancellationToken cancellationToken)
        {
            var discoveredPaths = new HashSet<string>(pathComparer);
            foreach (var directory in EnumerateCandidateDirectories(installPath, cancellationToken, onWarning))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var enumerable = new FileSystemEnumerable<string>(
                    directory,
                    (ref FileSystemEntry entry) => entry.ToFullPath(),
                    new EnumerationOptions
                    {
                        AttributesToSkip = onWarning is null ? FileAttributes.ReparsePoint : (FileAttributes)0,
                        BufferSize = EnumerationBufferSize,
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = false,
                    })
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    {
                        if (entry.IsDirectory)
                        {
                            return false;
                        }

                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            onWarning?.Invoke($"Skipped symbolic link '{entry.ToFullPath()}'.");
                            return false;
                        }

                        return shouldIncludeFileName is null || shouldIncludeFileName(entry.FileName);
                    },
                };

                IEnumerator<string>? enumerator = null;
                try
                {
                    bool initialized;
                    try
                    {
                        enumerator = enumerable.GetEnumerator();
                        initialized = true;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        onWarning?.Invoke($"Could not inspect candidate directory '{directory}': {error.Message}");
                        initialized = false;
                    }

                    if (!initialized || enumerator is null)
                    {
                        continue;
                    }

                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        bool hasNext;
                        string filePath = string.Empty;
                        try
                        {
                            hasNext = enumerator.MoveNext();
                            if (hasNext)
                            {
                                filePath = enumerator.Current;
                            }
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                        {
                            onWarning?.Invoke($"Could not inspect candidate directory '{directory}': {error.Message}");
                            hasNext = false;
                        }

                        if (!hasNext)
                        {
                            break;
                        }

                        var fullPath = Path.GetFullPath(filePath);
                        if (!discoveredPaths.Add(fullPath))
                        {
                            continue;
                        }

                        bool isLink;
                        try
                        {
                            isLink = File.ResolveLinkTarget(fullPath, returnFinalTarget: false) is not null;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                        {
                            onWarning?.Invoke($"Could not inspect '{fullPath}': {error.Message}");
                            continue;
                        }

                        if (isLink)
                        {
                            onWarning?.Invoke($"Skipped symbolic link '{fullPath}'.");
                            continue;
                        }

                        if (selector(fullPath, out var result))
                        {
                            yield return result;
                        }
                    }
                }
                finally
                {
                    enumerator?.Dispose();
                }
            }
        }

        private IEnumerable<string> EnumerateNextDirectories(
            PendingDirectory current,
            Action<string>? onWarning,
            CancellationToken cancellationToken)
        {
            var hasWildcard = current.States.Exists(static state => state.WildcardChild is not null);
            var requiresDirectoryScan = hasWildcard || (IgnoreCase && !OperatingSystem.IsWindows());
            if (requiresDirectoryScan)
            {
                foreach (var directory in EnumerateChildDirectories(current.Path, onWarning, cancellationToken))
                {
                    yield return directory;
                }

                yield break;
            }

            var literalNames = new HashSet<string>(_comparer);
            foreach (var state in current.States)
            {
                foreach (var key in state.LiteralChildren.Keys)
                {
                    literalNames.Add(key);
                }
            }

            foreach (var directoryName in literalNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.Combine(current.Path, directoryName);
                var isCandidateDirectory = false;
                var isLink = false;
                try
                {
                    var attributes = File.GetAttributes(directory);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        isLink = (attributes & FileAttributes.ReparsePoint) != 0
                            || Directory.ResolveLinkTarget(directory, returnFinalTarget: false) is not null;
                        isCandidateDirectory = !isLink;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                {
                    // A missing or inaccessible literal path is simply not a candidate.
                }

                if (isLink)
                {
                    onWarning?.Invoke($"Skipped symbolic link '{directory}'.");
                    continue;
                }

                if (isCandidateDirectory)
                {
                    yield return directory;
                }
            }
        }

        private static IEnumerable<string> EnumerateChildDirectories(
            string path,
            Action<string>? onWarning,
            CancellationToken cancellationToken)
        {
            var enumerable = new FileSystemEnumerable<string>(
                path,
                (ref FileSystemEntry entry) => entry.ToFullPath(),
                new EnumerationOptions
                {
                    AttributesToSkip = onWarning is null ? FileAttributes.ReparsePoint : (FileAttributes)0,
                    BufferSize = EnumerationBufferSize,
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false,
                })
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                {
                    if (!entry.IsDirectory)
                    {
                        return false;
                    }

                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        onWarning?.Invoke($"Skipped symbolic link '{entry.ToFullPath()}'.");
                        return false;
                    }

                    return true;
                },
            };

            IEnumerator<string>? enumerator = null;
            try
            {
                bool initialized;
                try
                {
                    enumerator = enumerable.GetEnumerator();
                    initialized = true;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                {
                    onWarning?.Invoke($"Could not enumerate '{path}': {error.Message}");
                    initialized = false;
                }

                if (!initialized || enumerator is null)
                {
                    yield break;
                }

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool hasNext;
                    string directory = string.Empty;
                    try
                    {
                        hasNext = enumerator.MoveNext();
                        if (hasNext)
                        {
                            directory = enumerator.Current;
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        onWarning?.Invoke($"Could not enumerate '{path}': {error.Message}");
                        hasNext = false;
                    }

                    if (!hasNext)
                    {
                        yield break;
                    }

                    bool isLink;
                    try
                    {
                        isLink = Directory.ResolveLinkTarget(directory, returnFinalTarget: false) is not null;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        onWarning?.Invoke($"Could not inspect '{directory}': {error.Message}");
                        continue;
                    }

                    if (isLink)
                    {
                        onWarning?.Invoke($"Skipped symbolic link '{directory}'.");
                        continue;
                    }

                    yield return directory;
                }
            }
            finally
            {
                enumerator?.Dispose();
            }
        }

        private static List<PatternNode> GetNextStates(IReadOnlyList<PatternNode> states, string directoryName)
        {
            var nextStates = new List<PatternNode>();
            foreach (var state in states)
            {
                if (state.LiteralChildren.TryGetValue(directoryName, out var literalChild))
                {
                    AddDistinct(nextStates, literalChild);
                }

                if (state.WildcardChild is not null)
                {
                    AddDistinct(nextStates, state.WildcardChild);
                }
            }

            return nextStates;
        }

        private static void AddDistinct(List<PatternNode> states, PatternNode state)
        {
            if (!states.Contains(state))
            {
                states.Add(state);
            }
        }

        private static bool IsDirectoryReparsePoint(string path, out string? error)
        {
            error = null;
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
                    || Directory.ResolveLinkTarget(path, returnFinalTarget: false) is not null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                error = ex.Message;
                return true;
            }
        }
    }
}
