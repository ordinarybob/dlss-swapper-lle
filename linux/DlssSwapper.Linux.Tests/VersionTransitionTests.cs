using System.Net;
using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class VersionTransitionTests
{
    [Fact]
    public async Task RefreshForVersionAsync_ValidatesRetriesAndPersistsSameVersion()
    {
        var root = Directory.CreateTempSubdirectory("lle-version-transition-");
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(root.FullName));
            var catalog = JsonSerializer.Serialize(DllTypes.All.ToDictionary(type => type.ManifestKey, _ => Array.Empty<object>()));
            var calls = 0;
            var response = catalog;
            using var http = new HttpClient(new Handler(() => { calls++; return response; }));
            Assert.Null(await LibraryStartup.RefreshForVersionAsync(http, library, "1.0"));
            Assert.Equal(0, calls);
            var path = Path.Combine(root.FullName, "manifest.json");
            var prior = catalog + new string(' ', 100);
            await File.WriteAllTextAsync(path, prior);
            response = "invalid JSON";
            await Assert.ThrowsAnyAsync<JsonException>(() => LibraryStartup.RefreshForVersionAsync(http, library, "2.0"));
            Assert.Equal(prior, await File.ReadAllTextAsync(path));
            Assert.Equal("1.0", library.State.LastLaunchVersion);
            response = catalog;
            Assert.NotNull(await LibraryStartup.RefreshForVersionAsync(http, library, "2.0"));
            Assert.Equal(catalog, await File.ReadAllTextAsync(path));
            var reopened = new PersistentLibrary(new LibraryStateStore(root.FullName));
            var before = calls;
            Assert.Equal("2.0", reopened.State.LastLaunchVersion);
            Assert.Null(await LibraryStartup.RefreshForVersionAsync(http, reopened, "2.0"));
            Assert.Equal(before, calls);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibraryStartup.RefreshForVersionAsync(http, reopened, "3.0", cancelled.Token));
            Assert.Equal("2.0", reopened.State.LastLaunchVersion);
            Assert.Equal(catalog, await File.ReadAllTextAsync(path));
        }
        finally
        {
            root.Delete(true);
        }
    }

    private sealed class Handler(Func<string> content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri != DllCatalogRefresh.Source)
            {
                throw new InvalidOperationException("Unexpected catalog source.");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(content()) });
        }
    }
}
