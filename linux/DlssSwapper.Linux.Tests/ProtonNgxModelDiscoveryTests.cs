using System.Buffers.Binary;
using System.Text;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ProtonNgxModelDiscoveryTests
{
    [Fact]
    public void DiscoverAll_FindsModelsAcrossSteamProtonWineAndBottles_AndSuppressesMissingNativeConfigWarning()
    {
        using var temp = new TemporaryDirectory("lle-proton-ngx-");

        // 1. Steam Proton compatdata layout
        var steamRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "SteamLibrary")).FullName;
        var protonModelsDir = Directory.CreateDirectory(Path.Combine(
            steamRoot, "steamapps", "compatdata", "1091500", "pfx", "drive_c",
            "ProgramData", "NVIDIA", "NGX", "models", "dlss", "versions", "20316672")).FullName;
        var protonModelPath = Path.Combine(protonModelsDir, "160_E658700.bin");
        File.WriteAllBytes(protonModelPath, BuildNgxPe64Dll("NVIDIA Deep Learning SuperSampling", "310.2.1.0"));

        // 2. Configured Wine prefix layout
        var winePrefix = Directory.CreateDirectory(Path.Combine(temp.Path, "wine-pfx")).FullName;
        var wineModelsDir = Directory.CreateDirectory(Path.Combine(
            winePrefix, "drive_c", "ProgramData", "NVIDIA", "NGX", "models", "dlssd")).FullName;
        var wineModelPath = Path.Combine(wineModelsDir, "nvngx_dlssd.dll");
        File.WriteAllBytes(wineModelPath, BuildNgxPe64Dll("NVIDIA DLSS Ray Reconstruction", "310.1.0.0"));

        // 3. Configured Bottles layout (parent containing a bottle directory)
        var bottlesRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "bottles")).FullName;
        var bottleModelsDir = Directory.CreateDirectory(Path.Combine(
            bottlesRoot, "GamingBottle", "drive_c", "ProgramData", "NVIDIA", "NGX", "models", "dlssg")).FullName;
        var bottleModelPath = Path.Combine(bottleModelsDir, "160_dlssg.bin");
        File.WriteAllBytes(bottleModelPath, BuildNgxPe64Dll("NVIDIA DLSS-G MFGLW", "310.3.0.0"));

        var state = new LinuxLibraryState
        {
            AdditionalSteamRoots = [steamRoot],
            ProviderWinePrefixes = [winePrefix],
            BottlesDirectories = [bottlesRoot],
        };
        var missingConfig = Path.Combine(temp.Path, "does-not-exist", "nvidia-ngx-conf.json");

        var result = NgxModelDiscovery.DiscoverAll(
            state,
            Array.Empty<SteamGame>(),
            [missingConfig],
            includeDefaultRoots: false,
            CancellationToken.None);

        Assert.NotNull(result.ModelsPath);
        Assert.Equal(3, result.Models.Count);
        Assert.Contains(result.Models, model =>
            TestSupport.PathComparersForTests.Equals(model.Path, protonModelPath)
            && model.Type == DllType.Dlss
            && model.Version == "310.2.1.0");
        Assert.Contains(result.Models, model =>
            TestSupport.PathComparersForTests.Equals(model.Path, wineModelPath)
            && model.Type == DllType.DlssRayReconstruction
            && model.Version == "310.1.0.0");
        Assert.Contains(result.Models, model =>
            TestSupport.PathComparersForTests.Equals(model.Path, bottleModelPath)
            && model.Type == DllType.DlssFrameGeneration
            && model.Version == "310.3.0.0");

        // Missing native config warning is suppressed when prefix directories exist.
        Assert.DoesNotContain(result.Warnings, warning =>
            warning.Contains("No NGX", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DiscoverAll_SkipsSymlinkedDirectoriesAndFiles()
    {
        using var temp = new TemporaryDirectory("lle-proton-ngx-links-");

        var steamRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "SteamRoot")).FullName;
        var realModelsDir = Directory.CreateDirectory(Path.Combine(
            steamRoot, "steamapps", "compatdata", "100", "pfx", "drive_c",
            "ProgramData", "NVIDIA", "NGX", "models")).FullName;
        var realModelPath = Path.Combine(realModelsDir, "real_dlss.bin");
        File.WriteAllBytes(realModelPath, BuildNgxPe64Dll("NVIDIA Deep Learning SuperSampling", "310.4.0.0"));

        var externalTargetDir = Directory.CreateDirectory(Path.Combine(temp.Path, "external-target")).FullName;
        var externalFile = Path.Combine(externalTargetDir, "linked_dlss.bin");
        File.WriteAllBytes(externalFile, BuildNgxPe64Dll("NVIDIA Deep Learning SuperSampling", "310.9.9.0"));

        var linkedSubDir = Path.Combine(realModelsDir, "linked-subdir");
        var linkedFile = Path.Combine(realModelsDir, "linked_file.bin");
        var linkedAppDir = Path.Combine(steamRoot, "steamapps", "compatdata", "200");
        var externalAppTarget = Directory.CreateDirectory(Path.Combine(
            temp.Path, "external-app", "pfx", "drive_c", "ProgramData", "NVIDIA", "NGX", "models")).FullName;
        File.WriteAllBytes(
            Path.Combine(externalAppTarget, "escape.bin"),
            BuildNgxPe64Dll("NVIDIA Deep Learning SuperSampling", "310.8.8.0"));

        try
        {
            Directory.CreateSymbolicLink(linkedSubDir, externalTargetDir);
            File.CreateSymbolicLink(linkedFile, externalFile);
            Directory.CreateSymbolicLink(linkedAppDir, Path.Combine(temp.Path, "external-app"));
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is UnauthorizedAccessException or IOException)
        {
            // Symlink creation on Windows without Developer Mode requires elevation; Linux CI always supports it.
            return;
        }

        var state = new LinuxLibraryState
        {
            AdditionalSteamRoots = [steamRoot],
        };

        var result = NgxModelDiscovery.DiscoverAll(
            state,
            Array.Empty<SteamGame>(),
            [Path.Combine(temp.Path, "missing.json")],
            includeDefaultRoots: false,
            CancellationToken.None);

        var discovered = Assert.Single(result.Models);
        Assert.Equal(realModelPath, discovered.Path, TestSupport.PathComparersForTests);
        Assert.DoesNotContain(result.Models, model => model.Version is "310.9.9.0" or "310.8.8.0");
    }

    internal static byte[] BuildNgxPe64Dll(string productName, string fileVersion)
    {
        var fixedInfo = new byte[52];
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(0), 0xfeef04bd);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(4), 0x10000);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(8), (310u << 16) | 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(12), 1u << 16);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(28), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(32), 0x00040004);

        var pairs = new (string Key, string Value)[]
        {
            ("FileVersion", fileVersion),
            ("ProductName", productName),
            ("FileDescription", productName),
            ("InternalName", "ngx_fixture.dll"),
            ("OriginalFilename", "ngx_fixture.dll"),
        };
        var stringBlocks = pairs
            .Select(pair => BuildVersionBlock(pair.Key, Encoding.Unicode.GetBytes(pair.Value + '\0'), isText: true))
            .ToArray();
        var payload = BuildVersionBlock(
            "VS_VERSION_INFO",
            fixedInfo,
            isText: false,
            BuildVersionBlock(
                "StringFileInfo",
                [],
                isText: true,
                BuildVersionBlock("040904b0", [], isText: true, stringBlocks)));

        const int rsrcSectionSize = 2048;
        var data = new byte[512 + rsrcSectionSize];
        void U16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

        U16(0, 0x5a4d);
        U32(60, 128);
        U32(128, 0x4550);
        U16(132, 0x8664); // AMD64
        U16(134, 1);      // 1 section
        U16(148, 240);    // PE32+ optional header size
        U16(150, 0x2022); // IMAGE_FILE_DLL | EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE
        const int optional = 152;
        U16(optional, 0x20b); // PE32+
        U32(optional + 32, 4096);
        U32(optional + 36, 512);
        U32(optional + 56, 8192);
        U32(optional + 60, 512);
        U32(optional + 108, 16);
        U32(optional + 128, 4096);
        U32(optional + 132, rsrcSectionSize);

        var section = optional + 240;
        ".rsrc"u8.CopyTo(data.AsSpan(section));
        U32(section + 8, rsrcSectionSize);
        U32(section + 12, 4096);
        U32(section + 16, rsrcSectionSize);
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

    private static byte[] BuildVersionBlock(string key, byte[] value, bool isText, params byte[][] children)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
        writer.Write((ushort)0);
        writer.Write((ushort)(isText ? value.Length / 2 : value.Length));
        writer.Write((ushort)(isText ? 1 : 0));
        writer.Write(Encoding.Unicode.GetBytes(key + '\0'));
        void Align()
        {
            while (stream.Position % 4 != 0)
            {
                writer.Write((byte)0);
            }
        }

        Align();
        writer.Write(value);
        foreach (var child in children)
        {
            Align();
            writer.Write(child);
        }

        var result = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)result.Length);
        return result;
    }
}
