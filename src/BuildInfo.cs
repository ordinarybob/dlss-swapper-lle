
using System;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace DLSS_Swapper;

internal static class BuildInfo
{
    public static string GitBranch { get; } = GetMetadata("LleGitBranch");
    public static string GitCommit { get; } = GetMetadata("LleGitCommit");
    public static string GitTag { get; } = GetMetadata("LleGitTag");
    public static long BuildTimestamp { get; } = long.TryParse(
        GetMetadata("LleBuildTimestamp"),
        NumberStyles.Integer,
        CultureInfo.InvariantCulture,
        out var timestamp) && timestamp > 0 && timestamp <= 253402300799L
            ? timestamp
            : 0;


    public static string GitCommitShort
    {
        get
        {
            if (string.IsNullOrWhiteSpace(GitCommit) || GitCommit.Length < 7)
            {
                return "Not embedded";
            }

            return GitCommit.Substring(0, 7);
        }
    }
    public static DateTime? BuildDateTime => BuildTimestamp > 0
        ? DateTimeOffset.FromUnixTimeSeconds(BuildTimestamp).LocalDateTime
        : null;
    public static string BuildDateTimeFormattedString => BuildDateTime?.ToString("g", CultureInfo.CurrentCulture) ?? "Not embedded";
    public static bool IsFromTagBuild => string.IsNullOrWhiteSpace(GitTag) == false;

    private static string GetMetadata(string key) =>
        typeof(BuildInfo).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))
            ?.Value?.Trim() ?? string.Empty;
}
