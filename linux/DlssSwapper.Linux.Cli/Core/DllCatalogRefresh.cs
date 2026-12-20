using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Cli.Core;

public static class DllCatalogRefresh
{
    private const long MaximumCatalogBytes = 32L * 1024 * 1024;
    public static readonly Uri Source = new("https://beeradmoore.github.io/dlss-swapper/manifest.json");

    public static async Task<DllCatalog> FetchAsync(HttpClient http, string destination,
        CancellationToken token, bool verifySignature = true)
    {
        destination = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var staged = destination + ".refresh-" + Guid.NewGuid().ToString("N");
        try
        {
            using var response = await http.GetAsync(Source, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null
                || !finalUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(finalUri.UserInfo))
            {
                throw new InvalidDataException("The catalog refresh redirected to an unsafe URL.");
            }
            if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaximumCatalogBytes)
            {
                throw new IOException("The catalog exceeds the supported size limit.");
            }
            await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920]; long total = 0; int count;
                while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    if (total > MaximumCatalogBytes - count) throw new IOException("The catalog exceeds the supported size limit.");
                    total += count;
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
            }
            DllCatalog catalog;
            if (verifySignature)
            {
                var content = await File.ReadAllTextAsync(staged, token).ConfigureAwait(false);
                if (!ManifestSignatureVerifier.Verify(content))
                {
                    throw new InvalidDataException("Downloaded DLL catalog failed ECDSA signature verification.");
                }

                catalog = DllCatalog.LoadFromJson(content);
            }
            else
            {
                catalog = DllCatalog.Load(staged, verifySignature: false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(staged, destination, overwrite: true);
            return catalog;
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }
}
