using System.Net;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class NetworkTestsTests
{
    [Fact]
    public async Task NetworkTests_MappingOutcomesIsolatedUserAgentAndCancellation()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new Handler(request =>
        {
            requests.Add(request.Headers.UserAgent.ToString());
            return new(HttpStatusCode.OK) { Content = new StringContent("fixture") };
        }));
        http.DefaultRequestHeaders.UserAgent.ParseAdd("unchanged/1.0");
        Assert.Equal(11, NetworkTests.All.Count);
        Assert.Equal(Enumerable.Range(1, 11), NetworkTests.All.Select(test => test.Number));
        foreach (var test in NetworkTests.All.Where(test => test.Number is not (4 or 9)))
        {
            var lines = new List<string>();
            await NetworkTests.RunAsync(test, http, "fixture/2.0", lines.Add, default);
            Assert.Contains("Passed", lines);
            Assert.Contains("Received 7 bytes", lines);
        }

        Assert.Equal(9, requests.Count);
        Assert.Equal(1, requests.Count(agent => agent == "fixture/2.0"));
        Assert.Equal("unchanged/1.0", http.DefaultRequestHeaders.UserAgent.ToString());
        using var failure = new HttpClient(new Handler(_ => new(HttpStatusCode.BadGateway)));
        var errors = new List<string>();
        await NetworkTests.RunAsync(NetworkTests.All[0], failure, "", errors.Add, default);
        Assert.DoesNotContain("Passed", errors);
        Assert.Contains(errors, line => line.StartsWith("Failed:", StringComparison.Ordinal));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        foreach (var test in new[] { NetworkTests.All[0], NetworkTests.All[8] })
        {
            var lines = new List<string>();
            await NetworkTests.RunAsync(test, http, "", lines.Add, cancelled.Token);
            Assert.Contains("Cancelled", lines);
            Assert.DoesNotContain("Passed", lines);
        }

        var translations = new Translations("en-US");
        var values = (Dictionary<string, string>)translations.Values;
        values["NetworkTesterPage_DiagnosticsTest1Title"] = "Fixture connectivity";
        values["Linux_NetworkTestHeader"] = "{2} | {1} | {0}";
        values["Linux_NetworkReceived"] = "Fixture bytes {0:N0}";
        values["Linux_NetworkPassed"] = "Fixture passed";
        values["Linux_NetworkFailed"] = "Fixture failure: {0}";
        values["Linux_NetworkCancelled"] = "Fixture cancelled";
        values["Linux_NetworkDuration"] = "Fixture duration {0:0.00}";
        var localized = new List<string>();
        await NetworkTests.RunAsync(NetworkTests.All[0], http, "", localized.Add, default, translations);
        Assert.Equal("https://google.com | Fixture connectivity | 1", localized[0]);
        Assert.Contains("Fixture bytes 7", localized);
        Assert.Contains("Fixture passed", localized);
        Assert.StartsWith("Fixture duration ", localized[^1], StringComparison.Ordinal);
        localized.Clear();
        await NetworkTests.RunAsync(NetworkTests.All[0], failure, "", localized.Add, default, translations);
        Assert.Contains(localized, line => line.StartsWith("Fixture failure: ", StringComparison.Ordinal) && line.Contains("502", StringComparison.Ordinal));
        Assert.DoesNotContain("Fixture passed", localized);
        localized.Clear();
        await NetworkTests.RunAsync(NetworkTests.All[0], http, "", localized.Add, cancelled.Token, translations);
        Assert.Contains("Fixture cancelled", localized);
        Assert.DoesNotContain("Fixture passed", localized);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
