using System.Text;
using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class UbisoftInstallStateReaderTests
{
    private static void WriteVarint(List<byte> output, ulong value)
    {
        while (value >= 0x80)
        {
            output.Add((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }

        output.Add((byte)value);
    }

    private static void WriteTag(List<byte> output, ulong fieldNumber, ulong wireType) =>
        WriteVarint(output, (fieldNumber << 3) | wireType);

    private static void WriteLengthDelimited(List<byte> output, ulong fieldNumber, ReadOnlySpan<byte> payload)
    {
        WriteTag(output, fieldNumber, 2);
        WriteVarint(output, (ulong)payload.Length);
        output.AddRange(payload);
    }

    [Fact]
    public void TryReadGameName_DecodesField22AmongOtherWireTypes()
    {
        var bytes = new List<byte>();
        WriteTag(bytes, 1, 0);
        WriteVarint(bytes, 150000);
        WriteTag(bytes, 2, 1);
        bytes.AddRange([1, 2, 3, 4, 5, 6, 7, 8]);
        WriteLengthDelimited(bytes, 3, [0xAA, 0xBB, 0xCC]);
        WriteTag(bytes, 4, 5);
        bytes.AddRange([9, 10, 11, 12]);
        WriteLengthDelimited(bytes, 22, Encoding.UTF8.GetBytes("  Assassin's Creed Shadows  "));
        WriteTag(bytes, 25, 0);
        WriteVarint(bytes, 1);

        Assert.Equal("Assassin's Creed Shadows", UbisoftInstallStateReader.TryReadGameName(bytes.ToArray()));
    }

    [Fact]
    public void TryReadGameName_DecodesUnicodeTitle()
    {
        const string title = "Café Racer: 日本語 Edition";
        var bytes = new List<byte>();
        WriteLengthDelimited(bytes, 22, Encoding.UTF8.GetBytes(title));

        Assert.Equal(title, UbisoftInstallStateReader.TryReadGameName(bytes.ToArray()));
    }

    [Fact]
    public void TryReadGameName_IgnoresField22WithNonLengthDelimitedWireType()
    {
        var onlyWrongWireType = new List<byte>();
        WriteTag(onlyWrongWireType, 22, 0);
        WriteVarint(onlyWrongWireType, 42);
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(onlyWrongWireType.ToArray()));

        var wrongThenValid = new List<byte>(onlyWrongWireType);
        WriteLengthDelimited(wrongThenValid, 22, Encoding.UTF8.GetBytes("Actual Game"));
        Assert.Equal("Actual Game", UbisoftInstallStateReader.TryReadGameName(wrongThenValid.ToArray()));
    }

    [Fact]
    public void TryReadGameName_ReturnsNullWhenMissingEmptyOrWhitespace()
    {
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(ReadOnlySpan<byte>.Empty));

        var noField22 = new List<byte>();
        WriteLengthDelimited(noField22, 21, Encoding.UTF8.GetBytes("Wrong Field"));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(noField22.ToArray()));

        var emptyName = new List<byte>();
        WriteLengthDelimited(emptyName, 22, []);
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(emptyName.ToArray()));

        var whitespaceName = new List<byte>();
        WriteLengthDelimited(whitespaceName, 22, Encoding.UTF8.GetBytes("   \t\r\n  "));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(whitespaceName.ToArray()));
    }

    [Fact]
    public void TryReadGameName_ReturnsNullOnMalformedProtobufOrInvalidUtf8()
    {
        // Field number 0.
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x00]));
        // Truncated tag varint for field 22 wire type 2 (0xB2, 0x01).
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0xB2]));
        // Overflow varint (10th byte > 1).
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x08, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x02]));
        // Truncated 64-bit field.
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x09, 1, 2, 3, 4, 5, 6, 7]));
        // Truncated 32-bit field.
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x0D, 1, 2, 3]));
        // Truncated length-delimited payload.
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0xB2, 0x01, 0x05, 0x41, 0x42]));
        // Unsupported wire types 3, 4, 6, 7.
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x0B]));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x0C]));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x0E]));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName([0x0F]));

        var invalidUtf8 = new List<byte>();
        WriteLengthDelimited(invalidUtf8, 22, [0xFF, 0xFE]);
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(invalidUtf8.ToArray()));
    }

    [Fact]
    public void TryReadGameName_FilePath_ReadsValidAndRejectsMissingEmptyOrOversized()
    {
        using var tempDir = new TestHelpers.DisposableTempDirectory("ubisoft-state-");

        var validPath = Path.Combine(tempDir.Path, "valid_state");
        var bytes = new List<byte>();
        WriteLengthDelimited(bytes, 22, Encoding.UTF8.GetBytes("Star Wars Outlaws"));
        File.WriteAllBytes(validPath, bytes.ToArray());
        Assert.Equal("Star Wars Outlaws", UbisoftInstallStateReader.TryReadGameName(validPath));

        var emptyPath = Path.Combine(tempDir.Path, "empty_state");
        File.WriteAllBytes(emptyPath, Array.Empty<byte>());
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(emptyPath));

        var oversizedPath = Path.Combine(tempDir.Path, "oversized_state");
        using (var fs = File.Create(oversizedPath))
        {
            fs.SetLength((4 * 1024 * 1024) + 1);
        }

        Assert.Null(UbisoftInstallStateReader.TryReadGameName(oversizedPath));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(Path.Combine(tempDir.Path, "missing_state")));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName(tempDir.Path));
        Assert.Null(UbisoftInstallStateReader.TryReadGameName("   "));
    }
}
