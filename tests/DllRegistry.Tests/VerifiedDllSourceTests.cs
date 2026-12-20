using System.Security.Cryptography;
using DLSS_Swapper.Helpers;
using Xunit;

namespace DllRegistry.Tests;

public sealed class VerifiedDllSourceTests
{
    [Fact]
    public void VerifiedDllSource_ReusesSingleSignatureCheckAndReleasesHandles()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("lle-batch-source-");
        var root = temp.Path;
        var source = Path.Combine(root, "source.dll");
        var bytes = RandomNumberGenerator.GetBytes(200_003);
        File.WriteAllBytes(source, bytes);
        var md5 = Convert.ToHexString(MD5.HashData(bytes));
        var checks = 0;

        var validated = new VerifiedDllSource(source, md5, true, _ => { checks++; return true; });
        using (validated)
        {
            for (var index = 0; index < 20; index++)
            {
                Assert.True(validated.Matches(source, md5, true));
                var target = Path.Combine(root, $"target{index}.dll");
                StagedFile.CopyVerified(source, target, md5);
                Assert.Equal(bytes, File.ReadAllBytes(target));
            }

            Assert.Equal(1, checks);
            Assert.False(validated.Matches(source, new string('0', 32), true));
            Assert.False(validated.Matches(Path.Combine(root, "other.dll"), md5, true));

            if (OperatingSystem.IsWindows())
            {
                TestHelpers.MustFail(() => File.WriteAllBytes(source, [1]));
                TestHelpers.MustFail(() => File.Move(source, source + ".moved"));
            }
        }

        Assert.False(validated.Matches(source, md5, true));
        TestHelpers.MustFail(() => { using var invalid = new VerifiedDllSource(source, new string('0', 32), true, _ => true); });
        TestHelpers.MustFail(() => { using var invalid = new VerifiedDllSource(source, md5, true, _ => false); });
        TestHelpers.MustFail(() => { using var invalid = new VerifiedDllSource(source, md5, true, _ => throw new IOException("Signature failure")); });

        using (var untrusted = new VerifiedDllSource(source, md5, false, _ => throw new Exception("Unexpected verification")))
        {
            Assert.True(untrusted.Matches(source, md5, false));
            Assert.False(untrusted.Matches(source, md5, true));
        }

        File.WriteAllBytes(source, [1, 2, 3]);
        Assert.Empty(Directory.EnumerateFiles(root, "*.tmp"));
    }

    [Fact]
    public void VerifiedDllSource_RejectsSymlinkedSource()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("lle-batch-source-symlink-");
        var root = temp.Path;
        var realSource = Path.Combine(root, "real.dll");
        var linkSource = Path.Combine(root, "link.dll");
        var bytes = new byte[] { 1, 2, 3, 4 };
        File.WriteAllBytes(realSource, bytes);
        if (!SymlinkTestHelper.TryCreateFileSymlink(linkSource, realSource))
        {
            return;
        }

        var md5 = Convert.ToHexString(MD5.HashData(bytes));
        Assert.Throws<IOException>(() =>
        {
            using var invalid = new VerifiedDllSource(linkSource, md5, false, _ => true);
        });
    }
}
