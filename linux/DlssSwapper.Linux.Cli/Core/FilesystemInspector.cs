namespace DlssSwapper.Linux.Cli.Core;

public sealed record LibraryFilesystemInfo(
    string Path,
    string MountPoint,
    string Type,
    string? Warning)
{
    public bool IsBtrfs => Type.Equals("btrfs", StringComparison.OrdinalIgnoreCase);

    public bool IsExt4 => Type.Equals("ext4", StringComparison.OrdinalIgnoreCase);
}

public static class FilesystemInspector
{
    public static IReadOnlyList<LibraryFilesystemInfo> InspectPaths(
        IEnumerable<string> paths,
        string? mountInfoText = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var requested = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(PathComparers.FileSystemPath)
            .ToArray();
        if (requested.Length == 0)
        {
            return [];
        }

        if (mountInfoText is null && !OperatingSystem.IsLinux())
        {
            return requested.Select(InspectDrive).ToArray();
        }

        mountInfoText ??= File.ReadAllText("/proc/self/mountinfo");
        var mounts = ParseMountInfo(mountInfoText);
        return requested.Select(path => InspectLinuxPath(path, mounts)).ToArray();
    }

    private static LibraryFilesystemInfo InspectDrive(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath) ?? fullPath;
        var format = "unknown";
        try
        {
            format = new DriveInfo(root).DriveFormat;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            // Reporting must never prevent library discovery.
        }

        return new LibraryFilesystemInfo(fullPath, root, format, null);
    }

    private static LibraryFilesystemInfo InspectLinuxPath(
        string path,
        IReadOnlyList<MountEntry> mounts)
    {
        var normalized = NormalizeLinuxPath(path);
        var resolved = ResolveFinalLinuxPath(normalized);
        MountEntry? mount = null;
        foreach (var item in mounts)
        {
            if (!IsWithinMount(resolved, item.MountPoint))
            {
                continue;
            }

            // Use >= so the last matching entry at the longest mount point wins for stacked mounts
            // (for example autofs -> ntfs3/fuseblk or rootfs -> overlay).
            if (mount is null || item.MountPoint.Length >= mount.MountPoint.Length)
            {
                mount = item;
            }
        }

        if (mount is null)
        {
            return new LibraryFilesystemInfo(
                normalized,
                "unknown",
                "unknown",
                "Filesystem type could not be determined.");
        }

        var type = mount.Type;
        var warning = IsNtfsOrFuse(type)
            ? $"{normalized} is on {type} at {mount.MountPoint}. NTFS/FUSE game libraries can have lower metadata performance and weaker Linux permission semantics than ext4 or Btrfs."
            : null;
        return new LibraryFilesystemInfo(normalized, mount.MountPoint, type, warning);
    }

    private static string ResolveFinalLinuxPath(string normalizedPath)
    {
        if (!OperatingSystem.IsLinux())
        {
            return normalizedPath;
        }

        try
        {
            var segments = new Queue<string>(normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries));
            var current = "/";
            var hops = 0;
            while (segments.Count > 0 && hops < 40)
            {
                var segment = segments.Dequeue();
                if (segment == ".")
                {
                    continue;
                }

                if (segment == "..")
                {
                    var slash = current.LastIndexOf('/');
                    current = slash <= 0 ? "/" : current[..slash];
                    continue;
                }

                var next = current == "/" ? "/" + segment : current + "/" + segment;
                FileSystemInfo? target = null;
                try
                {
                    target = Directory.Exists(next)
                        ? Directory.ResolveLinkTarget(next, returnFinalTarget: false)
                        : File.ResolveLinkTarget(next, returnFinalTarget: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // Synthetic mountinfo fixtures or inaccessible paths fall back to the literal path.
                }

                if (target is not null)
                {
                    hops++;
                    var linkTarget = target.FullName.Replace('\\', '/');
                    if (!linkTarget.StartsWith('/'))
                    {
                        linkTarget = NormalizeLinuxPath(Path.Combine(current, linkTarget));
                    }

                    var remaining = segments.ToArray();
                    segments.Clear();
                    foreach (var part in linkTarget.Split('/', StringSplitOptions.RemoveEmptyEntries))
                    {
                        segments.Enqueue(part);
                    }

                    foreach (var part in remaining)
                    {
                        segments.Enqueue(part);
                    }

                    current = "/";
                    continue;
                }

                current = next;
            }

            return current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return normalizedPath;
        }
    }

    private static List<MountEntry> ParseMountInfo(string text)
    {
        var mounts = new List<MountEntry>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var separator = Array.IndexOf(fields, "-");
            if (separator < 6 || separator + 1 >= fields.Length)
            {
                continue;
            }

            mounts.Add(new MountEntry(
                NormalizeLinuxPath(DecodeMountField(fields[4])),
                fields[separator + 1]));
        }

        return mounts;
    }

    private static string DecodeMountField(string value)
    {
        return value
            .Replace("\\040", " ", StringComparison.Ordinal)
            .Replace("\\011", "\t", StringComparison.Ordinal)
            .Replace("\\012", "\n", StringComparison.Ordinal)
            .Replace("\\134", "\\", StringComparison.Ordinal);
    }

    private static string NormalizeLinuxPath(string path)
    {
        var normalized = path.Trim().Replace('\\', '/');
        if (!normalized.StartsWith('/'))
        {
            normalized = Path.GetFullPath(normalized).Replace('\\', '/');
        }

        return normalized.Length == 1 ? normalized : normalized.TrimEnd('/');
    }

    private static bool IsWithinMount(string path, string mountPoint) =>
        mountPoint == "/"
            ? path.StartsWith('/')
            : path.Equals(mountPoint, StringComparison.Ordinal)
                || path.StartsWith(mountPoint + "/", StringComparison.Ordinal);

    private static bool IsNtfsOrFuse(string type) =>
        type.Contains("ntfs", StringComparison.OrdinalIgnoreCase)
        || type.StartsWith("fuse", StringComparison.OrdinalIgnoreCase);

    private sealed record MountEntry(string MountPoint, string Type);
}
