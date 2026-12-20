using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlinePackageCacheTests
{
    [Fact]
    public void Cache_SelectsFinalizedNumericReleasesOnly()
    {
        foreach (var invalid in new[] { "v2.9.extracting-abc", "v2.9.previous-abc", "v2.9-rc1", "latest", "..", "v2.9+build", "v2.999999999999" })
        {
            Assert.False(StreamlinePackageCache.TryGetVersion(invalid, out _));
        }

        Assert.True(StreamlinePackageCache.TryGetVersion("v2.12", out var shortVersion));
        Assert.True(StreamlinePackageCache.TryGetVersion("2.12.0.0", out var longVersion));
        Assert.Equal(shortVersion, longVersion);

        var root = Path.Combine(Path.GetTempPath(), "dlss-streamline-cache-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Null(StreamlinePackageCache.FindNewest(root, _ => true));
            foreach (var tag in new[] { "v2.9", "v2.12", "v2.99", "v3.0.extracting-abc", "v4.0.previous-abc" })
            {
                Directory.CreateDirectory(Path.Combine(root, tag));
            }

            var newest = StreamlinePackageCache.FindNewest(root, path => Path.GetFileName(path) != "v2.99");
            Assert.Equal("v2.12", Path.GetFileName(newest));
            Assert.Null(StreamlinePackageCache.FindNewest(root, _ => false));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
