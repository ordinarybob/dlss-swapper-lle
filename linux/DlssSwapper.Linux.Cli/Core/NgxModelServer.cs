using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record NgxServerModel(string Key, DllType Type, string Version, long Size);

public static partial class NgxModelServer
{
    private const string Server = "https://ngx.download.nvidia.com/";
    private const long MaximumListBytes = 16L * 1024 * 1024;
    private const long MaximumModelBytes = 512L * 1024 * 1024;
    private const int MaximumPages = 1000;

    [GeneratedRegex(@"^d6e9b45e-d4f6-4a84-a460-bf61decae3e8/(dlss|dlssg|dlssd)/versions/(\d+)/files/160_E658700\.bin$")]
    private static partial Regex ModelKey();

    public static async Task<IReadOnlyList<NgxServerModel>> ListAsync(HttpClient http, CancellationToken token, Translations? translations = null)
    {
        string T(string key, string fallback) => translations?.Get(key, fallback) ?? fallback;
        var models = new Dictionary<string, NgxServerModel>();
        string? marker = null;
        var markers = new HashSet<string>();
        var pages = 0;
        do
        {
            if (++pages > MaximumPages)
                throw new IOException(T("Linux_NgxNextPageFailed", "NVIDIA model listing could not advance to the next page."));
            using var response = await http.GetAsync(Server + (marker is null ? "" : "?marker=" + Uri.EscapeDataString(marker)),
                HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            EnsureSafeHttpsResponse(response);
            if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaximumListBytes)
                throw new IOException(T("Linux_NgxInvalidList", "NVIDIA returned an invalid model list."));
            await using var rawStream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var stream = new BoundedReadStream(rawStream, MaximumListBytes);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            { Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024 });
            var document = await XDocument.LoadAsync(reader, LoadOptions.None, token).ConfigureAwait(false);
            var root = document.Root ?? throw new IOException(T("Linux_NgxEmptyList", "NVIDIA returned an empty model list."));
            var ns = root.Name.Namespace;
            if (root.Name.LocalName != "ListBucketResult") throw new IOException(T("Linux_NgxInvalidList", "NVIDIA returned an invalid model list."));
            var entries = root.Elements(ns + "Contents").ToArray();
            foreach (var entry in entries)
            {
                var key = (string?)entry.Element(ns + "Key") ?? "";
                var match = ModelKey().Match(key);
                if (!match.Success || !uint.TryParse(match.Groups[2].Value, out var version)
                    || !long.TryParse((string?)entry.Element(ns + "Size"), out var size) || size <= 0 || size > MaximumModelBytes) continue;
                var type = match.Groups[1].Value switch
                { "dlss" => DllType.Dlss, "dlssg" => DllType.DlssFrameGeneration, _ => DllType.DlssRayReconstruction };
                models[key] = new(key, type, $"{version >> 16}.{(version >> 8) & 255}.{version & 255}", size);
            }
            marker = (string?)root.Element(ns + "IsTruncated") == "true"
                ? (string?)root.Element(ns + "NextMarker") ?? (string?)entries.LastOrDefault()?.Element(ns + "Key") : null;
            if ((string?)root.Element(ns + "IsTruncated") == "true" && (string.IsNullOrEmpty(marker) || !markers.Add(marker)))
                throw new IOException(T("Linux_NgxNextPageFailed", "NVIDIA model listing could not advance to the next page."));
        } while (marker is not null);
        return models.Values.OrderBy(model => model.Type).ThenByDescending(model => Version.Parse(model.Version)).ToArray();
    }

    public static async Task<string> ImportAsync(HttpClient http, NgxServerModel model, DllImportWorkflow workflow, CancellationToken token, Translations? translations = null)
    {
        string T(string key, string fallback) => translations?.Get(key, fallback) ?? fallback;
        if (!ModelKey().IsMatch(model.Key)) throw new IOException(T("Linux_NgxInvalidKey", "Invalid NVIDIA model key."));
        if (model.Size <= 0 || model.Size > MaximumModelBytes)
            throw new IOException(T("Linux_NgxDownloadTooLarge", "Model download exceeds its listed size."));
        var temporary = Path.GetTempFileName();
        try
        {
            using var response = await http.GetAsync(Server + model.Key, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            EnsureSafeHttpsResponse(response);
            if (response.Content.Headers.ContentLength is long contentLength && contentLength != model.Size)
                throw new IOException(T("Linux_NgxDownloadTooLarge", "Model download exceeds its listed size."));
            await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var output = File.Create(temporary))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    if (output.Length > model.Size - count) throw new IOException(T("Linux_NgxDownloadTooLarge", "Model download exceeds its listed size."));
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
                if (output.Length != model.Size) throw new IOException(T("Linux_NgxDownloadIncomplete", "Model download is incomplete."));
            }
            return await workflow.ImportModelAsync(temporary, token).ConfigureAwait(false);
        }
        finally { File.Delete(temporary); }
    }

    private static void EnsureSafeHttpsResponse(HttpResponseMessage response)
    {
        var finalUri = response.RequestMessage?.RequestUri;
        if (finalUri is null
            || !finalUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(finalUri.UserInfo))
        {
            throw new InvalidDataException("The NVIDIA model server redirected to an unsafe URL.");
        }
    }

    private sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
    {
        private long _totalRead;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _totalRead;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            Account(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Account(read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            Account(read);
            return read;
        }

        private void Account(int read)
        {
            if (read <= 0)
            {
                return;
            }

            if (_totalRead > maxBytes - read)
            {
                throw new IOException("NVIDIA model list response exceeds the supported size limit.");
            }

            _totalRead += read;
        }
    }
}
