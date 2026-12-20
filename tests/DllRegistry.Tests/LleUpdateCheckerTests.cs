using System.Net;
using System.Net.Http;
using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class LleUpdateCheckerTests
{
    [Theory]
    [InlineData("v1.0.2", 1, 0, 2, 0)]
    [InlineData("V2.3.4.5", 2, 3, 4, 5)]
    [InlineData("  v1.2  ", 1, 2, 0, 0)]
    [InlineData("1.0.3+abc123", 1, 0, 3, 0)]
    [InlineData("v1.4.0+build.42", 1, 4, 0, 0)]
    public void TryParseReleaseVersion_ValidVersions_NormalizesToFourParts(
        string raw,
        int major,
        int minor,
        int build,
        int revision)
    {
        Assert.True(LleUpdateChecker.TryParseReleaseVersion(raw, out var version));
        Assert.Equal(new Version(major, minor, build, revision), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v1.0.2-beta.1")]
    [InlineData("v1.0.2-rc1+build")]
    [InlineData("v1")]
    [InlineData("vv1.0.2")]
    [InlineData("not-a-version")]
    [InlineData("1.2.3.4.5")]
    public void TryParseReleaseVersion_InvalidOrPrerelease_ReturnsFalse(string? raw)
    {
        Assert.False(LleUpdateChecker.TryParseReleaseVersion(raw, out var version));
        Assert.Null(version);
    }

    [Fact]
    public void IsNewerVersion_NormalizesMissingComponents()
    {
        Assert.True(LleUpdateChecker.IsNewerVersion(new Version(1, 0, 2, 1), new Version(1, 0, 2)));
        Assert.False(LleUpdateChecker.IsNewerVersion(new Version(1, 0, 2), new Version(1, 0, 2, 0)));
        Assert.False(LleUpdateChecker.IsNewerVersion(new Version(1, 0, 2, 0), new Version(1, 0, 2)));
        Assert.True(LleUpdateChecker.IsNewerVersion(new Version(1, 1), new Version(1, 0, 9, 9)));
        Assert.False(LleUpdateChecker.IsNewerVersion(new Version(1, 0, 1), new Version(1, 0, 2)));
    }

    [Fact]
    public void ValidateReleaseUri_AllowsOnlyExpectedHttpsGitHubTagUrls()
    {
        const string validUrl = "https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3";
        Assert.True(LleUpdateChecker.ValidateReleaseUri(validUrl, out var validUri));
        Assert.Equal(new Uri(validUrl), validUri);

        string?[] invalidUrls =
        [
            null,
            string.Empty,
            "   ",
            "http://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3",
            "https://evil.example/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3",
            "https://github.com.evil.example/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3",
            "https://user:pass@github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3",
            "https://github.com:8443/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3",
            "https://github.com/other/dlss-swapper-lle/releases/tag/v1.0.3",
            "https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/",
            "https://github.com/ordinarybob/dlss-swapper-lle/releases/latest",
            "https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/../../other/repo",
        ];

        foreach (var invalidUrl in invalidUrls)
        {
            Assert.False(LleUpdateChecker.ValidateReleaseUri(invalidUrl, out var uri));
            Assert.Null(uri);
        }
    }

    [Fact]
    public void ParseReleaseJson_ValidNewerRelease_ReturnsExpectedInfo()
    {
        const string fullJson = """
            {
              "tag_name": "v1.0.3",
              "name": "DLSS Swapper LLE v1.0.3",
              "html_url": "https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3",
              "draft": false,
              "prerelease": false,
              "published_at": "2026-12-20T06:00:00Z"
            }
            """;

        var info = LleUpdateChecker.ParseReleaseJson(fullJson, new Version(1, 0, 2));
        Assert.NotNull(info);
        Assert.Equal("v1.0.3", info.TagName);
        Assert.Equal(new Version(1, 0, 3, 0), info.Version);
        Assert.Equal(new Uri("https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3"), info.ReleasePageUri);
        Assert.Equal("DLSS Swapper LLE v1.0.3", info.ReleaseName);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero), info.PublishedAtUtc);

        const string minimalJson = """
            {
              "tag_name": "v1.1.0",
              "html_url": "https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.1.0"
            }
            """;

        var minimalInfo = LleUpdateChecker.ParseReleaseJson(minimalJson, new Version(1, 0, 2));
        Assert.NotNull(minimalInfo);
        Assert.Equal("v1.1.0", minimalInfo.TagName);
        Assert.Null(minimalInfo.ReleaseName);
        Assert.Null(minimalInfo.PublishedAtUtc);
    }

    [Fact]
    public void ParseReleaseJson_FiltersDraftPrereleaseNonNewerOrMalformedResponses()
    {
        var current = new Version(1, 0, 2);
        string[] rejectedPayloads =
        [
            string.Empty,
            "{bad json",
            "[]",
            """{"tag_name":"v1.0.3","html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3","draft":true}""",
            """{"tag_name":"v1.0.3","html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3","prerelease":true}""",
            """{"tag_name":"v1.0.3","html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3","draft":"false"}""",
            """{"tag_name":"v1.0.3","html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3","prerelease":1}""",
            """{"tag_name":"v1.0.2","html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.2"}""",
            """{"tag_name":"v1.0.1","html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.1"}""",
            """{"tag_name":"v1.0.3-alpha.1","html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3-alpha.1"}""",
            """{"tag_name":"v1.0.3","html_url":"http://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3"}""",
            """{"tag_name":"v1.0.3","html_url":"https://github.com/other/repo/releases/tag/v1.0.3"}""",
            """{"html_url":"https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3"}""",
            """{"tag_name":"v1.0.3"}""",
        ];

        foreach (var payload in rejectedPayloads)
        {
            Assert.Null(LleUpdateChecker.ParseReleaseJson(payload, current));
        }
    }

    [Fact]
    public async Task CheckForUpdateAsync_SetsExpectedHeadersAndRespectsExistingUserAgent()
    {
        const string payload = """
            {
              "tag_name": "v1.0.3",
              "html_url": "https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v1.0.3",
              "draft": false,
              "prerelease": false
            }
            """;

        using var defaultHandler = new StubHandler(HttpStatusCode.OK, payload);
        using var defaultClient = new HttpClient(defaultHandler);
        var info = await LleUpdateChecker.CheckForUpdateAsync(defaultClient, new Version(1, 0, 2));

        Assert.NotNull(info);
        Assert.Equal("v1.0.3", info.TagName);
        Assert.Equal(new Uri(LleUpdateChecker.LatestReleaseApiUrl), defaultHandler.LastRequestUri);
        Assert.Equal("application/vnd.github+json", defaultHandler.LastAccept);
        Assert.Equal("DLSS-Swapper-LLE", defaultHandler.LastUserAgent);
        Assert.Empty(defaultClient.DefaultRequestHeaders.UserAgent);

        using var customHandler = new StubHandler(HttpStatusCode.OK, payload);
        using var customClient = new HttpClient(customHandler);
        customClient.DefaultRequestHeaders.UserAgent.ParseAdd("CustomAgent/1.0");
        _ = await LleUpdateChecker.CheckForUpdateAsync(customClient, new Version(1, 0, 2));
        Assert.Equal("CustomAgent/1.0", customHandler.LastUserAgent);

        using var errorHandler = new StubHandler(HttpStatusCode.InternalServerError, "error");
        using var errorClient = new HttpClient(errorHandler);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            LleUpdateChecker.CheckForUpdateAsync(errorClient, new Version(1, 0, 2)));
    }

    private sealed class StubHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }
        public string LastAccept { get; private set; } = string.Empty;
        public string LastUserAgent { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            LastAccept = request.Headers.Accept.ToString();
            LastUserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body),
                RequestMessage = request,
            });
        }
    }
}
