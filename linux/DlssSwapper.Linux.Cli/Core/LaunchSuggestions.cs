using System.IO.Enumeration;
using DLSS_Swapper.Data.ManuallyAdded;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Cli.Core;

public static class LaunchSuggestions
{
    private const int MaximumNativeCandidates = 500;

    private static readonly HashSet<string> NonExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".so", ".dylib", ".pdb", ".sym", ".debug", ".lib", ".a", ".o", ".obj",
        ".pak", ".utoc", ".ucas", ".uasset", ".umap", ".bundle", ".assets", ".resS", ".resource",
        ".vpk", ".bsa", ".ba2", ".arc", ".cpk", ".rpf", ".forge", ".pck", ".wad", ".zip", ".7z", ".rar", ".tar", ".gz", ".xz",
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".bik", ".bk2", ".webm", ".usm",
        ".wav", ".ogg", ".flac", ".mp3", ".aac", ".wem", ".bnk", ".fsb",
        ".png", ".jpg", ".jpeg", ".dds", ".tga", ".bmp", ".webp", ".gif", ".tif", ".tiff", ".ico", ".svg",
        ".txt", ".json", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".conf", ".log", ".md", ".csv", ".html", ".css", ".js",
        ".ttf", ".otf", ".woff", ".woff2", ".hlsl", ".glsl", ".spv", ".cso", ".dxbc", ".dxil", ".nvngx", ".dlsss",
    };

    public static IReadOnlyList<ManualLaunchManifest.Candidate> Find(string root, string title, IEnumerable<string> patterns)
    {
        var scan = FastScanPatternIndex.EnumerateFastCandidates(root, patterns);
        var directories = scan.Files
            .Select(path => Path.GetDirectoryName(path)!)
            .Distinct(PathComparers.FileSystemPath)
            .ToArray();
        var windows = ManualLaunchManifest.FindCandidates(
            root,
            title,
            directories,
            static value => TitleNormalizer.Normalize(value));
        var native = FindNativeCandidates(root, directories, windows.Select(item => item.Path));
        if (native.Count == 0)
        {
            return windows;
        }

        var combined = windows.Concat(native)
            .DistinctBy(item => item.Path, PathComparers.FileSystemPath);
        return ManualLaunchManifest.RankCandidates(
            combined,
            title,
            preferredDirectories: directories,
            normalizeTitle: static value => TitleNormalizer.Normalize(value),
            root: Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
    }

    public static string? FindWine(string? searchPath)
    {
        foreach (var directory in (searchPath ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            var file = Path.Combine(directory, "wine");
            if (File.Exists(file) && IsNativeExecutable(file)) return file;
        }
        return null;
    }

    private static List<ManualLaunchManifest.Candidate> FindNativeCandidates(
        string root,
        IReadOnlyList<string> preferredDirectories,
        IEnumerable<string> existingPaths)
    {
        var seen = new HashSet<string>(existingPaths, PathComparers.FileSystemPath);
        var results = new List<ManualLaunchManifest.Candidate>();

        void TryAdd(string path)
        {
            if (results.Count >= MaximumNativeCandidates)
            {
                return;
            }

            if (NonExecutableExtensions.Contains(Path.GetExtension(path)))
            {
                return;
            }

            if (!seen.Add(path))
            {
                return;
            }

            if (ManualLaunchManifest.IsExcluded(path, root)
                || !ManualLaunchManifest.IsSuggestedExecutable(path)
                || !IsNativeExecutable(path))
            {
                return;
            }

            results.Add(new ManualLaunchManifest.Candidate(path, Path.GetRelativePath(root, path)));
        }

        foreach (var directory in preferredDirectories)
        {
            if (results.Count >= MaximumNativeCandidates)
            {
                break;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }))
                {
                    TryAdd(file);
                    if (results.Count >= MaximumNativeCandidates)
                    {
                        return results;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore unreadable preferred directories and continue scanning root.
            }
        }

        var enumerable = new FileSystemEnumerable<string>(
            root,
            (ref FileSystemEntry entry) => entry.ToFullPath(),
            new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 6,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory
                && !NonExecutableExtensions.Contains(Path.GetExtension(entry.FileName).ToString()),
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                !IsSupportOrBackupDirectory(entry.FileName.ToString()),
        };

        try
        {
            foreach (var file in enumerable)
            {
                TryAdd(file);
                if (results.Count >= MaximumNativeCandidates)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Return whatever valid candidates were discovered before the I/O failure.
        }

        return results;
    }

    private static bool IsSupportOrBackupDirectory(string name)
    {
        if (name.Contains("Artbook", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var trimmed = name.TrimStart('_').ToLowerInvariant();
        return trimmed is "redist" or "redistributables" or "prerequisites" or "installers"
            or "backup" or "backups" or "old" or ".backup";
    }

    private static bool IsNativeExecutable(string path)
    {
        try
        {
            if (File.ResolveLinkTarget(path, returnFinalTarget: false) is not null
                || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            if (!OperatingSystem.IsWindows()
                && (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            {
                return false;
            }

            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            var count = stream.Read(header);
            return count >= 2 && header[0] == '#' && header[1] == '!'
                || count == 4 && header.SequenceEqual(new byte[] { 0x7f, (byte)'E', (byte)'L', (byte)'F' });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
