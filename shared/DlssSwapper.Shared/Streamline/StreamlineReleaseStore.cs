namespace DLSS_Swapper.Data.Streamline;

/// <summary>Shared cache and acquisition store for NVIDIA Streamline SDK releases.</summary>
public sealed class StreamlineReleaseStore
{
    private readonly string _cacheRoot;
    private readonly string _tempRoot;
    private readonly HttpClient _httpClient;
    private readonly Func<string, Stream, CancellationToken, Action<long, long?>?, Task> _downloader;

    public string CacheRoot => _cacheRoot;
    public string TempRoot => _tempRoot;

    public StreamlineReleaseStore(
        string cacheRoot,
        string tempRoot,
        HttpClient httpClient,
        Func<string, Stream, CancellationToken, Action<long, long?>?, Task>? downloader = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempRoot);
        ArgumentNullException.ThrowIfNull(httpClient);
        _cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
        _tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempRoot));
        _httpClient = httpClient;
        _downloader = downloader ?? DownloadDefaultAsync;
    }

    public StreamlineSdkPackage? FindCached(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)
            || tag.Contains('/')
            || tag.Contains('\\')
            || tag.Contains("..", StringComparison.Ordinal)
            || !StreamlinePackageCache.TryGetVersion(tag, out _))
        {
            return null;
        }

        var fullDirectory = Path.GetFullPath(Path.Combine(_cacheRoot, tag));
        var prefix = _cacheRoot.EndsWith(Path.DirectorySeparatorChar) || _cacheRoot.EndsWith(Path.AltDirectorySeparatorChar)
            ? _cacheRoot
            : _cacheRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullDirectory.StartsWith(prefix, comparison))
        {
            return null;
        }

        return StreamlineSdkAcquisition.HasCompletePackage(fullDirectory)
            ? new StreamlineSdkPackage(tag, fullDirectory, false)
            : null;
    }

    public IReadOnlyList<StreamlineSdkRelease> CachedReleases()
    {
        if (!Directory.Exists(_cacheRoot))
        {
            return [];
        }

        return Directory.GetDirectories(_cacheRoot)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(tag => FindCached(tag) is not null)
            .Select(tag => new StreamlineSdkRelease(tag, ""))
            .OrderByDescending(release =>
            {
                StreamlinePackageCache.TryGetVersion(release.Tag, out var version);
                return version;
            })
            .ToArray();
    }

    public Task<StreamlineSdkRelease> FetchLatestAsync(CancellationToken token = default) =>
        StreamlineSdkAcquisition.FetchLatestAsync(_httpClient, token);

    public async Task<IReadOnlyList<StreamlineSdkRelease>> FetchReleasesAsync(CancellationToken token = default)
    {
        var releases = await StreamlineSdkAcquisition.FetchReleasesAsync(_httpClient, token).ConfigureAwait(false);
        return releases
            .Concat(CachedReleases())
            .DistinctBy(release => release.Tag, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(release =>
            {
                StreamlinePackageCache.TryGetVersion(release.Tag, out var version);
                return version;
            })
            .ToArray();
    }

    public StreamlineSdkPackage? FindNewestCached()
    {
        var directory = StreamlinePackageCache.FindNewest(_cacheRoot, StreamlineSdkAcquisition.HasCompletePackage);
        return directory is null ? null : new StreamlineSdkPackage(Path.GetFileName(directory), directory, false);
    }

    public Task<StreamlineSdkPackage> PrepareAsync(
        StreamlineSdkRelease release,
        Action<long, long?>? transferProgress = null,
        CancellationToken cancellationToken = default,
        Action? extracting = null) =>
        StreamlineSdkAcquisition.PrepareAsync(
            release,
            _cacheRoot,
            _tempRoot,
            (url, destination, token) => _downloader(url, destination, token, transferProgress),
            cancellationToken,
            extracting);

    public async Task<StreamlineSdkPackage> PrepareLatestAsync(
        Action<long, long?>? transferProgress = null,
        CancellationToken cancellationToken = default,
        Action? extracting = null)
    {
        var release = await StreamlineSdkAcquisition.FetchLatestAsync(_httpClient, cancellationToken).ConfigureAwait(false);
        return await PrepareAsync(release, transferProgress, cancellationToken, extracting).ConfigureAwait(false);
    }

    private async Task DownloadDefaultAsync(
        string url,
        Stream destination,
        CancellationToken token,
        Action<long, long?>? transferProgress)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var requestUri) || !StreamlineSdkAcquisition.IsAllowedDownloadUri(requestUri))
        {
            throw new InvalidDataException("The Streamline SDK download URL is invalid.");
        }

        using var response = await _httpClient.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var finalUri = response.RequestMessage?.RequestUri;
        if (!StreamlineSdkAcquisition.IsAllowedDownloadUri(finalUri))
        {
            throw new InvalidDataException("The Streamline package redirected to an invalid download URL.");
        }

        var total = response.Content.Headers.ContentLength;
        if (total.HasValue && total.Value > StreamlineComponentSet.MaxArchiveBytes)
        {
            throw new InvalidDataException("The Streamline SDK archive exceeds the maximum allowed size (512 MiB).");
        }

        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[81920];
        long received = 0;
        transferProgress?.Invoke(received, total);
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (received > StreamlineComponentSet.MaxArchiveBytes - count)
            {
                throw new InvalidDataException("The Streamline SDK archive exceeds the maximum allowed size (512 MiB).");
            }

            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            received += count;
            transferProgress?.Invoke(received, total);
        }
    }
}
