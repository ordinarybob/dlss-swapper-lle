using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

[CollectionDefinition("ProcessState", DisableParallelization = true)]
public sealed class ProcessStateCollectionDefinition
{
}

internal static class TestSupport
{
    internal static StringComparer PathComparersForTests { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static DllCatalogEntry Candidate(DllType type, string version, string content) =>
        Candidate(type, version, Encoding.UTF8.GetBytes(content));

    internal static DllCatalogEntry Candidate(DllType type, string version, byte[] content)
    {
        var hash = Convert.ToHexString(MD5.HashData(content));
        return new DllCatalogEntry(
            type,
            version,
            1,
            hash,
            new string('0', 32),
            new Uri("https://example.invalid/candidate.zip"),
            content.Length,
            1,
            true,
            false);
    }

    internal static string WriteManifest(string directory, byte[] payload)
    {
        var hash = Convert.ToHexString(MD5.HashData(payload));
        var root = new Dictionary<string, object?>();
        foreach (var definition in DllTypes.All)
        {
            root[definition.ManifestKey] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["version"] = "1.0.0.0",
                    ["version_number"] = 1UL,
                    ["md5_hash"] = hash,
                    ["zip_md5_hash"] = new string('0', 32),
                    ["download_url"] = $"https://example.invalid/{definition.ManifestKey}.zip",
                    ["file_size"] = payload.Length,
                    ["zip_file_size"] = 1,
                    ["is_signature_valid"] = true,
                    ["is_dev_file"] = false,
                },
            };
        }

        var path = Path.Combine(directory, "manifest.json");
        File.WriteAllText(path, JsonSerializer.Serialize(root));
        return path;
    }

    internal static string HashOf(string content) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(content)));

    internal static string EscapeVdf(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal);

    internal static HttpResponseMessage JsonResponse(string json) =>
        new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    internal static HttpResponseMessage ImageResponse(byte[] bytes, string mediaType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content };
    }

    internal static void WriteZipEntry(ZipArchive archive, string name, string contents)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(contents);
    }

    internal static byte[] CreateIconPeFixture(bool pe64 = false, bool dib = false, bool named = false)
    {
        var data = new byte[1024];
        void W16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        void W32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
        W16(0, 0x5a4d); W32(0x3c, 0x80); W32(0x80, 0x4550);
        W16(0x84, pe64 ? (ushort)0x8664 : (ushort)0x14c); W16(0x86, 1); W16(0x94, pe64 ? (ushort)240 : (ushort)224); W16(0x96, 0x102);
        const int optional = 0x98;
        W16(optional, pe64 ? (ushort)0x20b : (ushort)0x10b); W32(optional + 32, 4096); W32(optional + 36, 512);
        W32(optional + 56, 8192); W32(optional + 60, 512); W32(optional + (pe64 ? 108 : 92), 16);
        W32(optional + (pe64 ? 128 : 112), 0x1000); W32(optional + (pe64 ? 132 : 116), 512);
        var section = optional + (pe64 ? 240 : 224);
        ".rsrc"u8.CopyTo(data.AsSpan(section)); W32(section + 8, 512); W32(section + 12, 4096);
        W32(section + 16, 512); W32(section + 20, 512); W32(section + 36, 0x40000040);
        void Entry(int offset, uint id, uint target) { W32(512 + offset, id); W32(516 + offset, target); }
        W16(512 + 14, 2); Entry(16, 3, 0x80000020); Entry(24, 14, 0x80000050);
        W16(512 + 32 + 14, 1); Entry(48, 1, 0x80000038);
        W16(512 + 56 + 14, 1); Entry(72, 1033, 128);
        W16(512 + 80 + 14, 1); Entry(96, 10, 0x80000068);
        if (named)
        {
            W16(512 + 80 + 12, 1); W16(512 + 80 + 14, 0); W32(512 + 96, 0x800000c8);
            W16(512 + 200, 4); Encoding.Unicode.GetBytes("MAIN").CopyTo(data, 512 + 202);
        }
        W16(512 + 104 + 14, 1); Entry(120, 1033, 144);
        using var fixtureBitmap = new SkiaSharp.SKBitmap(1, 1);
        fixtureBitmap.SetPixel(0, 0, SkiaSharp.SKColors.Red);
        using var fixturePng = fixtureBitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var png = fixturePng.ToArray();
        if (dib)
        {
            png = new byte[48];
            void D32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(png.AsSpan(offset), value);
            D32(0, 40); D32(4, 1); D32(8, 2); D32(20, 4);
            BinaryPrimitives.WriteUInt16LittleEndian(png.AsSpan(12), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(png.AsSpan(14), 32);
            png[42] = 255; png[43] = 255;
        }
        W32(512 + 128, 0x1180); W32(512 + 132, (uint)png.Length);
        W32(512 + 144, 0x1120); W32(512 + 148, 20);
        const int group = 0x320;
        W16(group + 2, 1); W16(group + 4, 1); data[group + 6] = 1; data[group + 7] = 1;
        W16(group + 10, 1); W16(group + 12, 32); W32(group + 14, (uint)png.Length); W16(group + 18, 1);
        png.CopyTo(data, 0x380);
        return data;
    }

    internal static ProcessStartInfo CreateWorkerStartInfo(
        string? workerDirectoryOverride = null,
        params string[] arguments)
    {
        var baseDir = AppContext.BaseDirectory;
        var workerDir = workerDirectoryOverride ?? baseDir;
        var workerDll = Path.Combine(workerDir, "DlssSwapper.Linux.StateWorker.dll");
        if (!File.Exists(workerDll))
        {
            throw new FileNotFoundException($"Missing state worker helper assembly: {workerDll}");
        }

        var processPath = Environment.ProcessPath;
        var dotnetHost = !string.IsNullOrEmpty(processPath)
            && Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? processPath
            : "dotnet";
        var start = new ProcessStartInfo(dotnetHost)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        var workerRuntimeConfig = Path.Combine(workerDir, "DlssSwapper.Linux.StateWorker.runtimeconfig.json");
        var workerDepsFile = Path.Combine(workerDir, "DlssSwapper.Linux.StateWorker.deps.json");
        if (File.Exists(workerRuntimeConfig) && File.Exists(workerDepsFile))
        {
            start.ArgumentList.Add(workerDll);
        }
        else
        {
            start.ArgumentList.Add("exec");
            var depsFile = Path.Combine(baseDir, "DlssSwapper.Linux.Tests.deps.json");
            var runtimeConfig = Path.Combine(baseDir, "DlssSwapper.Linux.Tests.runtimeconfig.json");
            start.ArgumentList.Add("--depsfile");
            start.ArgumentList.Add(depsFile);
            start.ArgumentList.Add("--runtimeconfig");
            start.ArgumentList.Add(runtimeConfig);
            start.ArgumentList.Add(workerDll);
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    internal TemporaryDirectory(string prefix = "dlss-swapper-linux-tests-")
    {
        Path = Directory.CreateDirectory(System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"{prefix}{Guid.NewGuid():N}")).FullName;
    }

    internal string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

internal sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
{
    internal int RequestCount { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequestCount++;
        var response = handler(request);
        response.RequestMessage ??= request;
        return Task.FromResult(response);
    }
}

internal sealed class RecordingArtworkProcessor : IArtworkImageProcessor
{
    internal int SaveCount { get; private set; }

    internal int MaximumWidth { get; private set; }

    internal int MaximumHeight { get; private set; }

    internal byte[] Source { get; private set; } = [];

    public async Task SavePortraitAsync(
        ReadOnlyMemory<byte> source,
        string destinationPath,
        int maximumWidth,
        int maximumHeight,
        CancellationToken cancellationToken)
    {
        SaveCount++;
        MaximumWidth = maximumWidth;
        MaximumHeight = maximumHeight;
        Source = source.ToArray();
        await File.WriteAllBytesAsync(destinationPath, Source, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class FixtureSignatureVerifier(bool valid, string message = "Fixture verifier result; not a cryptographic test.") : IDllSignatureVerifier
{
    public int CallCount { get; private set; }

    public Task<DllSignatureResult> VerifyAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CallCount++;
        return Task.FromResult(new DllSignatureResult(valid, message));
    }
}
