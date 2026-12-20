using System.Buffers.Binary;
using DLSS_Swapper.Data;
using DLSS_Swapper.Helpers;
using Xunit;

namespace DllRegistry.Tests;

public sealed class NgxIdentityTests
{
    static byte[] Header(ushort machine = 0x8664, ushort magic = 0x20b, bool dll = true)
    {
        var bytes = new byte[512];
        void Word(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value);
        Word(0, 0x5a4d);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3c), 0x80);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x80), 0x4550);
        Word(0x84, machine);
        Word(0x94, magic == 0x20b ? (ushort)240 : (ushort)224);
        Word(0x96, dll ? (ushort)0x2002 : (ushort)2);
        Word(0x98, magic);
        return bytes;
    }

    static bool Match(byte[] bytes, string? name, GameAssetType family)
    {
        using var stream = new MemoryStream(bytes);
        var result = NgxPayloadIdentity.Matches(stream, name, family);
        Assert.True(stream.CanRead);
        return result;
    }

    [Fact]
    public void Matches_ValidatesSupportedFamiliesAndRejectsWrongArchitectureOrPeShape()
    {
        var valid = Header();
        Assert.True(Match(valid, "NVIDIA Deep Learning SuperSampling", GameAssetType.DLSS));
        Assert.True(Match(valid, "NGX DL SuperSampling", GameAssetType.DLSS));
        Assert.True(Match(valid, "NVIDIA DLSS Ray Reconstruction", GameAssetType.DLSS_D));
        Assert.True(Match(valid, "NVIDIA DLSS-G MFGLW", GameAssetType.DLSS_G));

        Assert.False(Match(valid, "unrelated", GameAssetType.DLSS));
        Assert.False(Match(valid, null, GameAssetType.DLSS));
        Assert.False(Match(valid, "NVIDIA DLSS-G MFGLW", GameAssetType.DLSS));
        Assert.False(Match(valid, "NGX DL SuperSampling", GameAssetType.XeSS));
        Assert.False(Match(Header(0x14c, 0x10b), "NGX DL SuperSampling", GameAssetType.DLSS));
        Assert.False(Match(Header(0xaa64), "NGX DL SuperSampling", GameAssetType.DLSS));
        Assert.False(Match(Header(dll: false), "NGX DL SuperSampling", GameAssetType.DLSS));
        Assert.False(Match([1, 2, 3], "NGX DL SuperSampling", GameAssetType.DLSS));
    }
}
