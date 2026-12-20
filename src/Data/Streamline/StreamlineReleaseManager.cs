using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DLSS_Swapper.Helpers;

namespace DLSS_Swapper.Data.Streamline;

internal sealed record StreamlinePackage(string Tag, string DirectoryPath, bool WasDownloaded = false);
internal sealed record StreamlineRelease(string Tag, string DownloadUrl)
{
    public override string ToString() => Tag;
}

internal static class StreamlineReleaseManager
{
    static StreamlineReleaseStore CreateStore() => new(
        Path.Combine(Storage.GetStorageFolder(), "streamline"),
        Path.Combine(Storage.GetTemp(), "streamline"),
        App.CurrentApp.HttpClient,
        async (url, output, token, transferProgress) =>
        {
            var downloader = new FileDownloader(url);
            await downloader.DownloadFileToStreamAsync(
                output,
                token,
                progressCallback: transferProgress is null
                    ? null
                    : (downloaded, total, _) => transferProgress(downloaded, total > 0 ? total : null),
                maxBytes: StreamlineComponentSet.MaxArchiveBytes)
                .ConfigureAwait(false);
        });

    static Action<long, long?>? WrapProgress(Action<long, long, double>? progress) =>
        progress is null
            ? null
            : (downloaded, total) =>
            {
                var resolvedTotal = total ?? -1L;
                var percent = total is > 0 ? (downloaded / (double)total.Value) * 100.0 : 0.0;
                progress(downloaded, resolvedTotal, percent);
            };

    internal static async Task<StreamlinePackage> PrepareLatestAsync(
        Action<long, long, double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var package = await CreateStore().PrepareLatestAsync(WrapProgress(progress), cancellationToken).ConfigureAwait(false);
        return new(package.Tag, package.DirectoryPath, package.WasDownloaded);
    }

    internal static async Task<StreamlinePackage> PrepareAsync(StreamlineRelease release,
        Action<long, long, double>? progress = null, CancellationToken cancellationToken = default)
    {
        var package = await CreateStore().PrepareAsync(
            new(release.Tag, release.DownloadUrl),
            WrapProgress(progress),
            cancellationToken).ConfigureAwait(false);
        return new(package.Tag, package.DirectoryPath, package.WasDownloaded);
    }

    internal static StreamlinePackage? FindCached(string tag)
    {
        var package = CreateStore().FindCached(tag);
        return package is null ? null : new(package.Tag, package.DirectoryPath, package.WasDownloaded);
    }

    internal static IReadOnlyList<StreamlineRelease> CachedReleases() =>
        CreateStore().CachedReleases()
            .Select(release => new StreamlineRelease(release.Tag, release.DownloadUrl))
            .ToArray();

    internal static async Task<IReadOnlyList<StreamlineRelease>> FetchReleasesAsync(CancellationToken token = default)
    {
        var releases = await CreateStore().FetchReleasesAsync(token).ConfigureAwait(false);
        return releases.Select(release => new StreamlineRelease(release.Tag, release.DownloadUrl)).ToArray();
    }

    // Metadata lookup has no package extraction or storage writes.
    internal static async Task<StreamlineRelease> FetchLatestAsync(CancellationToken cancellationToken = default)
    {
        var release = await CreateStore().FetchLatestAsync(cancellationToken).ConfigureAwait(false);
        return new(release.Tag, release.DownloadUrl);
    }

    internal static StreamlinePackage? FindNewestCached()
    {
        var package = CreateStore().FindNewestCached();
        return package is null ? null : new(package.Tag, package.DirectoryPath, package.WasDownloaded);
    }
}
