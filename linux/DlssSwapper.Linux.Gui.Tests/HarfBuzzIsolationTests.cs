using DlssSwapper.Linux.Gui;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

public sealed class HarfBuzzIsolationTests
{
    [Fact]
    public void PreloadIsolatedHarfBuzz_HandlesMissingDirectoryAndIsIdempotent()
    {
        var emptyDir = Directory.CreateTempSubdirectory("lle-hb-empty-").FullName;
        try
        {
            Assert.Equal(IntPtr.Zero, Program.PreloadIsolatedHarfBuzz(emptyDir));
            Assert.Equal(IntPtr.Zero, Program.PreloadIsolatedHarfBuzz(""));

            var first = Program.PreloadIsolatedHarfBuzz();
            var second = Program.PreloadIsolatedHarfBuzz();
            Assert.Equal(first, second);
            if (OperatingSystem.IsLinux())
            {
                Assert.NotEqual(IntPtr.Zero, first);
            }
        }
        finally
        {
            Directory.Delete(emptyDir, recursive: true);
        }
    }
}
