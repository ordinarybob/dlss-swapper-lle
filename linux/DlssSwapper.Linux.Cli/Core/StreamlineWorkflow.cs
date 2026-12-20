using DLSS_Swapper.Data.Streamline;

namespace DlssSwapper.Linux.Cli.Core;

/// <summary>Experimental explicit-game adapter. All writes use the shared component-set engine.</summary>
public static class StreamlineWorkflow
{
    private static readonly Dictionary<string, string> CanonicalFileNames =
        StreamlineComponentSet.FileNames.ToDictionary(name => name, name => name, StringComparer.OrdinalIgnoreCase);

    public static StreamlineComponentOperationResult Execute(
        string gameRoot, string action, string? packageDirectory = null, bool dryRun = false,
        Translations? translations = null, IDllSignatureVerifier? verifier = null,
        bool allowUntrusted = false, CancellationToken cancellationToken = default)
    {
        if (action is not ("inspect" or "update" or "restore" or "recover"))
            throw new ArgumentException("Unknown Streamline action.", nameof(action));
        var root = ValidateGameRoot(gameRoot);

        var installed = StreamlineComponentSet.FindInstalled(root);
        var pending = StreamlineComponentSet.HasPendingRecovery(root);
        if (action == "inspect")
            return new(true, installed.Count, Describe(root, installed, pending));
        if (dryRun)
        {
            // Do not validate/download/extract packages or acquire mutation locks on this path.
            return new(true, installed.Count,
                $"Dry run: Streamline {action}; no files changed.\n{Describe(root, installed, pending)}");
        }
        if (action == "recover")
        {
            var result = StreamlineComponentSet.RecoverInterrupted(root);
            if (translations is null || !result.Success) return result;
            return result with { Message = result.Message switch
            {
                "No interrupted Streamline operation was found." => translations.Get("Linux_StreamlineNoRecovery", result.Message),
                "Interrupted Streamline operations recovered." => translations.Get("Linux_StreamlineRecovered", result.Message),
                _ => result.Message,
            } };
        }
        if (pending) return new(false, 0, "An interrupted Streamline operation needs recovery before update or restore.");
        if (action == "restore") return StreamlineComponentSet.RestoreOriginals(installed, boundaryRoot: root);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        StreamlineComponentSet.ValidatePackage(packageDirectory);
        using var leases = VerifyPackageSources(packageDirectory, installed, verifier, allowUntrusted, translations, cancellationToken, out var verificationError);
        if (verificationError is not null)
            return new(false, 0, verificationError);
        return StreamlineComponentSet.UpdateExisting(packageDirectory, installed, boundaryRoot: root);
    }

    public static string ValidateGameRoot(string gameRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        if (root == Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root)!))
            throw new ArgumentException("Select a game installation folder, not a filesystem root.");
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("Select the real game installation folder, not a symbolic link.");

        return root;
    }

    public static StreamlinePreviewSnapshot Preview(string gameRoot, string? packageDirectory)
    {
        var root = ValidateGameRoot(gameRoot);
        return StreamlineDecisionPreview.Create(root, StreamlineComponentSet.FindInstalled(root), packageDirectory);
    }

    public static StreamlineComponentOperationResult ApplySelection(
        string gameRoot, string? packageDirectory, StreamlinePreviewSnapshot confirmed, bool restore,
        Translations? translations = null, IDllSignatureVerifier? verifier = null,
        bool allowUntrusted = false, CancellationToken cancellationToken = default)
    {
        string T(string key, string fallback, params object?[] args) => translations?.Format(key, fallback, args) ?? string.Format(fallback, args);
        var root = ValidateGameRoot(gameRoot);
        if (StreamlineComponentSet.HasPendingRecovery(root))
            return new(false, 0, T("Linux_StreamlineRecoveryRequired", "Recover the interrupted operation before applying or restoring files."));
        var targets = confirmed.Components.Select(item => item.TargetPath).ToArray();
        if (targets.Length == 0) return new(false, 0, T("Linux_StreamlineSelectComponent", "Select at least one component."));
        StreamlinePreviewSnapshot fresh;
        try
        {
            fresh = Preview(root, packageDirectory).SelectTargets(targets);
        }
        catch (InvalidOperationException ex)
        {
            return new(false, 0, ex.Message);
        }
        if (!confirmed.IsEquivalentTo(fresh, restore))
            return new(false, 0, T("Linux_StreamlineFilesChanged", "Files changed since confirmation. Review the refreshed versions and try again."));
        if (restore)
        {
            if (!fresh.CanRestore) return new(false, 0, T("Linux_StreamlineNoRestorable", "No selected originals can be restored, or a source is unavailable."));
            return LocalizeResult(StreamlineComponentSet.RestoreOriginals(targets, expectedPreview: confirmed, boundaryRoot: root), true, translations);
        }
        if (!fresh.CanUpdate) return new(false, 0, T("Linux_StreamlineNoUpdatable", "No selected files need updating, or a source is unavailable."));
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        StreamlineComponentSet.ValidatePackage(packageDirectory);
        using var leases = VerifyPackageSources(packageDirectory, targets, verifier, allowUntrusted, translations, cancellationToken, out var verificationError);
        if (verificationError is not null)
            return new(false, 0, verificationError);
        return LocalizeResult(StreamlineComponentSet.UpdateExisting(packageDirectory, targets, expectedPreview: confirmed, boundaryRoot: root), false, translations);
    }

    internal static void RejectLinks(string path, string boundaryRoot)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullBoundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(boundaryRoot));
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = fullBoundary.EndsWith(Path.DirectorySeparatorChar) || fullBoundary.EndsWith(Path.AltDirectorySeparatorChar)
            ? fullBoundary
            : fullBoundary + Path.DirectorySeparatorChar;
        var withinBoundary = string.Equals(fullPath, fullBoundary, comparison) || fullPath.StartsWith(prefix, comparison);
        if (withinBoundary)
        {
            for (string? current = fullPath; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                RejectSingleLink(current);
                if (comparer.Equals(Path.TrimEndingDirectorySeparator(current), fullBoundary))
                {
                    break;
                }
            }
            return;
        }

        RejectSingleLink(fullPath);
    }

    private static void RejectSingleLink(string current)
    {
        FileSystemInfo? target = null;
        try
        {
            target = File.ResolveLinkTarget(current, returnFinalTarget: false);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        if (target is not null)
        {
            throw new IOException($"Linked component paths are not supported: {current}");
        }

        try
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"Linked component paths are not supported: {current}");
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal static IReadOnlyList<string> ResolvePackageSourcePaths(string packageDirectory, IEnumerable<string> targetPaths)
    {
        var fullPackage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageDirectory));
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return targetPaths
            .Select(path => CanonicalFileNames.TryGetValue(Path.GetFileName(path), out var canonical) ? canonical : Path.GetFileName(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => Path.Combine(fullPackage, name))
            .Distinct(comparer)
            .OrderBy(path => path, comparer)
            .ToArray();
    }

    internal static IDisposable? VerifyPackageSources(
        string packageDirectory,
        IEnumerable<string> targetPaths,
        IDllSignatureVerifier? verifier,
        bool allowUntrusted,
        Translations? translations,
        CancellationToken cancellationToken,
        out string? error)
    {
        var task = VerifyPackageSourcesAsync(packageDirectory, targetPaths, verifier, allowUntrusted, translations, cancellationToken);
        var (leases, failure) = SynchronizationContext.Current is null
            ? task.GetAwaiter().GetResult()
            : Task.Run(() => task).GetAwaiter().GetResult();
        error = failure;
        return leases;
    }

    internal static async Task<(IDisposable? Leases, string? Error)> VerifyPackageSourcesAsync(
        string packageDirectory,
        IEnumerable<string> targetPaths,
        IDllSignatureVerifier? verifier,
        bool allowUntrusted,
        Translations? translations,
        CancellationToken cancellationToken)
    {
        if (allowUntrusted || verifier is null)
        {
            return (null, null);
        }

        string T(string key, string fallback, params object?[] args) => translations?.Format(key, fallback, args) ?? string.Format(fallback, args);
        var fullPackage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageDirectory));
        var sourcePaths = ResolvePackageSourcePaths(fullPackage, targetPaths);
        if (sourcePaths.Count == 0)
        {
            return (null, null);
        }

        var leases = new LeaseGroup();
        try
        {
            foreach (var sourcePath in sourcePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RejectLinks(sourcePath, fullPackage);
                var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                leases.Add(stream);
                var result = await verifier.VerifyAsync(sourcePath, cancellationToken).ConfigureAwait(false);
                if (!result.IsValid)
                {
                    leases.Dispose();
                    return (null, T("Linux_StreamlineSignatureFailed", "Streamline component {0} failed signature verification: {1}", Path.GetFileName(sourcePath), result.Message));
                }
            }

            return (leases, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            leases.Dispose();
            return (null, ex.Message);
        }
        catch
        {
            leases.Dispose();
            throw;
        }
    }

    private sealed class LeaseGroup : IDisposable
    {
        private readonly List<FileStream> _streams = [];
        public void Add(FileStream stream) => _streams.Add(stream);
        public void Dispose()
        {
            foreach (var stream in _streams)
            {
                stream.Dispose();
            }
            _streams.Clear();
        }
    }

    private static StreamlineComponentOperationResult LocalizeResult(StreamlineComponentOperationResult result,
        bool restore, Translations? translations)
    {
        // Shared engine diagnostics retain their original detail; successful operation counts
        // come from the engine rather than being inferred from translated message text.
        if (translations is null || !result.Success) return result;
        return result with { Message = result.ComponentCount == 0
            ? translations.Get("Linux_StreamlineNoChanges", "All Streamline components already match; no files changed.")
            : translations.Format(restore ? "Linux_StreamlineRestored" : "Linux_StreamlineUpdated",
                restore ? "Restored {0} existing Streamline component(s)." : "Updated {0} existing Streamline component(s).", result.ComponentCount) };
    }

    private static string Describe(string root, IReadOnlyList<string> installed, bool pending) =>
        $"Installed Streamline components: {installed.Count}. Recovery pending: {pending}.\n"
        + string.Join('\n', installed.Select(path => Path.GetRelativePath(root, path)
            + (File.Exists(path + StreamlineComponentSet.BackupSuffix) ? " (original backup available)" : "")));
}
