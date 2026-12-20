using DLSS_Swapper.Data.Streamline;

namespace DlssSwapper.Linux.Cli.Core;

public sealed class StreamlineLibraryService
{
    private readonly StreamlineReleaseStore _store;

    public string CacheRoot { get; }

    public StreamlineLibraryService(HttpClient http, string? cacheRoot = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        CacheRoot = cacheRoot ?? Path.Combine(
            Path.GetDirectoryName(ArtworkService.GetDefaultCacheRoot())!, "streamline");
        _store = new StreamlineReleaseStore(CacheRoot, Path.Combine(CacheRoot, "temporary"), http);
    }

    public Task<StreamlineSdkRelease> FetchLatestAsync(CancellationToken token) =>
        _store.FetchLatestAsync(token);

    public Task<IReadOnlyList<StreamlineSdkRelease>> FetchReleasesAsync(CancellationToken token) =>
        _store.FetchReleasesAsync(token);

    public string? FindCached(string tag) => _store.FindCached(tag)?.DirectoryPath;

    public IReadOnlyList<StreamlineSdkRelease> CachedReleases() => _store.CachedReleases();

    public Task<StreamlineSdkPackage> PrepareLatestAsync(CancellationToken token, Action<long, long?>? transferProgress = null) =>
        _store.PrepareLatestAsync(transferProgress, token);

    public Task<StreamlineSdkPackage> PrepareAsync(StreamlineSdkRelease release, CancellationToken token,
        Action<long, long?>? transferProgress = null, Action? extracting = null) =>
        _store.PrepareAsync(release, transferProgress, token, extracting);

    public string? FindNewestCached() => _store.FindNewestCached()?.DirectoryPath;
}
