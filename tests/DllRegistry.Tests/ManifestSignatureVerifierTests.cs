using System.Security.Cryptography;
using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class ManifestSignatureVerifierTests
{
    private const string UnsignedSample = """
        {
          "dlss": [
            {
              "version": "310.9.16.0"
            }
          ],
          "manifest_signature_ecdsa": "",
          "manifest_signature_ecdsa_date": "2026-12-20T02:15:48.4121537Z"
        }
        """;

    private static string FindRepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "App.xaml.cs")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        return root.FullName;
    }

    [Fact]
    public void Verify_StaticManifestAsset_SucceedsWithUpstreamPublicKey()
    {
        var manifestPath = Path.Combine(FindRepositoryRoot(), "src", "Assets", "static_manifest.json");
        var manifestJson = File.ReadAllText(manifestPath);

        Assert.True(ManifestSignatureVerifier.Verify(manifestJson));
        Assert.True(ManifestSignatureVerifier.TryGetSignatureDate(manifestJson, out var signatureDate));
        Assert.Equal(TimeSpan.Zero, signatureDate.Offset);
        Assert.True(signatureDate.Year >= 2026);
    }

    [Fact]
    public void Verify_RoundTripWithEphemeralP384Key_SucceedsOnlyForMatchingKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var publicKeyPem = key.ExportSubjectPublicKeyInfoPem();
        var otherPublicKeyPem = otherKey.ExportSubjectPublicKeyInfoPem();

        var signed = ManifestSignatureVerifier.SignForTesting(UnsignedSample, key);

        Assert.True(ManifestSignatureVerifier.Verify(signed, publicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(signed, otherPublicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(signed));
    }

    [Fact]
    public void Verify_JsonEscapedPlusInSignature_Succeeds()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var publicKeyPem = key.ExportSubjectPublicKeyInfoPem();

        string? escapedSigned = null;
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var candidate = ManifestSignatureVerifier.SignForTesting(UnsignedSample, key, escapePlusAsUnicode: true);
            if (candidate.Contains("\\u002B", StringComparison.Ordinal))
            {
                escapedSigned = candidate;
                break;
            }
        }

        Assert.NotNull(escapedSigned);
        Assert.True(ManifestSignatureVerifier.Verify(escapedSigned, publicKeyPem));
    }

    [Fact]
    public void Verify_TamperedPayload_ReturnsFalse()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var publicKeyPem = key.ExportSubjectPublicKeyInfoPem();
        var signed = ManifestSignatureVerifier.SignForTesting(UnsignedSample, key);
        var tampered = signed.Replace("310.9.16.0", "310.9.16.1", StringComparison.Ordinal);

        Assert.NotEqual(signed, tampered);
        Assert.False(ManifestSignatureVerifier.Verify(tampered, publicKeyPem));
    }

    [Fact]
    public void Verify_InvalidShapesAndKeys_ReturnsFalse()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var publicKeyPem = key.ExportSubjectPublicKeyInfoPem();
        var validSigned = ManifestSignatureVerifier.SignForTesting(UnsignedSample, key);

        Assert.False(ManifestSignatureVerifier.Verify(null!));
        Assert.False(ManifestSignatureVerifier.Verify(string.Empty));
        Assert.False(ManifestSignatureVerifier.Verify("{}"));
        Assert.False(ManifestSignatureVerifier.Verify(UnsignedSample, publicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(
            UnsignedSample.Replace("\"manifest_signature_ecdsa\": \"\"", "\"manifest_signature_ecdsa\": \"   \"", StringComparison.Ordinal),
            publicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(
            UnsignedSample.Replace("\"manifest_signature_ecdsa\": \"\"", "\"manifest_signature_ecdsa\": \"not!base64\"", StringComparison.Ordinal),
            publicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(
            UnsignedSample.Replace("\"manifest_signature_ecdsa\": \"\"", "\"manifest_signature_ecdsa\": \"abc\\qdef\"", StringComparison.Ordinal),
            publicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(
            validSigned.Replace("\"dlss\":", "\"manifest_signature_ecdsa\": \"AAAA\", \"dlss\":", StringComparison.Ordinal),
            publicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(
            UnsignedSample.Replace("\"manifest_signature_ecdsa\": \"\"", "\"manifest_signature_ecdsa\": \"AAAA\"", StringComparison.Ordinal),
            publicKeyPem));
        Assert.False(ManifestSignatureVerifier.Verify(validSigned, string.Empty));
        Assert.False(ManifestSignatureVerifier.Verify(validSigned, "not a pem"));
    }

    [Fact]
    public void TryGetSignatureDate_HandlesUtcEscapedOffsetAndInvalidInputs()
    {
        Assert.True(ManifestSignatureVerifier.TryGetSignatureDate(UnsignedSample, out var utcDate));
        Assert.Equal(TimeSpan.Zero, utcDate.Offset);
        Assert.Equal(2026, utcDate.Year);
        Assert.Equal(12, utcDate.Month);
        Assert.Equal(20, utcDate.Day);

        const string escapedOffsetJson = """{"manifest_signature_ecdsa_date": "2026-12-20T04:15:48\u002B02:00"}""";
        Assert.True(ManifestSignatureVerifier.TryGetSignatureDate(escapedOffsetJson, out var offsetDate));
        Assert.Equal(TimeSpan.Zero, offsetDate.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 2, 15, 48, TimeSpan.Zero), offsetDate);

        Assert.False(ManifestSignatureVerifier.TryGetSignatureDate(string.Empty, out _));
        Assert.False(ManifestSignatureVerifier.TryGetSignatureDate("{}", out _));
        Assert.False(ManifestSignatureVerifier.TryGetSignatureDate("""{"manifest_signature_ecdsa_date": ""}""", out _));
        Assert.False(ManifestSignatureVerifier.TryGetSignatureDate("""{"manifest_signature_ecdsa_date": "not-a-date"}""", out _));
        Assert.False(ManifestSignatureVerifier.TryGetSignatureDate(
            """{"manifest_signature_ecdsa_date": "2026-12-20T00:00:00Z", "manifest_signature_ecdsa_date": "2026-12-21T00:00:00Z"}""",
            out _));
    }

    [Fact]
    public void SignForTesting_RejectsMissingDuplicateOrNonEmptySignature()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        Assert.Throws<ArgumentException>(() => ManifestSignatureVerifier.SignForTesting("{}", key));
        Assert.Throws<ArgumentException>(() => ManifestSignatureVerifier.SignForTesting(
            """{"manifest_signature_ecdsa": "", "manifest_signature_ecdsa": ""}""",
            key));
        Assert.Throws<ArgumentException>(() => ManifestSignatureVerifier.SignForTesting(
            """{"manifest_signature_ecdsa": "AAAA"}""",
            key));
    }
}
