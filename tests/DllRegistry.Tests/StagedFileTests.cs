using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using DLSS_Swapper.Helpers;
using Xunit;

namespace DllRegistry.Tests;

public sealed class StagedFileTests
{
    [Fact]
    public void CopyVerified_PreservesTargetOnFailuresAndPublishesVerifiedContent()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("dll-staging-tests-");
        var root = temp.Path;
        var source = Path.Combine(root, "source.dll");
        var target = Path.Combine(root, "installed.dll");
        var backup = Path.Combine(root, "original.dll");
        File.WriteAllText(source, "replacement");
        File.WriteAllText(target, "installed");
        File.WriteAllText(backup, "first original");

        TestHelpers.MustFail(() => StagedFile.CopyVerified(source, target, new string('0', 32)));
        Assert.Equal("installed", File.ReadAllText(target));

        TestHelpers.MustFail(() => StagedFile.CopyVerified(source, backup, overwrite: false));
        Assert.Equal("first original", File.ReadAllText(backup));

        using (var staged = new StagedOutputFile(target))
        {
            staged.Stream.Write("unfinished"u8);
        }

        Assert.Equal("installed", File.ReadAllText(target));

        if (OperatingSystem.IsWindows())
        {
            using var locked = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            TestHelpers.MustFail(() => StagedFile.CopyVerified(source, target));
        }

        Assert.Equal("installed", File.ReadAllText(target));

        var hash = Convert.ToHexString(MD5.HashData(File.ReadAllBytes(source)));
        StagedFile.CopyVerified(source, target, hash);
        Assert.Equal("replacement", File.ReadAllText(target));

        var freshBackup = Path.Combine(root, "fresh.dll");
        StagedFile.CopyVerified(source, freshBackup, overwrite: false);
        Assert.Equal("replacement", File.ReadAllText(freshBackup));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public void StagedOutputFile_SerializationFailuresPreserveExistingOutputsAndCleanTempFiles()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("dll-staging-ser-tests-");
        var root = temp.Path;
        var destination = Path.Combine(root, "translation.json");
        File.WriteAllText(destination, "previous translation");

        var jsonError = Assert.Throws<InvalidOperationException>(() =>
        {
            using var staged = new StagedOutputFile(destination);
            JsonSerializer.Serialize(staged.Stream, new FailingTranslation());
            staged.Commit();
        });
        Assert.Equal("fixture serialization failure", jsonError.Message);
        Assert.Equal("previous translation", File.ReadAllText(destination));

        destination = Path.Combine(root, "translation.zip");
        File.WriteAllText(destination, "previous archive");

        Assert.Throws<ArgumentException>(() =>
        {
            using var staged = new StagedOutputFile(destination);
            using (var archive = new ZipArchive(staged.Stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = archive.CreateEntry("Resources.resw").Open();
                var document = new XDocument(new XElement("root", "invalid\u0001translation"));
                document.Save(entry);
            }

            staged.Commit();
        });
        Assert.Equal("previous archive", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public void StagedOutputFile_RejectsSymlinkDestination()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("dll-staging-symlink-tests-");
        var root = temp.Path;
        var realTarget = Path.Combine(root, "real.dll");
        var linkPath = Path.Combine(root, "link.dll");
        File.WriteAllText(realTarget, "original");
        if (!SymlinkTestHelper.TryCreateFileSymlink(linkPath, realTarget))
        {
            return;
        }

        Assert.Throws<IOException>(() => new StagedOutputFile(linkPath));
        Assert.Equal("original", File.ReadAllText(realTarget));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public void StagedOutputFile_Dispose_DoesNotMaskOriginalExceptionWhenTempFileIsMissing()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("dll-staging-dispose-tests-");
        var root = temp.Path;
        var destination = Path.Combine(root, "output.dll");
        var original = new InvalidOperationException("original write failure");

        var caught = Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using var staged = new StagedOutputFile(destination);
            var tempPath = staged.Stream.Name;
            staged.Stream.Dispose();
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            throw original;
        }));

        Assert.Same(original, caught);
        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    sealed class FailingTranslation
    {
        public string First => new('x', 32768);
        public string Second => throw new InvalidOperationException("fixture serialization failure");
    }
}
