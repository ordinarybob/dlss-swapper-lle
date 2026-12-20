using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class FastScanPatternGraphTests
{
    [Fact]
    public void GetOrCreateCached_ReusesSameGraphInstanceForIdenticalPatterns()
    {
        var patterns = new[] { "CustomCacheA/Sub/Bin", "CustomCacheB/Extra/Bin" };
        var first = FastScanPatternGraph.GetOrCreateCached(
            patterns,
            separator: Path.DirectorySeparatorChar,
            lowerCase: false,
            ignoreCase: true);
        var second = FastScanPatternGraph.GetOrCreateCached(
            ["CustomCacheA/Sub/Bin", "CustomCacheB/Extra/Bin"],
            separator: Path.DirectorySeparatorChar,
            lowerCase: false,
            ignoreCase: true);

        Assert.Same(first, second);
        Assert.Equal(2, first.NormalizedCustomPatterns.Count);
        Assert.Equal(first.NormalizedCustomPatterns, second.NormalizedCustomPatterns);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("bin/../secret")]
    [InlineData("a/./b")]
    [InlineData("C:/Games")]
    [InlineData("stream:name")]
    public void TryNormalizePattern_RejectsDotTraversalAndColons(string pattern)
    {
        Assert.False(FastScanPatternGraph.TryNormalizePattern(pattern, out var normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void EnumerateCandidateFiles_SkipsFileLevelSymlinks()
    {
        var root = Directory.CreateTempSubdirectory("lle-graph-symlink-file-").FullName;
        var outside = Directory.CreateTempSubdirectory("lle-graph-symlink-outside-").FullName;
        try
        {
            var realDll = Path.Combine(outside, "nvngx_dlss.dll");
            File.WriteAllText(realDll, "outside");
            var realLocal = Path.Combine(root, "libxess.dll");
            File.WriteAllText(realLocal, "local");

            var linkDll = Path.Combine(root, "nvngx_dlss.dll");
            if (!SymlinkTestHelper.TryCreateFileSymlink(linkDll, realDll))
            {
                return;
            }

            var graph = FastScanPatternGraph.CreateGraph(includeBuiltInPatterns: true);
            var warnings = new List<string>();
            var found = graph.EnumerateCandidateFiles<string>(
                root,
                (string fullPath, out string result) =>
                {
                    result = fullPath;
                    return true;
                },
                onWarning: warnings.Add)
                .ToArray();

            Assert.Single(found);
            Assert.Equal(realLocal, found[0]);
            Assert.Contains(warnings, warning => warning.Contains("symbolic link", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void EnumerateCandidateDirectories_SkipsDirectorySymlinks()
    {
        var root = Directory.CreateTempSubdirectory("lle-graph-symlink-dir-").FullName;
        var outside = Directory.CreateTempSubdirectory("lle-graph-symlink-dir-outside-").FullName;
        try
        {
            var linkedBin = Path.Combine(root, "Bin");
            if (!SymlinkTestHelper.TryCreateDirectorySymlink(linkedBin, outside))
            {
                return;
            }

            var graph = FastScanPatternGraph.CreateGraph(
                customPatterns: ["Bin"],
                includeBuiltInPatterns: false);
            var warnings = new List<string>();
            var dirs = graph.EnumerateCandidateDirectories(root, onWarning: warnings.Add).ToArray();

            Assert.Empty(dirs);
            Assert.Contains(warnings, warning => warning.Contains("symbolic link", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }
}
