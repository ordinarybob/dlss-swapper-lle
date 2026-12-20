using System.IO.Compression;
using System.Net;
using System.Text.Json;
using DLSS_Swapper.Data.Streamline;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineReleaseHistoryTests
{
    [Fact]
    public async Task ReleaseHistory_PaginationExactCacheAndOlderInventories()
    {
        object Release(string tag, bool draft = false) => new
        {
            tag_name = tag,
            draft,
            prerelease = false,
            assets = new[]
            {
                new
                {
                    name = $"streamline-sdk-{tag}.zip",
                    browser_download_url = $"https://github.com/NVIDIA-RTX/Streamline/releases/download/{tag}/streamline-sdk-{tag}.zip",
                },
            },
        };
        var calls = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            calls++;
            var page = request.RequestUri!.Query.Contains("page=2", StringComparison.Ordinal)
                ? new[] { Release("v2.14.1"), Release("v2.12.0"), Release("v9.0.0", true) }
                : new[] { Release("v2.7.32"), Release("v2.12.0") }.Concat(Enumerable.Repeat(Release("v8.0.0", true), 98)).ToArray();
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(page)) };
        }));
        var releases = await StreamlineSdkAcquisition.FetchReleasesAsync(http);
        Assert.Equal(2, calls);
        Assert.Equal(new[] { "v2.14.1", "v2.12.0", "v2.7.32" }, releases.Select(release => release.Tag));

        var root = Directory.CreateTempSubdirectory("lle-sdk-history-");
        try
        {
            var legacyNames = new[] { "sl.common.dll", "sl.interposer.dll", "sl.reflex.dll" };
            using var archive = new MemoryStream();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
            {
                foreach (var name in legacyNames)
                {
                    using var output = zip.CreateEntry("bin/x64/" + name).Open();
                    output.Write(StreamlineSafetyTests.DllBytes("historical"));
                }
            }

            var requests = new List<string>();
            Task Download(string url, Stream output, CancellationToken token)
            {
                requests.Add(url);
                return output.WriteAsync(archive.ToArray(), token).AsTask();
            }

            var selected = releases[^1];
            var cache = Path.Combine(root.FullName, "cache");
            var temp = Path.Combine(root.FullName, "temp");
            var package = await StreamlineSdkAcquisition.PrepareAsync(selected, cache, temp, Download);
            Assert.Equal("v2.7.32", package.Tag);
            Assert.Equal(selected.DownloadUrl, Assert.Single(requests));
            Assert.True(StreamlineSdkAcquisition.HasCompletePackage(package.DirectoryPath));
            Assert.False((await StreamlineSdkAcquisition.PrepareAsync(selected, cache, temp, Download)).WasDownloaded);
            Assert.Single(requests);
            var service = new StreamlineLibraryService(http, cache);
            Assert.Equal(package.DirectoryPath, service.FindCached(selected.Tag));
            Assert.Null(service.FindCached(releases[0].Tag));
            var game = Directory.CreateDirectory(Path.Combine(root.FullName, "game")).FullName;
            var common = Path.Combine(game, "sl.common.dll");
            var absent = Path.Combine(game, "sl.directsr.dll");
            StreamlineSafetyTests.WriteDll(common, "installed");
            StreamlineSafetyTests.WriteDll(absent, "untouched");
            var failed = StreamlineComponentSet.UpdateExisting(package.DirectoryPath, [common, absent]);
            Assert.False(failed.Success);
            Assert.Equal("installed", StreamlineSafetyTests.ReadLabel(common));
            Assert.Equal("untouched", StreamlineSafetyTests.ReadLabel(absent));
            var applied = StreamlineComponentSet.UpdateExisting(package.DirectoryPath, [common]);
            Assert.True(applied.Success);
            Assert.Equal("historical", StreamlineSafetyTests.ReadLabel(common));
            Assert.Equal("installed", StreamlineSafetyTests.ReadLabel(common + ".dlsss"));
            File.Delete(Path.Combine(package.DirectoryPath, "sl.reflex.dll"));
            Assert.False(StreamlineSdkAcquisition.HasCompletePackage(package.DirectoryPath));
        }
        finally
        {
            root.Delete(true);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }
}
