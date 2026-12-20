using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ConcurrentAcquisitionTests
{
    [Fact]
    public async Task ConcurrentAcquisitions_IsolateCancellationAndPermitRetry()
    {
        var root = Path.Combine(Path.GetTempPath(), "lle-concurrent-cache-" + Guid.NewGuid().ToString("N"));
        var payload = "concurrent fixture payload"u8.ToArray();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using var file = zip.CreateEntry("nvngx_dlss.dll").Open();
            file.Write(payload);
        }

        var archive = buffer.ToArray();
        var first = new DllCatalogEntry(DllType.Dlss, "1.0", 1, Convert.ToHexString(MD5.HashData(payload)),
            Convert.ToHexString(MD5.HashData(archive)), new Uri("https://example.invalid/first.zip"),
            payload.Length, archive.Length, true, false);
        var second = first with { Version = "2.0", VersionNumber = 2, DownloadUri = new Uri("https://example.invalid/second.zip") };
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancelFirst = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        using var handler = new PausedHandler(archive);
        using var http = new HttpClient(handler);
        using var cache = new DownloadCache(http, root);
        var a = cache.AcquireAsync(first, cancelFirst.Token);
        var b = cache.AcquireAsync(second, lifetime.Token);
        var pending = new List<Task<CacheAcquisition>> { a, b };
        try
        {
            await handler.BothStarted.Task.WaitAsync(lifetime.Token);
            using var cancelWaiter = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var waiting = cache.AcquireAsync(second, cancelWaiter.Token);
            var reuse = cache.AcquireAsync(second, lifetime.Token);
            pending.AddRange([waiting, reuse]);
            cancelWaiter.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(lifetime.Token));
            Assert.False(b.IsCompleted);
            var successor = cache.AcquireAsync(first, lifetime.Token);
            pending.Add(successor);
            cancelFirst.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
            Assert.False(b.IsCompleted);
            Assert.False(successor.IsCompleted);
            Assert.False(File.Exists(cache.GetCachedPath(first)));
            handler.Release.TrySetResult();
            var acquired = await b;
            Assert.False((await reuse).WasDownloaded);
            Assert.True(acquired.WasDownloaded);
            Assert.True(cache.IsCached(second));
            var retry = await successor;
            Assert.True(retry.WasDownloaded);
            Assert.Equal(payload, File.ReadAllBytes(retry.Path));
            Assert.False((await cache.AcquireAsync(second, lifetime.Token)).WasDownloaded);
            Assert.False((await cache.AcquireAsync(first, lifetime.Token)).WasDownloaded);
        }
        finally
        {
            lifetime.Cancel();
            handler.Release.TrySetResult();
            try
            {
                await Task.WhenAll(pending);
            }
            catch (OperationCanceledException)
            {
            }

            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private sealed class PausedHandler(byte[] archive) : HttpMessageHandler
    {
        private int _started;
        public TaskCompletionSource BothStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Interlocked.Increment(ref _started) == 2) BothStarted.TrySetResult();
            await Release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(archive) };
        }
    }
}
