using System.Diagnostics;
using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

[Collection("ProcessState")]
public sealed class SignatureVerifierTests
{
    [Fact]
    public async Task ExplicitScript_PassesIgnoreCrlAndHandlesExitCodes()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var temporary = new TemporaryDirectory("lle-sig-script-");
        var signer = Path.Combine(temporary.Path, "signer.pem");
        var timestamp = Path.Combine(temporary.Path, "timestamp.pem");
        var target = Path.Combine(temporary.Path, "target.dll");
        var argsLog = Path.Combine(temporary.Path, "args.log");
        File.WriteAllText(signer, "dummy");
        File.WriteAllText(timestamp, "dummy");
        File.WriteAllBytes(target, StreamlineSafetyTests.DllBytes("unsigned"));

        var okScript = WriteExecutableScript(
            Path.Combine(temporary.Path, "ok.sh"),
            $"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{EscapeSingleQuotes(argsLog)}'\nexit 0\n");
        var okResult = await new DllSignatureVerifier(okScript, signer, timestamp).VerifyAsync(target, CancellationToken.None);
        Assert.True(okResult.IsValid, okResult.Message);
        var recordedArgs = File.ReadAllLines(argsLog);
        Assert.Contains("-ignore-crl", recordedArgs);

        var failScript = WriteExecutableScript(
            Path.Combine(temporary.Path, "fail.sh"),
            "#!/bin/sh\necho 'Signature verification failed: bad chain' >&2\nexit 1\n");
        var failResult = await new DllSignatureVerifier(failScript, signer, timestamp).VerifyAsync(target, CancellationToken.None);
        Assert.False(failResult.IsValid);
        Assert.Contains("bad chain", failResult.Message, StringComparison.Ordinal);

        var exit127Script = WriteExecutableScript(
            Path.Combine(temporary.Path, "exit127.sh"),
            "#!/bin/sh\necho 'GLIBC_2.99 not found' >&2\nexit 127\n");
        var exit127Result = await new DllSignatureVerifier(exit127Script, signer, timestamp).VerifyAsync(target, CancellationToken.None);
        Assert.False(exit127Result.IsValid);
        Assert.Contains("GLIBC_2.99", exit127Result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BundledFallback_Exit127AndGlibcErrorsFallbackToPathOsslsigncode()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var temporary = new TemporaryDirectory("lle-sig-fallback-");
        var isolatedAppDir = CreateIsolatedWorkerDirectory(temporary.Path);
        var toolsDir = Directory.CreateDirectory(Path.Combine(isolatedAppDir, "tools")).FullName;
        var trustDir = Directory.CreateDirectory(Path.Combine(isolatedAppDir, "trust")).FullName;
        var pathDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "bin")).FullName;
        var emptyPathDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "empty-bin")).FullName;
        var target = Path.Combine(temporary.Path, "target.dll");
        File.WriteAllText(Path.Combine(trustDir, "code-signing.pem"), "dummy");
        File.WriteAllText(Path.Combine(trustDir, "timestamp-signing.pem"), "dummy");
        File.WriteAllBytes(target, StreamlineSafetyTests.DllBytes("unsigned"));

        var bundledTool = Path.Combine(toolsDir, "osslsigncode");
        var systemArgsLog = Path.Combine(temporary.Path, "system-args.log");
        WriteExecutableScript(
            Path.Combine(pathDir, "osslsigncode"),
            $"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{EscapeSingleQuotes(systemArgsLog)}'\nexit 0\n");

        // Case 1: exit 127 falls back to PATH osslsigncode.
        WriteExecutableScript(bundledTool, "#!/bin/sh\necho 'missing shared library' >&2\nexit 127\n");
        var exit127Outcome = await RunIsolatedVerifierAsync(isolatedAppDir, target, pathDir);
        Assert.True(exit127Outcome.IsValid, exit127Outcome.Message);
        Assert.Contains("-ignore-crl", File.ReadAllLines(systemArgsLog));

        // Case 2: GLIBC_ error with exit 1 falls back to PATH osslsigncode.
        File.Delete(systemArgsLog);
        WriteExecutableScript(bundledTool, "#!/bin/sh\necho 'version GLIBC_2.38 not found' >&2\nexit 1\n");
        var glibcFallbackOutcome = await RunIsolatedVerifierAsync(isolatedAppDir, target, pathDir);
        Assert.True(glibcFallbackOutcome.IsValid, glibcFallbackOutcome.Message);
        Assert.Contains("-ignore-crl", File.ReadAllLines(systemArgsLog));

        // Case 3: GLIBC_ error with no system osslsigncode on PATH reports glibc incompatibility.
        var noFallbackOutcome = await RunIsolatedVerifierAsync(isolatedAppDir, target, emptyPathDir);
        Assert.False(noFallbackOutcome.IsValid);
        Assert.Contains("glibc", noFallbackOutcome.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("osslsigncode", noFallbackOutcome.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RealBundledOsslsigncode_RunsAgainstUnsignedSyntheticPeOnLinux()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var temporary = new TemporaryDirectory("lle-sig-real-");
        var target = Path.Combine(temporary.Path, "unsigned.dll");
        File.WriteAllBytes(target, StreamlineSafetyTests.DllBytes("unsigned-real-check"));

        var result = await new DllSignatureVerifier().VerifyAsync(target, CancellationToken.None);
        Assert.False(result.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.DoesNotContain("unavailable", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("certificates are missing", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("incompatible with this system's glibc", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Permission denied", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("An error occurred trying to start process", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string WriteExecutableScript(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        return path;
    }

    private static string EscapeSingleQuotes(string value) =>
        value.Replace("'", "'\"'\"'", StringComparison.Ordinal);

    private static string CreateIsolatedWorkerDirectory(string tempRoot)
    {
        var isolated = Directory.CreateDirectory(Path.Combine(tempRoot, "isolated-app")).FullName;
        var baseDir = AppContext.BaseDirectory;
        foreach (var file in Directory.EnumerateFiles(baseDir))
        {
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(isolated, name), overwrite: true);
        }

        return isolated;
    }

    private static async Task<DllSignatureResult> RunIsolatedVerifierAsync(string isolatedAppDir, string target, string pathEnv)
    {
        var start = TestSupport.CreateWorkerStartInfo(isolatedAppDir, "--verify-signature", target);
        start.Environment["PATH"] = pathEnv;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start isolated verifier worker.");
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        var parsed = JsonSerializer.Deserialize<DllSignatureResult>(stdout.Trim());
        return parsed ?? throw new InvalidOperationException($"Verifier worker returned invalid output (exit {process.ExitCode}): stdout='{stdout}' stderr='{stderr}'");
    }
}
