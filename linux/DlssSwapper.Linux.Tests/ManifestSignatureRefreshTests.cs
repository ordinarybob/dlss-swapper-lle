using System.Net;
using System.Security.Cryptography;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ManifestSignatureRefreshTests
{
    private static string StaticManifestPath =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "static_manifest.json");

    [Fact]
    public async Task FetchAsync_AcceptsSignedStaticManifestAndRejectsTamperedOrUnsigned()
    {
        using var temporary = new TemporaryDirectory("lle-sig-refresh-");
        var validBytes = await File.ReadAllBytesAsync(StaticManifestPath);
        var validText = await File.ReadAllTextAsync(StaticManifestPath);
        var destination = Path.Combine(temporary.Path, "manifest.json");

        using var validHttp = new HttpClient(new StubHttpMessageHandler(request =>
        {
            Assert.Equal(DllCatalogRefresh.Source, request.RequestUri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validBytes) };
        }));
        var loaded = await DllCatalogRefresh.FetchAsync(validHttp, destination, CancellationToken.None);
        Assert.NotEmpty(loaded.GetEntries());
        Assert.Equal(validBytes, await File.ReadAllBytesAsync(destination));

        var marker = "\"md5_hash\": \"";
        var index = validText.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(index >= 0, "Expected md5_hash field in static_manifest.json.");
        var charIndex = index + marker.Length;
        var originalChar = validText[charIndex];
        var replacementChar = originalChar == '0' ? '1' : '0';
        var tamperedText = string.Concat(validText.AsSpan(0, charIndex), replacementChar.ToString(), validText.AsSpan(charIndex + 1));
        Assert.NotEqual(validText, tamperedText);

        using var tamperedHttp = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(tamperedText) }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            DllCatalogRefresh.FetchAsync(tamperedHttp, destination, CancellationToken.None));
        Assert.Equal(validBytes, await File.ReadAllBytesAsync(destination));

        var unsignedDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "unsigned")).FullName;
        var unsignedPath = TestSupport.WriteManifest(unsignedDir, "unsigned-fixture"u8.ToArray());
        var unsignedBytes = await File.ReadAllBytesAsync(unsignedPath);
        using var unsignedHttp = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(unsignedBytes) }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            DllCatalogRefresh.FetchAsync(unsignedHttp, destination, CancellationToken.None));
        Assert.Equal(validBytes, await File.ReadAllBytesAsync(destination));
        Assert.Empty(Directory.EnumerateFiles(temporary.Path, "*.refresh-*"));
    }

    [Fact]
    public void LibraryStartup_VerifiedFallbackAndSignatureDateParsing()
    {
        using var temporary = new TemporaryDirectory("lle-sig-startup-");
        var store = new LibraryStateStore(Path.Combine(temporary.Path, "state"));
        var unsignedPath = TestSupport.WriteManifest(temporary.Path, "unsigned-startup"u8.ToArray());
        var invalidPath = Path.Combine(temporary.Path, "invalid.json");
        File.WriteAllText(invalidPath, "{invalid");

        var fallbackResult = LibraryStartup.Load(invalidPath, store, StaticManifestPath, verifySignature: true);
        Assert.True(fallbackResult.Succeeded);
        Assert.NotEmpty(fallbackResult.Catalog!.GetEntries());

        var unsignedFallbackResult = LibraryStartup.Load(invalidPath, store, unsignedPath, verifySignature: true);
        Assert.False(unsignedFallbackResult.Succeeded);
        Assert.Contains("Neither DLL catalog", unsignedFallbackResult.Error!, StringComparison.Ordinal);

        var staticManifest = File.ReadAllText(StaticManifestPath);
        Assert.True(ManifestSignatureVerifier.TryGetSignatureDate(staticManifest, out var staticDate));
        Assert.True(staticDate > DateTimeOffset.UnixEpoch);

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var olderSigned = ManifestSignatureVerifier.SignForTesting(
            "{\"manifest_signature_ecdsa\":\"\",\"manifest_signature_ecdsa_date\":\"2026-01-01T00:00:00Z\"}",
            key);
        var newerSigned = ManifestSignatureVerifier.SignForTesting(
            "{\"manifest_signature_ecdsa\":\"\",\"manifest_signature_ecdsa_date\":\"2026-06-01T00:00:00Z\"}",
            key);
        Assert.True(ManifestSignatureVerifier.Verify(olderSigned, publicPem));
        Assert.True(ManifestSignatureVerifier.Verify(newerSigned, publicPem));
        Assert.True(ManifestSignatureVerifier.TryGetSignatureDate(olderSigned, out var olderDate));
        Assert.True(ManifestSignatureVerifier.TryGetSignatureDate(newerSigned, out var newerDate));
        Assert.True(newerDate > olderDate);
    }

    [Fact]
    public void LoadVerifiedCatalog_RefreshesOlderSavedManifestWithoutCreatingWhenAbsent()
    {
        using var temporary = new TemporaryDirectory("lle-sig-cli-refresh-");
        var missingPath = Path.Combine(temporary.Path, "missing.json");
        var bundled = LibraryStartup.LoadVerifiedCatalog(missingPath, StaticManifestPath);
        Assert.NotEmpty(bundled.GetEntries());
        Assert.False(File.Exists(missingPath));

        var savedPath = Path.Combine(temporary.Path, "manifest.json");
        File.WriteAllText(savedPath, "{invalid");
        var refreshed = LibraryStartup.LoadVerifiedCatalog(savedPath, StaticManifestPath);
        Assert.NotEmpty(refreshed.GetEntries());
    }
}
