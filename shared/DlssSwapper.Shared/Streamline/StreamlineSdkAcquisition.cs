using System.Text.Json;

namespace DLSS_Swapper.Data.Streamline;

public sealed record StreamlineSdkRelease(string Tag, string DownloadUrl)
{
    public override string ToString() => Tag;
}
public sealed record StreamlineSdkPackage(string Tag, string DirectoryPath, bool WasDownloaded);

public static class StreamlineSdkAcquisition
{
    public const string LatestReleaseApi = "https://api.github.com/repos/NVIDIA-RTX/Streamline/releases/latest";
    public const string ReleasesApi = "https://api.github.com/repos/NVIDIA-RTX/Streamline/releases";
    private const int MaxPages = 20;
    private static readonly SemaphoreSlim PreparationLock = new(1, 1);

    internal static bool IsAllowedDownloadUri(Uri? uri)
    {
        if (uri is null || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
            return false;
        var host = uri.Host;
        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
            || (host.Length > ".githubusercontent.com".Length
                && host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<IReadOnlyList<StreamlineSdkRelease>> FetchReleasesAsync(HttpClient http, CancellationToken token = default)
    {
        var releases = new Dictionary<string, StreamlineSdkRelease>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= MaxPages; page++)
        {
            using var response = await http.GetAsync($"{ReleasesApi}?per_page=100&page={page}", token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The Streamline releases API returned an invalid response.");
            var count = document.RootElement.GetArrayLength();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                try
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (item.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True
                        || item.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True) continue;
                    if (!item.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String) continue;
                    var tag = tagProp.GetString() ?? "";
                    if (!StreamlinePackageCache.TryGetVersion(tag, out _)) continue;
                    if (!item.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array) continue;
                    var expected = $"streamline-sdk-{tag}.zip";
                    if (!assetsProp.EnumerateArray().Any(asset =>
                        asset.ValueKind == JsonValueKind.Object
                        && asset.TryGetProperty("name", out var nameProp)
                        && nameProp.ValueKind == JsonValueKind.String
                        && string.Equals(nameProp.GetString(), expected, StringComparison.OrdinalIgnoreCase))) continue;
                    var release = ParseRelease(item);
                    releases.TryAdd(release.Tag, release);
                }
                catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException or InvalidOperationException)
                {
                    // Skip individual malformed or incompatible release entries.
                }
            }
            if (count < 100) break;
        }
        return releases.Values.OrderByDescending(release =>
            { StreamlinePackageCache.TryGetVersion(release.Tag, out var version); return version; }).ToArray();
    }

    public static async Task<StreamlineSdkRelease> FetchLatestAsync(HttpClient http, CancellationToken token = default)
    {
        using var response = await http.GetAsync(LatestReleaseApi, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return ParseRelease(document.RootElement);
    }

    public static StreamlineSdkRelease ParseRelease(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("tag_name", out var tagProp)
            || tagProp.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("NVIDIA's latest Streamline release has no supported stable version tag.");
        var tag = tagProp.GetString();
        if (string.IsNullOrWhiteSpace(tag) || !StreamlinePackageCache.TryGetVersion(tag, out _))
            throw new InvalidDataException("NVIDIA's latest Streamline release has no supported stable version tag.");
        // NVIDIA publishes ARM variants beside the unsuffixed x64 SDK. The
        // game components we extract are x64, regardless of the host OS.
        var expectedName = $"streamline-sdk-{tag}.zip";
        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Streamline {tag} has no x64 SDK package ({expectedName}).");
        var assets = assetsProp.EnumerateArray().Where(item =>
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("name", out var nameProp)
                || nameProp.ValueKind != JsonValueKind.String)
                return false;
            return string.Equals(nameProp.GetString(), expectedName, StringComparison.OrdinalIgnoreCase);
        }).ToArray();
        if (assets.Length == 0)
            throw new InvalidDataException($"Streamline {tag} has no x64 SDK package ({expectedName}).");
        if (assets.Length > 1)
            throw new InvalidDataException($"Streamline {tag} lists more than one {expectedName} package. Download was stopped to avoid selecting the wrong file.");
        if (!assets[0].TryGetProperty("browser_download_url", out var urlProp) || urlProp.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("The Streamline SDK download URL is invalid.");
        var url = urlProp.GetString();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsAllowedDownloadUri(uri))
            throw new InvalidDataException("The Streamline SDK download URL is invalid.");
        return new(tag, url!);
    }

    public static async Task<StreamlineSdkPackage> PrepareAsync(
        StreamlineSdkRelease release, string cacheRoot, string temporaryRoot,
        Func<string, Stream, CancellationToken, Task> download, CancellationToken token = default,
        Action? extracting = null)
    {
        if (!StreamlinePackageCache.TryGetVersion(release.Tag, out _))
            throw new InvalidDataException("Unsupported Streamline package version.");
        cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
        temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(temporaryRoot));
        await PreparationLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await using var processLock = await AcquirePrepareLockAsync(cacheRoot, token).ConfigureAwait(false);
            var destination = Path.Combine(cacheRoot, release.Tag);
            StreamlineComponentSet.RejectLinks(destination, cacheRoot);
            if (HasCompletePackage(destination)) return new(release.Tag, destination, false);
            Directory.CreateDirectory(temporaryRoot);
            var archive = Path.Combine(temporaryRoot, $"{release.Tag}-{Guid.NewGuid():N}.zip");
            try
            {
                await using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 81920, useAsync: true))
                using (var bounded = new BoundedWriteStream(output, StreamlineComponentSet.MaxArchiveBytes))
                {
                    await download(release.DownloadUrl, bounded, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                extracting?.Invoke();
                StreamlineComponentSet.ExtractProductionFiles(archive, destination);
                return new(release.Tag, destination, true);
            }
            finally
            {
                try { File.Delete(archive); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        finally { PreparationLock.Release(); }
    }

    private static async Task<FileStream> AcquirePrepareLockAsync(string cacheRoot, CancellationToken token)
    {
        Directory.CreateDirectory(cacheRoot);
        var lockPath = Path.Combine(cacheRoot, ".prepare.lock");
        StreamlineComponentSet.RejectLinks(lockPath, cacheRoot);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        var delayMs = 50;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Persistent zero-byte lock prevents concurrent GUI/CLI processes from clobbering the SDK cache.
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (!Directory.Exists(lockPath)
                && !StreamlineComponentSet.IsLockingUnsupported(ex)
                && DateTime.UtcNow < deadline)
            {
                var remaining = deadline - DateTime.UtcNow;
                var wait = TimeSpan.FromMilliseconds(delayMs);
                if (wait > remaining) wait = remaining;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, token).ConfigureAwait(false);
                delayMs = Math.Min(delayMs * 2, 100);
            }
        }
    }

    public static bool HasCompletePackage(string directory)
    {
        try { StreamlineComponentSet.ValidatePackage(directory); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (BadImageFormatException) { return false; }
        catch (JsonException) { return false; }
    }

    private sealed class BoundedWriteStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _maxBytes;
        private long _written;

        public BoundedWriteStream(Stream inner, long maxBytes)
        {
            _inner = inner;
            _maxBytes = maxBytes;
        }

        public override bool CanRead => false;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (value > _maxBytes)
                throw new InvalidDataException($"The Streamline SDK archive exceeds the maximum allowed size ({_maxBytes / (1024 * 1024)} MiB).");
            _inner.SetLength(value);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            EnsureCapacity(count);
            _inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureCapacity(buffer.Length);
            _inner.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            EnsureCapacity(1);
            _inner.WriteByte(value);
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            EnsureCapacity(count);
            await _inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureCapacity(buffer.Length);
            await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        private void EnsureCapacity(long additionalBytes)
        {
            var currentPosition = _inner.CanSeek ? _inner.Position : _written;
            if (additionalBytes < 0 || currentPosition > _maxBytes - additionalBytes)
                throw new InvalidDataException($"The Streamline SDK archive exceeds the maximum allowed size ({_maxBytes / (1024 * 1024)} MiB).");
            if (!_inner.CanSeek)
                _written += additionalBytes;
        }
    }
}
