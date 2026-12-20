using System.IO.Compression;
using System.Text;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class DllImportSourcesTests
{
    [Fact]
    public async Task ZipStreaming_CaseInsensitiveIsolationCancellationAndMetadata()
    {
        var root = Directory.CreateTempSubdirectory("lle-import-sources-");
        try
        {
            var zip = Path.Combine(root.FullName, "inputs.ZIP");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "nested/LIBXESS.DLL", "../nvngx_dlss.dll", "broken.dll" })
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                    writer.Write(name);
                }
            }

            var names = new List<string>();
            var results = await DllImportSources.ReadAsync([zip], async (name, stream, token) =>
            {
                names.Add(name);
                if (name == "broken.dll") throw new IOException("fixture rejection");
                using var reader = new StreamReader(stream);
                await reader.ReadToEndAsync(token);
                return "accepted fixture";
            }, default);
            Assert.Equal(3, results.Count);
            Assert.Equal(2, results.Count(result => result.Success));
            Assert.Contains("LIBXESS.DLL", names);
            Assert.Contains("nvngx_dlss.dll", names);
            Assert.Single(Directory.GetFiles(root.FullName));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var summary = DllImportSources.Describe(results);
            Assert.Contains("2 succeeded", summary, StringComparison.Ordinal);
            Assert.Contains("1 failed", summary, StringComparison.Ordinal);
            Assert.Contains("fixture rejection", summary, StringComparison.Ordinal);
            var stopped = await DllImportSources.ReadAsync([zip], (_, _, _) => throw new InvalidOperationException("must not import"), cancelled.Token);
            Assert.False(Assert.Single(stopped).Success);
            var language = new Translations("en-US");
            ((Dictionary<string, string>)language.Values)["Linux_ImportCancelled"] = "IMPORT CANCELLED";
            var localizedStop = await DllImportSources.ReadAsync([zip], (_, _, _) => throw new InvalidOperationException("must not import"), cancelled.Token, language);
            var localizedResult = Assert.Single(localizedStop);
            Assert.False(localizedResult.Success);
            Assert.Equal("IMPORT CANCELLED", localizedResult.Message);
            Assert.Equal(zip, localizedResult.Source);
            var missing = await DllImportSources.ReadAsync([Path.Combine(root.FullName, "missing.dll")], (_, _, _) => throw new InvalidOperationException("must not import"), default);
            Assert.False(Assert.Single(missing).Success);
            var path = typeof(DllImportSourcesTests).Assembly.Location;
            Assert.Equal(System.Diagnostics.FileVersionInfo.GetVersionInfo(path).IsDebug, DllImportMetadata.Read(path).IsDebug);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task ZipMetadataLimits_RejectCumulative2GiBAndNegativeOrOversizedEntryLengths()
    {
        using var temporary = new TemporaryDirectory("lle-zip-limits-");

        // Five entries each declaring 500 MB (< 512 MiB per-entry cap) sum to 2.5 GB (> 2 GiB archive cap).
        var cumulativeZip = Path.Combine(temporary.Path, "cumulative.zip");
        File.WriteAllBytes(cumulativeZip, BuildSyntheticZip(
            Enumerable.Range(0, 5).Select(i => ($"part{i}.dll", 500_000_000uL)).ToArray()));
        var cumulativeResult = Assert.Single(await DllImportSources.ReadAsync(
            [cumulativeZip],
            (_, _, _) => throw new InvalidOperationException("must not import"),
            CancellationToken.None));
        Assert.False(cumulativeResult.Success);
        Assert.Contains("size or entry limit", cumulativeResult.Message, StringComparison.OrdinalIgnoreCase);

        // Single entry with negative Zip64 uncompressed length (-1 -> 0xFFFFFFFFFFFFFFFF).
        var negativeZip = Path.Combine(temporary.Path, "negative.zip");
        File.WriteAllBytes(negativeZip, BuildSyntheticZip([("bad.dll", unchecked((ulong)-1L))], forceZip64: true));
        var negativeResult = Assert.Single(await DllImportSources.ReadAsync(
            [negativeZip],
            (_, _, _) => throw new InvalidOperationException("must not import"),
            CancellationToken.None));
        Assert.False(negativeResult.Success);
    }

    private static byte[] BuildSyntheticZip((string Name, ulong DeclaredUncompressedSize)[] entries, bool forceZip64 = false)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        var centralDirectory = new List<(string Name, uint Offset, ulong UncompressedSize)>();

        foreach (var (name, declaredSize) in entries)
        {
            var offset = (uint)ms.Position;
            var nameBytes = Encoding.ASCII.GetBytes(name);
            var useZip64 = forceZip64 || declaredSize > uint.MaxValue;
            writer.Write(0x04034b50u); // local file header
            writer.Write((ushort)(useZip64 ? 45 : 20));
            writer.Write((ushort)0); // flags
            writer.Write((ushort)0); // stored
            writer.Write((ushort)0); // mod time
            writer.Write((ushort)0); // mod date
            writer.Write(0u); // crc32
            writer.Write(0u); // compressed size
            writer.Write(useZip64 ? uint.MaxValue : (uint)declaredSize);
            writer.Write((ushort)nameBytes.Length);
            writer.Write((ushort)(useZip64 ? 20 : 0)); // extra length
            writer.Write(nameBytes);
            if (useZip64)
            {
                writer.Write((ushort)0x0001); // Zip64 extra id
                writer.Write((ushort)16);
                writer.Write(declaredSize);
                writer.Write(0uL); // compressed size
            }

            centralDirectory.Add((name, offset, declaredSize));
        }

        var cdOffset = (uint)ms.Position;
        foreach (var (name, offset, declaredSize) in centralDirectory)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name);
            var useZip64 = forceZip64 || declaredSize > uint.MaxValue;
            writer.Write(0x02014b50u); // central directory header
            writer.Write((ushort)(useZip64 ? 45 : 20));
            writer.Write((ushort)(useZip64 ? 45 : 20));
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(useZip64 ? uint.MaxValue : (uint)declaredSize);
            writer.Write((ushort)nameBytes.Length);
            writer.Write((ushort)(useZip64 ? 12 : 0));
            writer.Write((ushort)0); // comment len
            writer.Write((ushort)0); // disk number
            writer.Write((ushort)0); // internal attrs
            writer.Write(0u); // external attrs
            writer.Write(offset);
            writer.Write(nameBytes);
            if (useZip64)
            {
                writer.Write((ushort)0x0001);
                writer.Write((ushort)8);
                writer.Write(declaredSize);
            }
        }

        var cdSize = (uint)(ms.Position - cdOffset);
        writer.Write(0x06054b50u); // EOCD
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)centralDirectory.Count);
        writer.Write((ushort)centralDirectory.Count);
        writer.Write(cdSize);
        writer.Write(cdOffset);
        writer.Write((ushort)0);
        return ms.ToArray();
    }
}
