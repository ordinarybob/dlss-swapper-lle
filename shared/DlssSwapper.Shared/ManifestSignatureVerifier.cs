using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DlssSwapper.Shared;

public static class ManifestSignatureVerifier
{
    public const string UpstreamPublicKeyPem =
        "-----BEGIN PUBLIC KEY-----\n" +
        "MHYwEAYHKoZIzj0CAQYFK4EEACIDYgAEcSgcfyHg+UcEumltWS+1QATGGaFgp2vZ\n" +
        "zfSQ/WQKMCHv5G+9yEhQLd3zzIAK2VydrBMS0HDswqbVftU0mt8rpFJUKxL1gx2w\n" +
        "DjitpMeCRfJB5ikrejWJeDAav/31Jq+1\n" +
        "-----END PUBLIC KEY-----";

    private static readonly Regex SignatureRegex = new(
        "\"manifest_signature_ecdsa\"\\s*:\\s*\"(?<manifest_signature_ecdsa>[^\"]*)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SignatureDateRegex = new(
        "\"manifest_signature_ecdsa_date\"\\s*:\\s*\"(?<date>[^\"]*)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool Verify(string manifestJson, string? publicKeyPem = null)
    {
        if (string.IsNullOrEmpty(manifestJson))
        {
            return false;
        }

        var matches = SignatureRegex.Matches(manifestJson);
        if (matches.Count != 1)
        {
            return false;
        }

        var group = matches[0].Groups["manifest_signature_ecdsa"];
        if (string.IsNullOrWhiteSpace(group.Value))
        {
            return false;
        }

        if (!TryUnescapeJsonString(group.Value, out var decodedSignature) ||
            string.IsNullOrWhiteSpace(decodedSignature))
        {
            return false;
        }

        try
        {
            var signatureBytes = Convert.FromBase64String(decodedSignature);
            var unsignedJson = manifestJson.Remove(group.Index, group.Length);
            var unsignedBytes = Encoding.UTF8.GetBytes(unsignedJson);

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem ?? UpstreamPublicKeyPem);
            return ecdsa.VerifyData(unsignedBytes, signatureBytes, HashAlgorithmName.SHA384);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    public static bool TryGetSignatureDate(string manifestJson, out DateTimeOffset signatureDate)
    {
        signatureDate = default;
        if (string.IsNullOrEmpty(manifestJson))
        {
            return false;
        }

        var matches = SignatureDateRegex.Matches(manifestJson);
        if (matches.Count != 1)
        {
            return false;
        }

        var rawDate = matches[0].Groups["date"].Value;
        if (string.IsNullOrWhiteSpace(rawDate) ||
            !TryUnescapeJsonString(rawDate, out var decodedDate) ||
            string.IsNullOrWhiteSpace(decodedDate))
        {
            return false;
        }

        return DateTimeOffset.TryParse(
            decodedDate,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out signatureDate);
    }

    public static string SignForTesting(string unsignedJsonWithEmptySignature, ECDsa key, bool escapePlusAsUnicode = false)
    {
        ArgumentNullException.ThrowIfNull(unsignedJsonWithEmptySignature);
        ArgumentNullException.ThrowIfNull(key);

        var matches = SignatureRegex.Matches(unsignedJsonWithEmptySignature);
        if (matches.Count != 1)
        {
            throw new ArgumentException("JSON must contain exactly one manifest_signature_ecdsa field.", nameof(unsignedJsonWithEmptySignature));
        }

        var group = matches[0].Groups["manifest_signature_ecdsa"];
        if (group.Length != 0)
        {
            throw new ArgumentException("The manifest_signature_ecdsa field must be empty before signing.", nameof(unsignedJsonWithEmptySignature));
        }

        var unsignedBytes = Encoding.UTF8.GetBytes(unsignedJsonWithEmptySignature);
        var signature = Convert.ToBase64String(key.SignData(unsignedBytes, HashAlgorithmName.SHA384));
        if (escapePlusAsUnicode)
        {
            signature = signature.Replace("+", "\\u002B", StringComparison.Ordinal);
        }

        return unsignedJsonWithEmptySignature.Insert(group.Index, signature);
    }

    private static bool TryUnescapeJsonString(string rawValue, [NotNullWhen(true)] out string? value)
    {
        value = null;
        try
        {
            value = JsonSerializer.Deserialize<string>($"\"{rawValue}\"");
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
