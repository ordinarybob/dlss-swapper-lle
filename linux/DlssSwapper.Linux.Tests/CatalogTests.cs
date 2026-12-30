using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

[Collection("ProcessState")]
public sealed class CatalogTests
{
    [Fact]
    public void DllLibraryCache_BrowsingAndManagement()
    {
        using var temporary = new TemporaryDirectory();
        var payload = Encoding.UTF8.GetBytes("catalog-cache-fixture");
        var catalog = DllCatalog.Load(TestSupport.WriteManifest(temporary.Path, payload));
        Assert.Equal(DllTypes.All.Count, catalog.GetEntries().Count);
        var entry = catalog.GetLatest(DllType.Dlss);
        Assert.Equal(entry.Md5, catalog.Resolve(DllType.Dlss, $"{entry.Version}@{entry.Md5[..8]}").Md5);

        var previousCacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(temporary.Path, "cache"));
            using var cache = new DownloadCache();
            var cachePath = cache.GetCachedPath(entry);
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            File.WriteAllBytes(cachePath, payload);
            Assert.True(cache.IsCached(entry));
            Assert.True(cache.Remove(entry));
            Assert.False(cache.IsCached(entry));
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", previousCacheHome);
        }
    }

    [Fact]
    public void DllRecordDetails_OptionalMetadataAndIdentities()
    {
        using var temporary = new TemporaryDirectory();
        var path = TestSupport.WriteManifest(temporary.Path, "metadata fixture"u8.ToArray());
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        var item = document[DllTypes.All[0].ManifestKey]![0]!;
        item["additional_label"] = "Unicode — 測試";
        item["internal_name"] = "Internal build";
        item["internal_name_extra"] = "Extra details";
        item["file_description"] = "Description with spaces";
        File.WriteAllText(path, document.ToJsonString());
        var entry = Assert.Single(DllCatalog.Load(path).GetEntries(DllTypes.All[0].Type));
        var catalog = DllCatalog.Load(path);
        var scan = new ScanResult(new SelectedGame("Fixture", temporary.Path, null),
            [new DetectedDll(entry.Type, Path.Combine(temporary.Path, "fixture.dll"), "fixture.dll", entry.Md5, entry.Version)], []);
        var choices = GameDllChoices.Eligible(scan, entry.Type, catalog);
        Assert.Equal(entry, GameDllChoices.Current(scan, entry.Type, choices));
        var mixed = scan with { Dlls = scan.Dlls.Concat([scan.Dlls[0] with { Md5 = new string('A', 32) }]).ToArray() };
        Assert.Null(GameDllChoices.Current(mixed, entry.Type, choices));
        var details = DllRecordDetails.Describe(entry);
        foreach (var expected in new[] { "Unicode — 測試", "Internal build", "Extra details", "Description with spaces", entry.Md5, entry.ZipMd5, $"DLL size: {entry.FileSize} bytes", "Download size: 1 bytes" })
        {
            Assert.Contains(expected, details, StringComparison.Ordinal);
        }

        var minimal = DllRecordDetails.Describe(entry with { AdditionalLabel = null, InternalName = "", InternalNameExtra = " ", FileDescription = null });
        Assert.DoesNotContain("Label:", minimal, StringComparison.Ordinal);
        Assert.DoesNotContain("Internal name:", minimal, StringComparison.Ordinal);
        Assert.DoesNotContain("Description:", minimal, StringComparison.Ordinal);
        var translations = new Translations("en-US");
        var values = (Dictionary<string, string>)translations.Values;
        values["LibraryPage_DllRecordInfo_FileSize"] = "Fixture DLL size";
        values["Linux_DllDetailsInvalid"] = "Fixture invalid";
        values["Linux_DllDetailsValid"] = "Fixture valid";
        values["Linux_DllDetailsLine"] = "{1} | {0}";
        values["Linux_DllDetailsHashNotice"] = "Fixture checksum is not signature proof";
        var localized = DllRecordDetails.Describe(entry with { IsSignatureValid = false }, translations);
        foreach (var expected in new[]
                 {
                     "Unicode — 測試", entry.Md5, entry.ZipMd5,
                     $"{entry.FileSize} bytes | Fixture DLL size", "Fixture invalid |", "Fixture checksum is not signature proof",
                 })
        {
            Assert.Contains(expected, localized, StringComparison.Ordinal);
        }

        Assert.Contains("Fixture valid |", DllRecordDetails.Describe(entry with { IsSignatureValid = true }, translations), StringComparison.Ordinal);
    }

    [Fact]
    public void CatalogPolicy_DefaultsCombinationsAndPersistence()
    {
        using var temporary = new TemporaryDirectory();
        var path = TestSupport.WriteManifest(temporary.Path, "policy"u8.ToArray());
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        var family = DllTypes.All[0];
        var seed = document[family.ManifestKey]![0]!;
        var entries = new JsonArray();
        for (var flags = 0; flags < 4; flags++)
        {
            var entry = seed.DeepClone();
            entry["is_dev_file"] = (flags & 1) != 0;
            entry["is_signature_valid"] = (flags & 2) == 0;
            entry["version_number"] = flags + 1;
            entries.Add(entry);
        }

        document[family.ManifestKey] = entries;
        File.WriteAllText(path, document.ToJsonString());
        var catalog = DllCatalog.Load(path);
        Assert.Single(catalog.GetEntries(family.Type));
        foreach (var debug in new[] { false, true })
        foreach (var untrusted in new[] { false, true })
        {
            catalog.Policy = new(debug, untrusted);
            var allowed = catalog.GetEntries(family.Type);
            Assert.Equal((debug ? 2 : 1) * (untrusted ? 2 : 1), allowed.Count);
            Assert.All(allowed, entry => Assert.True((debug || !entry.IsDevFile) && (untrusted || entry.IsSignatureValid)));
            Assert.Equal(allowed[0], catalog.GetLatest(family.Type));
        }

        var store = new LibraryStateStore(Path.Combine(temporary.Path, "state"));
        var library = new PersistentLibrary(store);
        library.UpdateState(state => { state.AllowDebugDlls = true; state.AllowUntrustedDlls = true; });
        var reopened = new PersistentLibrary(new LibraryStateStore(store.StateDirectory));
        Assert.True(reopened.State.AllowDebugDlls);
        Assert.True(reopened.State.AllowUntrustedDlls);
    }

    [Fact]
    public async Task CatalogRefresh_ValidatesBeforePublishing()
    {
        using var temporary = new TemporaryDirectory();
        var manifest = TestSupport.WriteManifest(temporary.Path, "refresh"u8.ToArray());
        var valid = File.ReadAllBytes(manifest);
        var destination = Path.Combine(temporary.Path, "saved.json");
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            Assert.Equal(DllCatalogRefresh.Source, request.RequestUri);
            return new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(valid) };
        }));
        var catalog = await DllCatalogRefresh.FetchAsync(http, destination, default, verifySignature: false);
        Assert.NotEmpty(catalog.GetEntries());
        Assert.Equal(valid, File.ReadAllBytes(destination));
        using var invalid = new HttpClient(new StubHttpMessageHandler(_ => new(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") }));
        await Assert.ThrowsAsync<InvalidDataException>(() => DllCatalogRefresh.FetchAsync(invalid, destination, default, verifySignature: false));
        Assert.Equal(valid, File.ReadAllBytes(destination));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DllCatalogRefresh.FetchAsync(http, destination, cancelled.Token, verifySignature: false));
        Assert.Equal(valid, File.ReadAllBytes(destination));
        Assert.Empty(Directory.EnumerateFiles(temporary.Path, "*.refresh-*"));
    }

    [Fact]
    public async Task SavedCatalog_ExplicitManifestPrecedence()
    {
        using var temporary = new TemporaryDirectory();
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var state = Directory.CreateDirectory(Path.Combine(temporary.Path, "state")).FullName;
        var valid = TestSupport.WriteManifest(temporary.Path, "catalog selection"u8.ToArray());
        var saved = Path.Combine(state, "manifest.json");
        File.WriteAllText(saved, "{}");
        Task<int> Run(string[] arguments) => DlssSwapper.Linux.Cli.Program.RunAsync(arguments, false,
            () => throw new InvalidOperationException("Scan must not construct a cache"), () => new LibraryStateStore(state));
        Assert.Equal(0, await Run(["scan", "--path", game]));
        Assert.Equal("{}", File.ReadAllText(saved));
        Assert.Equal(0, await Run(["scan", "--path", game, "--manifest", valid]));
        var signedStatic = Path.Combine(AppContext.BaseDirectory, "Assets", "static_manifest.json");
        File.Copy(signedStatic, saved, overwrite: true);
        Assert.Equal(0, await Run(["scan", "--path", game]));
        Assert.False(File.Exists(new LibraryStateStore(state).StatePath));
    }

    [Fact]
    public async Task AcquisitionReporting_NewDownloadsAndCacheRevalidation()
    {
        using var temporary = new TemporaryDirectory();
        var payload = "fixture-dll"u8.ToArray();
        using var zipBuffer = new MemoryStream();
        using (var zip = new ZipArchive(zipBuffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var output = zip.CreateEntry("nvngx_dlss.dll").Open();
            output.Write(payload);
        }

        var archive = zipBuffer.ToArray();
        var entry = TestSupport.Candidate(DllType.Dlss, "2.0", payload) with
        {
            ZipMd5 = Convert.ToHexString(MD5.HashData(archive)),
            ZipFileSize = archive.Length,
        };
        var handler = new StubHttpMessageHandler(request => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            RequestMessage = request,
            Content = new ByteArrayContent(archive),
        });
        using var client = new HttpClient(handler);
        using var cache = new DownloadCache(client, temporary.Path);
        var progress = new List<(long Received, long Total)>();
        var first = await cache.AcquireAsync(entry, CancellationToken.None,
            (received, total) => progress.Add((received, total)));
        Assert.True(first.WasDownloaded);
        Assert.True(progress.Count >= 2 && progress[0].Received == 0
            && progress[^1].Received == archive.Length
            && progress.All(item => item.Total == archive.Length && item.Received <= item.Total)
            && progress.Select(item => item.Received).SequenceEqual(progress.Select(item => item.Received).Order()),
            "transfer progress does not match received archive bytes");
        progress.Clear();
        Assert.False((await cache.AcquireAsync(entry, CancellationToken.None, (received, total) => progress.Add((received, total)))).WasDownloaded);
        Assert.Empty(progress);
        Assert.Equal(1, handler.RequestCount);
        File.WriteAllText(first.Path, "corrupt fixture");
        Assert.True((await cache.AcquireAsync(entry, CancellationToken.None)).WasDownloaded);
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(payload, File.ReadAllBytes(first.Path));
        using var cancelledWrite = new CancellationTokenSource();
        cancelledWrite.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CacheFileWriter.WriteAsync(first.Path, "replacement"u8.ToArray(), cancelledWrite.Token));
        Assert.Equal(payload, File.ReadAllBytes(first.Path));
        var directoryTarget = Path.Combine(temporary.Path, "directory-target");
        Directory.CreateDirectory(directoryTarget);
        var directoryException = await Record.ExceptionAsync(() => CacheFileWriter.WriteAsync(directoryTarget, payload, CancellationToken.None));
        Assert.True(directoryException is IOException or UnauthorizedAccessException);
        Assert.True(Directory.Exists(directoryTarget));
        Assert.Empty(Directory.EnumerateFiles(temporary.Path, "*.incoming-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DownloadResults_RetainFailuresAndCancellation()
    {
        var entries = Enumerable.Range(1, 4).Select(i => TestSupport.Candidate(DllType.Dlss, $"2.{i}", $"fixture{i}")).ToArray();
        var results = await LibraryDownloadWorkflow.RunAsync(entries, (entry, _) =>
        {
            if (entry == entries[1])
            {
                throw new IOException("fixture failure");
            }

            return Task.FromResult(new CacheAcquisition("unused", entry != entries[0]));
        }, CancellationToken.None);
        Assert.Equal(4, results.Count);
        var text = LibraryDownloadWorkflow.Describe(results);
        Assert.DoesNotContain(results[0].Label, text, StringComparison.Ordinal);
        Assert.Contains(results[2].Label, text, StringComparison.Ordinal);
        Assert.Contains("fixture failure", text, StringComparison.Ordinal);
        using var cancel = new CancellationTokenSource();
        var calls = 0;
        var cancelled = await LibraryDownloadWorkflow.RunAsync(entries, (_, token) =>
        {
            calls++;
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new CacheAcquisition("unused", true));
        }, cancel.Token);
        Assert.Equal(1, calls);
        Assert.Equal(LibraryDownloadStatus.Cancelled, cancelled[0].Status);
        Assert.All(cancelled.Skip(1), item => Assert.Equal(LibraryDownloadStatus.NotAttempted, item.Status));
        using var partialCancel = new CancellationTokenSource();
        var completed = await LibraryDownloadWorkflow.RunAsync(entries, (entry, token) =>
        {
            if (entry == entries[1])
            {
                partialCancel.Cancel();
                token.ThrowIfCancellationRequested();
            }

            return Task.FromResult(new CacheAcquisition("unused", true));
        }, partialCancel.Token);
        Assert.Equal(LibraryDownloadStatus.Downloaded, completed[0].Status);
        Assert.Equal(LibraryDownloadStatus.Cancelled, completed[1].Status);
        Assert.All(completed.Skip(2), item => Assert.Equal(LibraryDownloadStatus.NotAttempted, item.Status));
        Assert.Contains(completed[0].Label, LibraryDownloadWorkflow.Describe(completed), StringComparison.Ordinal);
        var retried = await LibraryDownloadWorkflow.RunAsync(entries, (entry, _) =>
            Task.FromResult(new CacheAcquisition("unused", entry != entries[0])), CancellationToken.None);
        Assert.Equal(LibraryDownloadStatus.Cached, retried[0].Status);
        Assert.All(retried.Skip(1), item => Assert.Equal(LibraryDownloadStatus.Downloaded, item.Status));
    }
}
