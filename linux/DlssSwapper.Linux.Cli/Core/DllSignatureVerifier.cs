using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record DllSignatureResult(bool IsValid, string Message);

public interface IDllSignatureVerifier
{
    Task<DllSignatureResult> VerifyAsync(string path, CancellationToken token);
}

/// <summary>Authenticode verification using explicitly packaged tools and code-signing roots.</summary>
public sealed class DllSignatureVerifier(string? executable = null, string? signerRoots = null,
    string? timestampRoots = null, Translations? translations = null) : IDllSignatureVerifier
{
    private const int MaxCapturedChars = 4096;
    private const int MaxSnippetChars = 240;

    private string T(string key, string fallback, params object?[] args) => translations?.Format(key, fallback, args) ?? string.Format(fallback, args);

    public async Task<DllSignatureResult> VerifyAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var tool = executable ?? Path.Combine(AppContext.BaseDirectory, "tools", "osslsigncode");
        var signer = signerRoots ?? Path.Combine(AppContext.BaseDirectory, "trust", "code-signing.pem");
        var timestamp = timestampRoots ?? Path.Combine(AppContext.BaseDirectory, "trust", "timestamp-signing.pem");
        if (!File.Exists(tool) || !File.Exists(signer) || !File.Exists(timestamp))
            return new(false, T("Linux_VerifierMissing", "Signature verification is unavailable: the verifier or code-signing certificates are missing."));
        if (!Path.IsPathFullyQualified(tool) || !Path.IsPathFullyQualified(signer) || !Path.IsPathFullyQualified(timestamp))
            return new(false, T("Linux_VerifierPaths", "Signature verifier paths must be absolute."));

        var fullTarget = Path.GetFullPath(path);
        var ldLibraryPath = executable is null ? Path.Combine(AppContext.BaseDirectory, "tools", "lib") : null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        var primary = await RunOnceAsync(tool, signer, timestamp, fullTarget, ldLibraryPath, timeout.Token, token).ConfigureAwait(false);
        if (primary.IsValid)
        {
            return new(true, T("Linux_VerifierValid", "Embedded signature verified."));
        }

        if (executable is null && primary.NeedsSystemFallback)
        {
            var systemTool = FindSystemVerifier();
            if (systemTool is not null)
            {
                var fallback = await RunOnceAsync(systemTool, signer, timestamp, fullTarget, null, timeout.Token, token).ConfigureAwait(false);
                if (fallback.IsValid)
                {
                    return new(true, T("Linux_VerifierValid", "Embedded signature verified."));
                }

                return new(false, fallback.TimedOut
                    ? T("Linux_VerifierTimeout", "Signature verification timed out. The DLL was not verified.")
                    : fallback.StartError is not null
                        ? T("Linux_VerifierFailed", "Signature verification failed: {0}", fallback.StartError)
                        : FormatInvalid(fallback.Snippet));
            }

            var detail = FormatDetailSuffix(primary.Snippet ?? primary.StartError);
            return new(false, T(
                "Linux_VerifierGlibcIncompatible",
                "Signature verification failed because the bundled verifier is incompatible with this system's glibc and no system 'osslsigncode' was found on PATH. Install the 'osslsigncode' package to verify DLL signatures.{0}",
                detail));
        }

        if (primary.TimedOut)
        {
            return new(false, T("Linux_VerifierTimeout", "Signature verification timed out. The DLL was not verified."));
        }

        if (primary.StartError is not null)
        {
            return new(false, T("Linux_VerifierFailed", "Signature verification failed: {0}", primary.StartError));
        }

        return new(false, FormatInvalid(primary.Snippet));
    }

    private string FormatInvalid(string? snippet) =>
        T("Linux_VerifierInvalid", "The DLL signature or its certificate chain could not be verified.")
        + FormatDetailSuffix(snippet);

    private static string FormatDetailSuffix(string? snippet) =>
        string.IsNullOrWhiteSpace(snippet) ? string.Empty : $" ({snippet})";

    private sealed record VerifierRunOutcome(bool IsValid, bool NeedsSystemFallback, bool TimedOut, string? Snippet, string? StartError);

    private static async Task<VerifierRunOutcome> RunOnceAsync(
        string tool,
        string signer,
        string timestamp,
        string fullTarget,
        string? ldLibraryPath,
        CancellationToken timeoutToken,
        CancellationToken callerToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = tool,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        };
        // Only the packaged child uses these libraries; never alter the app or
        // host environment, or an explicitly supplied/system verifier's configuration.
        if (ldLibraryPath is not null)
        {
            process.StartInfo.Environment["LD_LIBRARY_PATH"] = ldLibraryPath;
        }

        foreach (var argument in new[] { "verify", "-CAfile", signer, "-TSA-CAfile", timestamp, "-ignore-crl", "-in", fullTarget })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        try
        {
            if (!process.Start())
            {
                return new(false, false, false, null, "Could not start the signature verifier.");
            }

            var stdoutTask = DrainAsync(process.StandardOutput);
            var stderrTask = DrainAsync(process.StandardError);
            try
            {
                await process.WaitForExitAsync(timeoutToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Process exited between the check and Kill.
                }

                await process.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                callerToken.ThrowIfCancellationRequested();
                return new(false, false, true, null, null);
            }

            var results = await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            var stdout = results[0];
            var stderr = results[1];
            if (process.ExitCode == 0)
            {
                return new(true, false, false, null, null);
            }

            var needsFallback = process.ExitCode == 127
                || stderr.Contains("GLIBC_", StringComparison.Ordinal);
            var snippet = SanitizeSnippet(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
            return new(false, needsFallback, false, snippet, null);
        }
        catch (Win32Exception error)
        {
            var isExecFormatError = !OperatingSystem.IsWindows() && error.NativeErrorCode == 8;
            return new(false, isExecFormatError, false, null, SanitizeSnippet(error.Message));
        }
        catch (IOException error)
        {
            return new(false, false, false, null, SanitizeSnippet(error.Message));
        }
    }

    private static string? FindSystemVerifier()
    {
        var fileName = OperatingSystem.IsWindows() ? "osslsigncode.exe" : "osslsigncode";
        var searchPath = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(searchPath))
        {
            return null;
        }

        foreach (var directory in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, fileName);
            try
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }

                if (!OperatingSystem.IsWindows()
                    && (File.GetUnixFileMode(candidate) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
                {
                    continue;
                }

                return candidate;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Ignore unreadable PATH entries and continue probing.
            }
        }

        return null;
    }

    private static async Task<string> DrainAsync(StreamReader reader)
    {
        // Retain at most 4 KiB per stream while draining the remainder so pipes never stall.
        var captured = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            if (captured.Length < MaxCapturedChars)
            {
                captured.Append(buffer, 0, Math.Min(count, MaxCapturedChars - captured.Length));
            }
        }

        return captured.ToString();
    }

    private static string? SanitizeSnippet(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(text.Length, MaxSnippetChars));
        var pendingSpace = false;
        foreach (var ch in text)
        {
            var isWhitespaceOrControl = char.IsWhiteSpace(ch) || char.IsControl(ch);
            if (isWhitespaceOrControl)
            {
                if (builder.Length > 0)
                {
                    pendingSpace = true;
                }
                continue;
            }

            if (pendingSpace)
            {
                if (builder.Length >= MaxSnippetChars)
                {
                    break;
                }
                builder.Append(' ');
                pendingSpace = false;
            }

            if (builder.Length >= MaxSnippetChars)
            {
                break;
            }

            builder.Append(ch);
        }

        return builder.Length == 0 ? null : builder.ToString();
    }
}
