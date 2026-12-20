using System.IO.Compression;
using DLSS_Swapper.Helpers;
using Xunit;

namespace DllRegistry.Tests;

public sealed class DllArchiveExportTests
{
    [Fact]
    public void Write_PreservesExistingOutputOnFailures_AndProducesVerifiedZipOnSuccess()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("dll-export-tests-");
        var root = temp.Path;
        var source = Path.Combine(root, "sample.dll");
        var output = Path.Combine(root, "export.zip");
        File.WriteAllText(source, "DLL fixture");
        File.WriteAllText(output, "previous export");
        var files = new[] { (source, "DLSS/version/sample.dll") };

        void MustFail(Action action)
        {
            TestHelpers.MustFail(action, allowCanceled: true);
            Assert.Equal("previous export", File.ReadAllText(output));
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }

        MustFail(() => DllArchiveExport.Write(
            output,
            [(source, "first.dll"), (Path.Combine(root, "missing.dll"), "second.dll")]));
        MustFail(() => DllArchiveExport.Write(output, files, cancellationToken: new CancellationToken(true)));

        using (var cancel = new CancellationTokenSource())
        {
            MustFail(() => DllArchiveExport.Write(
                output,
                files,
                new InlineProgress(() => cancel.Cancel()),
                cancel.Token));
        }

        if (OperatingSystem.IsWindows())
        {
            using var locked = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read);
            MustFail(() => DllArchiveExport.Write(output, files));
        }

        DllArchiveExport.Write(output, files);
        using (var archive = ZipFile.OpenRead(output))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.Equal(files[0].Item2, entry.FullName);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("DLL fixture", reader.ReadToEnd());
        }

        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    sealed class InlineProgress(Action action) : IProgress<int>
    {
        public void Report(int value) => action();
    }
}
