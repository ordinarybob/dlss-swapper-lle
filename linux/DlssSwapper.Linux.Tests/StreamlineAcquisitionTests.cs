using System.IO.Compression;
using System.Net;
using System.Text.Json;
using DLSS_Swapper.Data.Streamline;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineAcquisitionTests
{
    [Fact]
    public async Task SharedMetadataAndCachedAcquisition_WorksAndHonorsCancellation()
    {
        var root = Path.Combine(Path.GetTempPath(), "lle-sdk-fixture-" + Guid.NewGuid().ToString("N"));
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in StreamlineComponentSet.FileNames)
            {
                using var output = zip.CreateEntry("bin/x64/" + name).Open();
                output.Write(StreamlineSafetyTests.DllBytes(name));
            }
        }

        var zipBytes = archive.ToArray();
        var metadata = JsonSerializer.Serialize(new
        {
            tag_name = "v2.12.0",
            assets = new[]
            {
                new
                {
                    name = "streamline-sdk-v2.12.0.zip",
                    browser_download_url = "https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.12.0/streamline-sdk-v2.12.0.zip",
                },
            },
        });
        using var handler = new Handler(metadata, zipBytes);
        using var http = new HttpClient(handler);
        var service = new StreamlineLibraryService(http, root);
        try
        {
            var latest = await service.FetchLatestAsync(CancellationToken.None);
            Assert.Equal("v2.12.0", latest.Tag);
            Assert.Equal(0, handler.ArchiveRequests);
            Assert.False(Directory.Exists(root));
            var progress = new List<(long Received, long? Total)>();
            var first = await service.PrepareLatestAsync(CancellationToken.None, (received, total) => progress.Add((received, total)));
            Assert.True(first.WasDownloaded);
            Assert.Equal(1, handler.ArchiveRequests);
            Assert.True(progress.Count >= 2 && progress[0].Received == 0
                && progress[^1].Received == zipBytes.Length
                && progress.All(item => item.Total == zipBytes.Length), "SDK transfer progress differs from archive bytes.");
            StreamlineComponentSet.ValidatePackage(first.DirectoryPath);
            progress.Clear();
            var second = await service.PrepareLatestAsync(CancellationToken.None, (received, total) => progress.Add((received, total)));
            Assert.False(second.WasDownloaded);
            Assert.Equal(1, handler.ArchiveRequests);
            Assert.Empty(progress);
            Assert.Equal(first.DirectoryPath, service.FindNewestCached());
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "temporary")));
            var summary = LibraryDownloadWorkflow.Describe([], [$"Streamline SDK {first.Tag}"]);
            Assert.Contains(first.Tag, summary, StringComparison.Ordinal);
            Assert.DoesNotContain("No new files", summary, StringComparison.Ordinal);
            using var invalid = JsonDocument.Parse(metadata.Replace("v2.12.0", "../escape", StringComparison.Ordinal));
            Assert.Throws<InvalidDataException>(() => StreamlineSdkAcquisition.ParseRelease(invalid.RootElement));

            using var unknownHandler = new Handler(metadata, zipBytes, unknownLength: true);
            using var unknownHttp = new HttpClient(unknownHandler);
            var unknownService = new StreamlineLibraryService(unknownHttp, Path.Combine(root, "unknown-length"));
            using var cancel = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                unknownService.PrepareLatestAsync(cancel.Token, (received, total) =>
                {
                    Assert.Null(total);
                    if (received > 0)
                    {
                        cancel.Cancel();
                    }
                }));
            Assert.Null(unknownService.FindNewestCached());
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(unknownService.CacheRoot, "temporary")));
            progress.Clear();
            var retry = await unknownService.PrepareLatestAsync(CancellationToken.None, (received, total) => progress.Add((received, total)));
            Assert.True(retry.WasDownloaded);
            Assert.Equal(2, unknownHandler.ArchiveRequests);
            Assert.Equal(0, progress[0].Received);
            Assert.Equal(zipBytes.Length, progress[^1].Received);
            Assert.All(progress, item => Assert.Null(item.Total));
            StreamlineComponentSet.ValidatePackage(retry.DirectoryPath);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void ReleaseSelection_SelectsX64AndRejectsDisallowedUrls()
    {
        const string tag = "v2.14.1";
        const string x64 = "streamline-sdk-v2.14.1.zip";
        const string arm = "streamline-sdk-v2.14.1-aarch64.zip";
        const string armEc = "streamline-sdk-v2.14.1-arm64ec.zip";
        StreamlineSdkRelease Parse(string releaseTag, params string[] names)
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                tag_name = releaseTag,
                assets = names.Select(name => new
                {
                    name,
                    browser_download_url = $"https://github.com/NVIDIA-RTX/Streamline/releases/download/{releaseTag}/{name}",
                }),
            }));
            return StreamlineSdkAcquisition.ParseRelease(document.RootElement);
        }

        foreach (var names in new[] { new[] { arm, armEc, x64 }, new[] { x64, armEc, arm }, new[] { x64 } })
        {
            var selected = Parse(tag, names);
            Assert.Equal(tag, selected.Tag);
            Assert.EndsWith("/" + x64, selected.DownloadUrl, StringComparison.Ordinal);
        }

        Assert.Equal("v2.12.0", Parse("v2.12.0", "streamline-sdk-v2.12.0.zip").Tag);
        foreach (var names in new[]
                 {
                     new[] { arm, armEc },
                     new[] { "streamline-sdk-v2.12.0.zip" },
                     new[] { "streamline-sdk-v2.14.1-debug.zip", "source.zip" },
                     Array.Empty<string>(),
                     new[] { x64, x64 },
                 })
        {
            var ex = Assert.Throws<InvalidDataException>(() => Parse(tag, names));
            Assert.Contains(x64, ex.Message, StringComparison.Ordinal);
        }

        // GitHub usercontent CDN host is allowed.
        using (var cdnDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
               {
                   tag_name = tag,
                   assets = new[]
                   {
                       new
                       {
                           name = x64,
                           browser_download_url = "https://objects.githubusercontent.com/github-production-release-asset-123/streamline-sdk-v2.14.1.zip",
                       },
                   },
               })))
        {
            Assert.Equal(tag, StreamlineSdkAcquisition.ParseRelease(cdnDoc.RootElement).Tag);
        }

        foreach (var url in new[]
                 {
                     "http://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.1/streamline-sdk-v2.14.1.zip",
                     "https://evil.example/sdk.zip",
                     "https://github.com.evil.example/NVIDIA-RTX/Streamline/releases/download/v2.14.1/sdk.zip",
                     "https://user@github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.1/sdk.zip",
                     "not-a-url",
                 })
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                tag_name = tag,
                assets = new[] { new { name = x64, browser_download_url = url } },
            }));
            Assert.Throws<InvalidDataException>(() => StreamlineSdkAcquisition.ParseRelease(document.RootElement));
        }
    }

    private sealed class UnknownLengthContent(byte[] bytes) : ByteArrayContent(bytes)
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class Handler(string metadata, byte[] archive, bool unknownLength = false) : HttpMessageHandler
    {
        internal int ArchiveRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            HttpContent content;
            if (request.RequestUri!.AbsoluteUri == StreamlineSdkAcquisition.LatestReleaseApi)
            {
                content = new StringContent(metadata);
            }
            else
            {
                ArchiveRequests++;
                content = unknownLength ? new UnknownLengthContent(archive) : new ByteArrayContent(archive);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content });
        }
    }
}
