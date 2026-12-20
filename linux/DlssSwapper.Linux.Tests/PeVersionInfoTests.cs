using System.Buffers.Binary;
using System.Text;
using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class PeVersionInfoTests
{
    [Fact]
    public void Read_Pe32AndPe32Plus_VersionStringsDebugAndBounds()
    {
        foreach (var pe64 in new[] { false, true })
        {
            var debugData = Fixture(pe64, isDebug: true);
            var debugInfo = PeVersionInfo.Read(new MemoryStream(debugData));
            Assert.Equal("310,9,1,0", debugInfo.FileVersion);
            Assert.Equal(310, debugInfo.FileMajorPart);
            Assert.Equal(9, debugInfo.FileMinorPart);
            Assert.Equal(1, debugInfo.FileBuildPart);
            Assert.Equal(0, debugInfo.FilePrivatePart);
            Assert.True(debugInfo.IsDebug);
            Assert.Equal("NVIDIA DLSS", debugInfo.ProductName);
            Assert.Equal("Unicode Δ description", debugInfo.FileDescription);
            Assert.Equal("fixture.dll", debugInfo.InternalName);
            Assert.Equal("original.dll", debugInfo.OriginalFilename);
            Assert.Equal(Fixture(pe64, isDebug: true), debugData);

            var releaseData = Fixture(pe64, isDebug: false);
            var releaseInfo = PeVersionInfo.Read(new MemoryStream(releaseData));
            Assert.Equal("310,9,1,0", releaseInfo.FileVersion);
            Assert.False(releaseInfo.IsDebug);

            var fixedOnly = Fixture(pe64, strings: false, isDebug: false);
            var fixedInfo = PeVersionInfo.Read(new MemoryStream(fixedOnly));
            Assert.Equal("310.9.1.0", fixedInfo.FileVersion);
            Assert.False(fixedInfo.IsDebug);

            foreach (var offset in new[] { 512 + 20, 512 + 44, 512 + 76 })
            {
                var broken = debugData.ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(broken.AsSpan(offset), uint.MaxValue);
                Assert.Null(PeVersionInfo.Read(new MemoryStream(broken)).FileVersion);
            }

            var truncatedBlock = debugData.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(truncatedBlock.AsSpan(640), ushort.MaxValue);
            Assert.Null(PeVersionInfo.Read(new MemoryStream(truncatedBlock)).FileVersion);

            var noResource = debugData.ToArray();
            noResource.AsSpan(152 + (pe64 ? 128 : 112), 8).Clear();
            Assert.Null(PeVersionInfo.Read(new MemoryStream(noResource)).FileVersion);
        }

        foreach (var bytes in new[] { Array.Empty<byte>(), new byte[] { 1, 2, 3 }, Fixture(true)[..200] })
        {
            Assert.Null(PeVersionInfo.Read(new MemoryStream(bytes)).FileVersion);
        }
    }

    [Fact]
    public void Read_RootBlockWithTextType1_StillParsesFixedVersionInfo()
    {
        var data = Fixture(pe64: true, rootTypeOne: true, isDebug: true);
        var info = PeVersionInfo.Read(new MemoryStream(data));
        Assert.Equal(310, info.FileMajorPart);
        Assert.Equal(9, info.FileMinorPart);
        Assert.Equal(1, info.FileBuildPart);
        Assert.True(info.IsDebug);
        Assert.Equal("NVIDIA DLSS", info.ProductName);
    }

    [Fact]
    public void Read_EmbeddedNullTerminator_TruncatesStringValues()
    {
        var data = Fixture(pe64: true, stringOverrides:
        [
            ("FileVersion", "310.9.1.0\0TRAILING"),
            ("ProductName", "NVIDIA DLSS\0EXTRA"),
            ("FileDescription", "Desc\0Ignored"),
            ("InternalName", "fixture.dll"),
            ("OriginalFilename", "original.dll"),
        ]);
        var info = PeVersionInfo.Read(new MemoryStream(data));
        Assert.Equal("310.9.1.0", info.FileVersion);
        Assert.Equal("NVIDIA DLSS", info.ProductName);
        Assert.Equal("Desc", info.FileDescription);
    }

    [Fact]
    public void Read_VarFileInfoTranslation_SelectsPreferredLanguageTable()
    {
        var fixedInfo = BuildFixedInfo(isDebug: false);
        var enStrings = new[]
        {
            ("FileVersion", "1.0.0.0"),
            ("ProductName", "English Product"),
        }.Select(pair => Block(pair.Item1, Text(pair.Item2), true)).ToArray();
        var frStrings = new[]
        {
            ("FileVersion", "2.3.4.5"),
            ("ProductName", "Produit Français"),
        }.Select(pair => Block(pair.Item1, Text(pair.Item2), true)).ToArray();

        var translationValue = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(translationValue.AsSpan(0), 0x040c);
        BinaryPrimitives.WriteUInt16LittleEndian(translationValue.AsSpan(2), 0x04b0);
        BinaryPrimitives.WriteUInt16LittleEndian(translationValue.AsSpan(4), 0x0409);
        BinaryPrimitives.WriteUInt16LittleEndian(translationValue.AsSpan(6), 0x04b0);

        var payload = Block(
            "VS_VERSION_INFO",
            fixedInfo,
            false,
            Block("StringFileInfo", [], true,
                Block("040904b0", [], true, enStrings),
                Block("040c04b0", [], true, frStrings)),
            Block("VarFileInfo", [], true,
                Block("Translation", translationValue, false)));

        var data = BuildPeWithVersionPayload(pe64: true, payload);
        var info = PeVersionInfo.Read(new MemoryStream(data));
        Assert.Equal("2.3.4.5", info.FileVersion);
        Assert.Equal("Produit Français", info.ProductName);
    }

    [Fact]
    public void Read_LargeResourceSectionOver16MiB_Succeeds()
    {
        const int rsrcSize = 17 * 1024 * 1024;
        var data = Fixture(pe64: true, isDebug: false, rsrcSectionSize: rsrcSize);
        var info = PeVersionInfo.Read(new MemoryStream(data));
        Assert.Equal("310,9,1,0", info.FileVersion);
        Assert.Equal("NVIDIA DLSS", info.ProductName);
    }

    [Fact]
    public void Read_NamedTypeWithHighBitMatchingVersionId_DoesNotCollide()
    {
        var data = Fixture(pe64: true);
        // Set high bit (named entry) on root RT_VERSION entry (id 16 -> 0x80000010).
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(528), 0x80000010u);
        var info = PeVersionInfo.Read(new MemoryStream(data));
        Assert.Null(info.FileVersion);
    }

    [Fact]
    public void PeIconReader_TruncatedOrUnmappedRva_ThrowsInvalidDataException()
    {
        var pe = TestSupport.CreateIconPeFixture();

        // Unmapped RVA in resource table directory entry.
        var unmappedData = pe.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(unmappedData.AsSpan(512 + 128), 0x00100000u);
        Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(new MemoryStream(unmappedData)));

        // RVA pointing at int.MaxValue.
        var maxRva = pe.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(maxRva.AsSpan(512 + 128), int.MaxValue);
        Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(new MemoryStream(maxRva)));

        // Truncated icon payload extending past section end.
        var truncatedPayload = pe.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(truncatedPayload.AsSpan(512 + 132), 2048u);
        Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(new MemoryStream(truncatedPayload)));

        // Unmapped ResourceTableDirectory RVA.
        var unmappedDir = pe.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(unmappedDir.AsSpan(0x98 + 112), 0x00200000u);
        Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(new MemoryStream(unmappedDir)));
    }

    [Fact]
    public void PeIconReader_IntMinValue_DoesNotCollideWithNamedGroupEntry()
    {
        var pe = TestSupport.CreateIconPeFixture(named: true);
        // Set rawName to 0x80000000 (named entry with offset 0) on RT_GROUP_ICON entry.
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(512 + 96), 0x80000000u);
        Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(new MemoryStream(pe), int.MinValue));
    }

    [Fact]
    public void PeIconReader_PaddedRtIcon_ExtractsExactBytesInRes()
    {
        var pe = TestSupport.CreateIconPeFixture();
        var originalPngLength = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(512 + 132));
        // Pad RT_ICON data entry length beyond GRPICONDIRENTRY.dwBytesInRes.
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(512 + 132), originalPngLength + 16);

        var ico = PeIconReader.Extract(new MemoryStream(pe));
        Assert.Equal(22 + (int)originalPngLength, ico.Length);
        Assert.Equal(originalPngLength, BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(14)));
    }

    private static byte[] Text(string value) => Encoding.Unicode.GetBytes(value + '\0');

    private static byte[] BuildFixedInfo(bool isDebug)
    {
        var fixedInfo = new byte[52];
        void Fixed(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(offset), value);
        Fixed(0, 0xfeef04bd);
        Fixed(4, 0x10000);
        Fixed(8, (310u << 16) | 9);
        Fixed(12, 1u << 16);
        Fixed(24, 1);
        Fixed(28, isDebug ? 1u : 0u);
        Fixed(32, 0x00040004);
        return fixedInfo;
    }

    private static byte[] Fixture(
        bool pe64,
        bool strings = true,
        bool isDebug = true,
        bool rootTypeOne = false,
        (string Key, string Value)[]? stringOverrides = null,
        int rsrcSectionSize = 1536)
    {
        var fixedInfo = BuildFixedInfo(isDebug);
        var pairs = stringOverrides ??
        [
            ("FileVersion", "310,9,1,0"),
            ("ProductName", "NVIDIA DLSS"),
            ("FileDescription", "Unicode Δ description"),
            ("InternalName", "fixture.dll"),
            ("OriginalFilename", "original.dll"),
        ];
        var stringBlocks = pairs.Select(pair => Block(pair.Key, Text(pair.Value), true)).ToArray();
        var payload = Block("VS_VERSION_INFO", fixedInfo, false, strings
            ? [Block("StringFileInfo", [], true, Block("040904b0", [], true, stringBlocks))] : []);
        if (rootTypeOne)
        {
            // Force wType == 1 on root VS_VERSION_INFO while keeping byte-sized wValueLength (52).
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), 1);
        }

        return BuildPeWithVersionPayload(pe64, payload, rsrcSectionSize);
    }

    private static byte[] BuildPeWithVersionPayload(bool pe64, byte[] payload, int rsrcSectionSize = 1536)
    {
        var data = new byte[512 + Math.Max(1536, rsrcSectionSize)];
        void U16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
        U16(0, 0x5a4d); U32(60, 128); U32(128, 0x4550);
        U16(132, pe64 ? (ushort)0x8664 : (ushort)0x14c); U16(134, 1);
        U16(148, pe64 ? (ushort)240 : (ushort)224); U16(150, 0x2022);
        const int optional = 152;
        var imageSize = (uint)(4096 + ((rsrcSectionSize + 4095) & ~4095));
        U16(optional, pe64 ? (ushort)0x20b : (ushort)0x10b); U32(optional + 32, 4096); U32(optional + 36, 512);
        U32(optional + 56, imageSize); U32(optional + 60, 512); U32(optional + (pe64 ? 108 : 92), 16);
        U32(optional + (pe64 ? 128 : 112), 4096); U32(optional + (pe64 ? 132 : 116), (uint)rsrcSectionSize);
        var section = optional + (pe64 ? 240 : 224);
        ".rsrc"u8.CopyTo(data.AsSpan(section));
        U32(section + 8, (uint)rsrcSectionSize);
        U32(section + 12, 4096);
        U32(section + 16, (uint)rsrcSectionSize);
        U32(section + 20, 512);
        U32(section + 36, 0x40000040);
        U16(526, 1); U32(528, 16); U32(532, 0x80000018);
        U16(550, 1); U32(552, 1); U32(556, 0x80000030);
        U16(574, 1); U32(576, 1033); U32(580, 72);
        U32(584, 4096 + 128); U32(588, (uint)payload.Length);
        payload.CopyTo(data, 640);
        return data;
    }

    private static byte[] Block(string key, byte[] value, bool text, params byte[][] children)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, true);
        writer.Write((ushort)0);
        writer.Write((ushort)(text ? value.Length / 2 : value.Length));
        writer.Write((ushort)(text ? 1 : 0));
        writer.Write(Encoding.Unicode.GetBytes(key + '\0'));
        void Align() { while (stream.Position % 4 != 0) writer.Write((byte)0); }
        Align();
        writer.Write(value);
        foreach (var child in children) { Align(); writer.Write(child); }
        var result = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)result.Length);
        return result;
    }
}
