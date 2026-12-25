using System.Buffers.Binary;
using System.Text;
using DLSS_Swapper.Data.ManuallyAdded;
using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class ManualLaunchBehaviorTests
{
    [Fact]
    public void ValidateAndFindCandidates_PreserveBaselineBehavior()
    {
        var root = Directory.CreateTempSubdirectory("lle-launch-fixture-");
        try
        {
            var executable = Path.Combine(root.FullName, "My game.exe");
            File.WriteAllText(executable, "fixture, never executed");
            File.WriteAllText(Path.Combine(root.FullName, "setup.exe"), "fixture");
            var nested = Directory.CreateDirectory(Path.Combine(root.FullName, "Binaries"));
            File.WriteAllText(Path.Combine(nested.FullName, "Game.exe"), "fixture");

            var manifest = ManualLaunchManifest.Validate(executable, "--profile \"A B\"", "");
            Assert.Equal(executable, manifest.Executable);
            Assert.Equal(root.FullName, manifest.WorkingDirectory);
            Assert.Equal("--profile \"A B\"", manifest.Arguments);
            Assert.Equal(nested.FullName, ManualLaunchManifest.Validate(executable, "", nested.FullName).WorkingDirectory);

            var candidates = ManualLaunchManifest.FindCandidates(root.FullName);
            Assert.Equal(2, candidates.Count);
            Assert.Equal(executable, candidates[0].Path);

            var matching = Path.Combine(nested.FullName, "AlanWake2.exe");
            File.WriteAllText(matching, "fixture");
            File.WriteAllText(Path.Combine(root.FullName, "AlanWake2Helper.exe"), "fixture");
            Assert.Equal(matching, ManualLaunchManifest.FindCandidates(root.FullName, "Alan Wake 2")[0].Path);

            var deep = root.FullName;
            for (var i = 0; i < 8; i++)
            {
                deep = Directory.CreateDirectory(Path.Combine(deep, "nested")).FullName;
            }

            var learned = Path.Combine(deep, "Learned.exe");
            File.WriteAllText(learned, "fixture");
            Assert.Equal(learned, ManualLaunchManifest.FindCandidates(root.FullName, "Learned", [deep])[0].Path);

            var normalizerUsed = false;
            ManualLaunchManifest.FindCandidates(
                root.FullName,
                "Game",
                normalizeTitle: value =>
                {
                    normalizerUsed = true;
                    return value.ToLowerInvariant();
                });
            Assert.True(normalizerUsed);

            var partialRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "partial")).FullName;
            var citronRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "citron-test")).FullName;
            var citron = Path.Combine(citronRoot, "citron.exe");
            File.WriteAllText(citron, "fixture");
            File.WriteAllText(Path.Combine(citronRoot, "citron-cmd.exe"), "fixture");
            Assert.Equal(citron, ManualLaunchManifest.FindCandidates(citronRoot, "Unrelated game")[0].Path);

            var partialFolder = Directory.CreateDirectory(Path.Combine(partialRoot, "nested")).FullName;
            var partial = Path.Combine(partialFolder, "Wake-Win64-Shipping.exe");
            File.WriteAllText(partial, "fixture");
            File.WriteAllText(Path.Combine(partialRoot, "Launcher.exe"), "fixture");
            Assert.Equal(partial, ManualLaunchManifest.FindCandidates(partialRoot, "Alan Wake 2")[0].Path);

            var artbook = Directory.CreateDirectory(Path.Combine(partialRoot, "Digital ARTBOOK bonus")).FullName;
            var excludedPath = Path.Combine(artbook, "AlanWake2.exe");
            File.WriteAllText(excludedPath, "fixture");
            Assert.DoesNotContain(
                ManualLaunchManifest.FindCandidates(partialRoot, "Alan Wake 2", [artbook]),
                item => item.Path == excludedPath);
            Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(excludedPath, "", "", partialRoot));

            foreach (var name in new[] { "SampleGame.exe", "SampleGame-Alternate.exe", "SampleUtility.exe" })
            {
                var path = Path.Combine(partialRoot, name);
                File.WriteAllText(path, "fixture");
                Assert.False(ManualLaunchManifest.IsExcluded(path, partialRoot));
                Assert.Equal(path, ManualLaunchManifest.Validate(path, "", "", partialRoot).Executable);
                Assert.Contains(ManualLaunchManifest.FindCandidates(partialRoot), item => item.Path == path);
            }

            foreach (var invalid in new[] { "relative.exe", Path.Combine(root.FullName, "missing.exe"), Path.Combine(root.FullName, "file.dll") })
            {
                Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(invalid, "", ""));
            }

            Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(executable, "", Path.Combine(root.FullName, "missing")));
            Assert.Equal("fixture, never executed", File.ReadAllText(executable));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_RejectsNullOrWhitespaceExecutable(string? executable)
    {
        Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(executable!, "", ""));
    }

    [Fact]
    public void Validate_RejectsWindowsUncPathsAndNullArguments()
    {
        var root = Directory.CreateTempSubdirectory("lle-launch-sec-").FullName;
        try
        {
            var exe = Path.Combine(root, "game.exe");
            File.WriteAllBytes(exe, []);

            if (OperatingSystem.IsWindows())
            {
                Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(@"\\server\share\game.exe", "", ""));
                Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(@"\\?\UNC\server\share\game.exe", "", ""));
                Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(exe, "", @"\\server\share\workdir"));
                Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(exe, "", @"\\?\UNC\server\share\workdir"));
            }

            Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(exe, "arg\0injected", root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Validate_RejectsSymlinkedExecutable()
    {
        var root = Directory.CreateTempSubdirectory("lle-launch-symlink-").FullName;
        try
        {
            var realExe = Path.Combine(root, "real.exe");
            var linkExe = Path.Combine(root, "link.exe");
            File.WriteAllBytes(realExe, []);
            if (!SymlinkTestHelper.TryCreateFileSymlink(linkExe, realExe))
            {
                return;
            }

            Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(linkExe, "", root, root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void IsExcluded_UsesRootRelativeSegments()
    {
        var root = Directory.CreateTempSubdirectory("lle-artbook-root-").FullName;
        try
        {
            var installRoot = Directory.CreateDirectory(Path.Combine(root, "Artbook Games", "MyGame")).FullName;
            var mainExe = Path.Combine(installRoot, "game.exe");
            var nestedArtbookExe = Path.Combine(installRoot, "Artbook", "viewer.exe");

            Assert.False(ManualLaunchManifest.IsExcluded(mainExe, installRoot));
            Assert.True(ManualLaunchManifest.IsExcluded(nestedArtbookExe, installRoot));

            if (OperatingSystem.IsWindows())
            {
                Assert.False(ManualLaunchManifest.IsExcluded(@"D:\Artbook Games\MyGame\game.exe", @"D:\Artbook Games\MyGame"));
                Assert.True(ManualLaunchManifest.IsExcluded(@"D:\Artbook Games\MyGame\Artbook\viewer.exe", @"D:\Artbook Games\MyGame"));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PeVersionInfo_ReadsResourceMetadataAndSupportsNonWindowsManualLaunchRanking()
    {
        var peBytes = BuildMinimalPe64WithVersionInfo(
            productName: "Chrono Blade",
            fileDescription: "Chrono Blade Executable",
            originalFilename: "chronoblade.exe");

        using (var stream = new MemoryStream(peBytes))
        {
            var parsed = PeVersionInfo.Read(stream);
            Assert.Equal("1.2.3.4", parsed.FileVersion);
            Assert.Equal(1, parsed.FileMajorPart);
            Assert.Equal(2, parsed.FileMinorPart);
            Assert.Equal(3, parsed.FileBuildPart);
            Assert.Equal(4, parsed.FilePrivatePart);
            Assert.Equal("Chrono Blade", parsed.ProductName);
            Assert.Equal("Chrono Blade Executable", parsed.FileDescription);
            Assert.Equal("chronoblade.exe", parsed.OriginalFilename);
        }

        if (!OperatingSystem.IsWindows())
        {
            var root = Directory.CreateTempSubdirectory("lle-pe-launch-").FullName;
            try
            {
                var gameExe = Path.Combine(root, "cb7.exe");
                var noiseExe = Path.Combine(root, "other.exe");
                File.WriteAllBytes(gameExe, peBytes);
                File.WriteAllBytes(noiseExe, []);

                var fileInfo = PeVersionInfo.Read(gameExe);
                Assert.Equal("Chrono Blade", fileInfo.ProductName);

                var ranked = ManualLaunchManifest.FindCandidates(root, "Chrono Blade");
                Assert.NotEmpty(ranked);
                Assert.Equal(gameExe, ranked[0].Path);
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    static byte[] BuildMinimalPe64WithVersionInfo(string productName, string fileDescription, string originalFilename)
    {
        static byte[] Text(string value) => Encoding.Unicode.GetBytes(value + '\0');

        static byte[] Block(string key, byte[] value, bool text, params byte[][] children)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
            writer.Write((ushort)0);
            writer.Write((ushort)(text ? value.Length / 2 : value.Length));
            writer.Write((ushort)(text ? 1 : 0));
            writer.Write(Encoding.Unicode.GetBytes(key + '\0'));
            while (stream.Position % 4 != 0) writer.Write((byte)0);
            writer.Write(value);
            foreach (var child in children)
            {
                while (stream.Position % 4 != 0) writer.Write((byte)0);
                writer.Write(child);
            }

            var result = stream.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)result.Length);
            return result;
        }

        var fixedInfo = new byte[52];
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(0), 0xfeef04bd);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(8), (1u << 16) | 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(12), (3u << 16) | 4u);

        var stringBlocks = new[]
        {
            ("FileVersion", "1.2.3.4"),
            ("ProductName", productName),
            ("FileDescription", fileDescription),
            ("OriginalFilename", originalFilename),
        }
            .Select(pair => Block(pair.Item1, Text(pair.Item2), text: true))
            .ToArray();

        var payload = Block(
            "VS_VERSION_INFO",
            fixedInfo,
            text: false,
            Block("StringFileInfo", [], text: true, Block("040904b0", [], text: true, stringBlocks)));

        var data = new byte[2048];
        void U16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

        U16(0, 0x5a4d);
        U32(60, 128);
        U32(128, 0x4550);
        U16(132, 0x8664);
        U16(134, 1);
        U16(148, 240);
        U16(150, 0x0022);
        const int optional = 152;
        U16(optional, 0x20b);
        U32(optional + 32, 4096);
        U32(optional + 36, 512);
        U32(optional + 56, 8192);
        U32(optional + 60, 512);
        U32(optional + 108, 16);
        U32(optional + 128, 4096);
        U32(optional + 132, 1536);

        const int section = optional + 240;
        ".rsrc"u8.CopyTo(data.AsSpan(section));
        U32(section + 8, 1536);
        U32(section + 12, 4096);
        U32(section + 16, 1536);
        U32(section + 20, 512);
        U32(section + 36, 0x40000040);

        U16(526, 1);
        U32(528, 16);
        U32(532, 0x80000018);
        U16(550, 1);
        U32(552, 1);
        U32(556, 0x80000030);
        U16(574, 1);
        U32(576, 1033);
        U32(580, 72);
        U32(584, 4096 + 128);
        U32(588, (uint)payload.Length);
        payload.CopyTo(data, 640);
        return data;
    }
}
