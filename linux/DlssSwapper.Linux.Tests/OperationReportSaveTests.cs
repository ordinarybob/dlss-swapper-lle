using System.Text;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class OperationReportSaveTests
{
    [Fact]
    public async Task SaveLocalAsync_PreservesDestinationOnFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), "report-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "report.txt");
            var text = "Game — 日本語\nUpdated: 1\n";
            await OperationReport.SaveLocalAsync(path, text);
            Assert.Equal(text, File.ReadAllText(path));
            Assert.Equal(new UTF8Encoding(false).GetBytes(text), File.ReadAllBytes(path));
            await OperationReport.SaveLocalAsync(path, "replacement");
            Assert.Equal("replacement", File.ReadAllText(path));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OperationReport.SaveLocalAsync(path, "cancelled", cancellation.Token));
            Assert.Equal("replacement", File.ReadAllText(path));
            if (OperatingSystem.IsWindows())
            {
                using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var lockedError = await Record.ExceptionAsync(() => OperationReport.SaveLocalAsync(path, "blocked replacement"));
                    Assert.True(lockedError is IOException or UnauthorizedAccessException);
                }

                Assert.Equal("replacement", File.ReadAllText(path));
            }

            var directory = Path.Combine(root, "directory.txt");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "sentinel"), "keep");
            var directoryError = await Record.ExceptionAsync(() => OperationReport.SaveLocalAsync(directory, "invalid target"));
            Assert.True(directoryError is IOException or UnauthorizedAccessException);
            Assert.Equal("keep", File.ReadAllText(Path.Combine(directory, "sentinel")));
            Assert.Single(Directory.GetFiles(root));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
