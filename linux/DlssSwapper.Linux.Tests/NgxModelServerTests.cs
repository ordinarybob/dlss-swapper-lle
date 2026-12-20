using System.Net;
using System.Xml;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class NgxModelServerTests
{
    [Fact]
    public async Task ListAsync_FiltersVersionsPaginationCancellationAndFailures()
    {
        const string prefix = "d6e9b45e-d4f6-4a84-a460-bf61decae3e8/";
        var calls = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            calls++;
            if (calls == 2)
            {
                Assert.Equal("?marker=next", request.RequestUri!.Query);
            }

            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(calls == 1
                    ? $"<ListBucketResult xmlns='http://s3.amazonaws.com/doc/2006-03-01/'><IsTruncated>true</IsTruncated><NextMarker>next</NextMarker><Contents><Key>{prefix}dlss/versions/66051/files/160_E658700.bin</Key><Size>42</Size></Contents><Contents><Key>unrelated.bin</Key><Size>42</Size></Contents></ListBucketResult>"
                    : $"<ListBucketResult><IsTruncated>false</IsTruncated><Contents><Key>{prefix}dlssd/versions/131844/files/160_E658700.bin</Key><Size>84</Size></Contents></ListBucketResult>"),
            };
        }));
        var models = await NgxModelServer.ListAsync(http, default);
        Assert.Equal(2, calls);
        Assert.Equal(2, models.Count);
        Assert.Equal("1.2.3", models[0].Version);
        Assert.Contains(models, model => model.Type == DllType.DlssRayReconstruction && model.Version == "2.3.4");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NgxModelServer.ListAsync(http, cancelled.Token));
        using var invalid = new HttpClient(new Handler(_ => new(HttpStatusCode.OK)
            { Content = new StringContent("<!DOCTYPE x [<!ENTITY x 'bad'>]><ListBucketResult>&x;</ListBucketResult>") }));
        await Assert.ThrowsAsync<XmlException>(() => NgxModelServer.ListAsync(invalid, default));
        using var failure = new HttpClient(new Handler(_ => new(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsAsync<HttpRequestException>(() => NgxModelServer.ListAsync(failure, default));
        using var malformed = new HttpClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("<wrong />") }));
        var language = new Translations("en-US");
        ((Dictionary<string, string>)language.Values)["Linux_NgxInvalidList"] = "INVALID MODEL LIST";
        var error = await Assert.ThrowsAsync<IOException>(() => NgxModelServer.ListAsync(malformed, default, language));
        Assert.Equal("INVALID MODEL LIST", error.Message);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }
}
