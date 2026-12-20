using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using DLSS_Swapper;
using DLSS_Swapper.Helpers;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class DownloaderHeaderTests
{
    [Fact]
    public async Task DownloadFileToStreamAsync_IsolatesUserAgentAndPreservesDefaults()
    {
        var previousClient = App.CurrentApp.HttpClient;
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        try
        {
            App.CurrentApp.HttpClient = client;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Swapper/1.0 (normal) Library/2.0");
            var defaults = client.DefaultRequestHeaders.UserAgent.ToString();

            async Task DownloadAsync(string? userAgent)
            {
                using var output = new MemoryStream();
                (long Bytes, long Total, double Percent) final = default;
                await new FileDownloader("https://example.invalid/file", 0)
                    .DownloadFileToStreamAsync(
                        output,
                        userAgent: userAgent,
                        progressCallback: (bytes, total, percent) => final = (bytes, total, percent));
                Assert.Equal(3, output.Length);
                Assert.Equal((3L, 3L, 100.0), final);
            }

            await Task.WhenAll(DownloadAsync("Custom/3.0 (test)"), DownloadAsync(null), DownloadAsync(""));
            Assert.Contains("Custom/3.0 (test)", handler.Headers);
            Assert.Contains(defaults, handler.Headers);
            Assert.Contains(string.Empty, handler.Headers);
            Assert.Equal(defaults, client.DefaultRequestHeaders.UserAgent.ToString());

            await Assert.ThrowsAsync<FormatException>(() => DownloadAsync("invalid\r\nheader"));
            Assert.Equal(defaults, client.DefaultRequestHeaders.UserAgent.ToString());
        }
        finally
        {
            App.CurrentApp.HttpClient = previousClient;
        }
    }

    [Fact]
    public async Task DownloadFileToStreamAsync_RejectsNonHttpsAndOversizedPayloads()
    {
        var previousClient = App.CurrentApp.HttpClient;
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        try
        {
            App.CurrentApp.HttpClient = client;
            using var output1 = new MemoryStream();
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new FileDownloader("http://example.invalid/file", 0).DownloadFileToStreamAsync(output1));

            using var output2 = new MemoryStream();
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new FileDownloader("https://example.invalid/file", 0).DownloadFileToStreamAsync(output2, maxBytes: 2));
        }
        finally
        {
            App.CurrentApp.HttpClient = previousClient;
        }
    }

    sealed class RecordingHandler : HttpMessageHandler
    {
        public ConcurrentBag<string> Headers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Headers.Add(request.Headers.UserAgent.ToString());
            await Task.Yield();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3]),
                RequestMessage = request,
            };
        }
    }
}
