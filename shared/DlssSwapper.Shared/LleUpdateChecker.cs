using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace DlssSwapper.Shared;

public sealed record LleUpdateInfo(
    string TagName,
    Version Version,
    Uri ReleasePageUri,
    string? ReleaseName,
    DateTimeOffset? PublishedAtUtc);

public static class LleUpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/ordinarybob/dlss-swapper-lle/releases/latest";
    public const string ExpectedRepoPrefix = "/ordinarybob/dlss-swapper-lle/releases/tag/";

    public static bool TryParseReleaseVersion(string? raw, [NotNullWhen(true)] out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var plusIndex = trimmed.IndexOf('+');
        if (plusIndex >= 0)
        {
            trimmed = trimmed[..plusIndex];
        }

        if (trimmed.Contains('-'))
        {
            return false;
        }

        if (!Version.TryParse(trimmed, out var parsed))
        {
            return false;
        }

        version = SharedInternalHelpers.NormalizeFourPartVersion(parsed);
        return true;
    }

    public static bool IsNewerVersion(Version candidate, Version current)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(current);

        return SharedInternalHelpers.NormalizeFourPartVersion(candidate) >
            SharedInternalHelpers.NormalizeFourPartVersion(current);
    }

    public static bool ValidateReleaseUri(string? htmlUrl, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(htmlUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(htmlUrl, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(parsed.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(parsed.UserInfo) ||
            !parsed.IsDefaultPort ||
            !parsed.AbsolutePath.StartsWith(ExpectedRepoPrefix, StringComparison.OrdinalIgnoreCase) ||
            parsed.AbsolutePath.Length <= ExpectedRepoPrefix.Length)
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static LleUpdateInfo? ParseReleaseJson(string json, Version currentVersion)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("draft", out var draftElement) &&
                draftElement.ValueKind != JsonValueKind.False)
            {
                return null;
            }

            if (root.TryGetProperty("prerelease", out var prereleaseElement) &&
                prereleaseElement.ValueKind != JsonValueKind.False)
            {
                return null;
            }

            if (!root.TryGetProperty("tag_name", out var tagElement) ||
                tagElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var tagName = tagElement.GetString();
            if (string.IsNullOrWhiteSpace(tagName) ||
                !TryParseReleaseVersion(tagName, out var remoteVersion) ||
                !IsNewerVersion(remoteVersion, currentVersion))
            {
                return null;
            }

            if (!root.TryGetProperty("html_url", out var urlElement) ||
                urlElement.ValueKind != JsonValueKind.String ||
                !ValidateReleaseUri(urlElement.GetString(), out var releaseUri))
            {
                return null;
            }

            string? releaseName = null;
            if (root.TryGetProperty("name", out var nameElement) &&
                nameElement.ValueKind == JsonValueKind.String)
            {
                var candidateName = nameElement.GetString();
                if (!string.IsNullOrWhiteSpace(candidateName))
                {
                    releaseName = candidateName;
                }
            }

            DateTimeOffset? publishedAtUtc = null;
            if (root.TryGetProperty("published_at", out var publishedElement) &&
                publishedElement.ValueKind == JsonValueKind.String)
            {
                var rawPublishedAt = publishedElement.GetString();
                if (!string.IsNullOrWhiteSpace(rawPublishedAt) &&
                    DateTimeOffset.TryParse(
                        rawPublishedAt,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var parsedDate))
                {
                    publishedAtUtc = parsedDate;
                }
            }

            return new LleUpdateInfo(tagName.Trim(), remoteVersion, releaseUri, releaseName, publishedAtUtc);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<LleUpdateInfo?> CheckForUpdateAsync(
        HttpClient httpClient,
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(currentVersion);

        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        if (httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            request.Headers.UserAgent.ParseAdd("DLSS-Swapper-LLE");
        }

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseReleaseJson(json, currentVersion);
    }
}
