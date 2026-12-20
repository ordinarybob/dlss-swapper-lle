using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class DllFileReplacementTests
{
    [Fact]
    public async Task CopyAsync_PreservesDestinationOnFailureAndPublishesCleanReplacement()
    {
        var root = Path.Combine(Path.GetTempPath(), "lle-replacement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source.dll");
            var target = Path.Combine(root, "target.dll");
            File.WriteAllBytes(source, [4, 5, 6]);
            File.WriteAllBytes(target, [1, 2, 3]);
            var hash = DllScanner.ComputeMd5(source);
            foreach (var failure in new[] { "hash", "validate", "cancel" })
            {
                using var cancellation = new CancellationTokenSource();
                var validations = 0;
                if (failure == "cancel")
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                        DllFileReplacement.CopyAsync(source, target, hash, true, () =>
                        {
                            if (++validations != 2) return;
                            cancellation.Cancel();
                            cancellation.Token.ThrowIfCancellationRequested();
                        }, cancellation.Token));
                }
                else
                {
                    await Assert.ThrowsAsync<IOException>(() =>
                        DllFileReplacement.CopyAsync(source, target, failure == "hash" ? new string('a', 32) : hash, true, () =>
                        {
                            if (++validations != 2) return;
                            if (failure == "validate") throw new IOException("Injected publication validation failure");
                        }, cancellation.Token));
                }

                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
                Assert.Empty(Directory.EnumerateFiles(root, "*.incoming-*"));
            }

            await DllFileReplacement.CopyAsync(source, target, hash, true, () => { }, CancellationToken.None);
            Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(target));
            await Assert.ThrowsAsync<IOException>(() =>
                DllFileReplacement.CopyAsync(source, target, hash, false, () => { }, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
