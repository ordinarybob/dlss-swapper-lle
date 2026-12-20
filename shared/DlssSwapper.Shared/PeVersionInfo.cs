using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace DlssSwapper.Shared;

// Descriptive metadata only: never loads the DLL or establishes publisher trust.
public sealed record PeVersionInfo(string? FileVersion = null, int FileMajorPart = 0,
    int FileMinorPart = 0, int FileBuildPart = 0, int FilePrivatePart = 0,
    bool IsDebug = false, string? InternalName = null, string? FileDescription = null,
    string? ProductName = null, string? OriginalFilename = null)
{
    private const int MaxDirectoryEntries = 4096;
    private const uint MaxVersionPayloadSize = 2 * 1024 * 1024;

    private readonly record struct ResourceEntry(uint Id, bool IsNamed, int Offset, bool IsDirectory);

    public static PeVersionInfo Read(string path)
    {
        // Keep the original Windows language-selection behavior.
        if (OperatingSystem.IsWindows())
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return new(info.FileVersion, info.FileMajorPart, info.FileMinorPart, info.FileBuildPart,
                info.FilePrivatePart, info.IsDebug, info.InternalName, info.FileDescription,
                info.ProductName, info.OriginalFilename);
        }
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    // Also usable by tests on Windows, so they exercise the actual Linux reader.
    public static PeVersionInfo Read(Stream stream)
    {
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var resource = pe.PEHeaders.PEHeader?.ResourceTableDirectory ?? default;
            if (resource.RelativeVirtualAddress <= 0 || resource.Size <= 0)
                return new();
            var resourceBlock = pe.GetSectionData(resource.RelativeVirtualAddress);
            if (resourceBlock.Length < 16)
                return new();
            var tableLimit = Math.Min(resourceBlock.Length, resource.Size);

            void CheckResource(int offset, int count)
            {
                if (offset < 0 || count < 0 || offset > tableLimit - count)
                    throw new InvalidDataException("Truncated version resource directory.");
            }

            List<ResourceEntry> Entries(int offset)
            {
                CheckResource(offset, 16);
                var header = resourceBlock.GetReader(offset, 16);
                header.Offset = 12;
                var count = header.ReadUInt16() + header.ReadUInt16();
                if (count > MaxDirectoryEntries) throw new InvalidDataException("Too many version resource entries.");
                CheckResource(offset + 16, count * 8);
                var reader = resourceBlock.GetReader(offset + 16, count * 8);
                var entries = new List<ResourceEntry>(count);
                for (var i = 0; i < count; i++)
                {
                    var rawName = reader.ReadUInt32();
                    var target = reader.ReadUInt32();
                    entries.Add(new(rawName & 0x7fffffffu, (rawName & 0x80000000u) != 0,
                        (int)(target & 0x7fffffffu), (target & 0x80000000u) != 0));
                }
                return entries;
            }

            var type = Entries(0).FirstOrDefault(entry => !entry.IsNamed && entry.Id == 16 && entry.IsDirectory);
            if (!type.IsDirectory) return new();

            foreach (var name in Entries(type.Offset).Where(entry => entry.IsDirectory)
                .OrderBy(entry => !entry.IsNamed && entry.Id == 1 ? 0 : 1))
            foreach (var language in Entries(name.Offset).Where(entry => !entry.IsDirectory)
                .OrderBy(entry => !entry.IsNamed && entry.Id == 0 ? 0 : !entry.IsNamed && entry.Id == 1033 ? 1 : 2)
                .ThenBy(entry => entry.IsNamed ? 1 : 0)
                .ThenBy(entry => entry.Id))
            {
                CheckResource(language.Offset, 16);
                var dataEntry = resourceBlock.GetReader(language.Offset, 16);
                var rva = dataEntry.ReadUInt32();
                var size = dataEntry.ReadUInt32();
                if (rva == 0 || rva > int.MaxValue || size == 0 || size > MaxVersionPayloadSize) continue;
                try
                {
                    var dataBlock = pe.GetSectionData((int)rva);
                    if (dataBlock.Length < (int)size) continue;
                    var payload = dataBlock.GetReader(0, (int)size).ReadBytes((int)size);
                    return Parse(payload);
                }
                catch (Exception error) when (error is InvalidDataException or BadImageFormatException or ArgumentOutOfRangeException)
                {
                    // Try remaining language/name entries before giving up.
                }
            }
        }
        catch (Exception error) when (error is BadImageFormatException or InvalidDataException or EndOfStreamException or ArgumentOutOfRangeException)
        {
            // Missing/malformed optional metadata must not invent a version or stop a scan.
        }
        return new();
    }

    private readonly record struct Block(string Key, int Value, int ValueSize, int Children, int End);
    private static int Align(int offset) => (offset + 3) & ~3;
    private static void Check(byte[] data, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset > data.Length - count)
            throw new InvalidDataException("Truncated version resource.");
    }
    private static ushort U16(byte[] data, int offset)
    { Check(data, offset, 2); return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)); }
    private static Block ReadBlock(byte[] data, int start, int limit, bool isBinaryValue = false)
    {
        Check(data, start, 6);
        var length = U16(data, start);
        if (length < 6 || start > limit - length) throw new InvalidDataException("Invalid version block length.");
        var end = start + length;
        var keyEnd = start + 6;
        while (keyEnd + 2 <= end && U16(data, keyEnd) != 0) keyEnd += 2;
        if (keyEnd + 2 > end) throw new InvalidDataException("Unterminated version key.");
        var key = Encoding.Unicode.GetString(data, start + 6, keyEnd - start - 6);
        var value = Align(keyEnd + 2);
        var valueSize = U16(data, start + 2) * (isBinaryValue || U16(data, start + 4) != 1 ? 1 : 2);
        if (valueSize != 0 && value > end - valueSize) throw new InvalidDataException("Invalid version value length.");
        return new(key, value, valueSize, Align(value + valueSize), end);
    }
    private static IEnumerable<Block> Children(byte[] data, Block parent, bool isBinaryValue = false)
    {
        for (var offset = parent.Children; offset + 6 <= parent.End;)
        {
            var child = ReadBlock(data, offset, parent.End, isBinaryValue);
            yield return child;
            offset = Align(child.End);
        }
    }
    private static PeVersionInfo Parse(byte[] data)
    {
        var root = ReadBlock(data, 0, data.Length, isBinaryValue: true);
        if (root.Key != "VS_VERSION_INFO") throw new InvalidDataException("Invalid version resource key.");
        var result = new PeVersionInfo();
        if (root.ValueSize != 0)
        {
            if (root.ValueSize < 52) throw new InvalidDataException("Truncated fixed version info.");
            uint Fixed(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(root.Value + offset, 4));
            if (Fixed(0) != 0xfeef04bd) throw new InvalidDataException("Invalid fixed version signature.");
            var ms = Fixed(8); var ls = Fixed(12);
            result = new($"{ms >> 16}.{ms & 0xffff}.{ls >> 16}.{ls & 0xffff}",
                (int)(ms >> 16), (int)(ms & 0xffff), (int)(ls >> 16), (int)(ls & 0xffff),
                (Fixed(24) & Fixed(28) & 1) != 0);
        }
        var rootChildren = Children(data, root).ToList();
        var strings = rootChildren.FirstOrDefault(block => block.Key == "StringFileInfo");
        if (strings == default) return result;
        var preferredTranslations = new List<string>();
        var varFileInfo = rootChildren.FirstOrDefault(block => block.Key == "VarFileInfo");
        if (varFileInfo != default)
        {
            try
            {
                foreach (var entry in Children(data, varFileInfo, isBinaryValue: true))
                {
                    if (entry.Key != "Translation" || entry.ValueSize < 4) continue;
                    for (var offset = 0; offset + 4 <= entry.ValueSize; offset += 4)
                    {
                        var lang = U16(data, entry.Value + offset);
                        var cp = U16(data, entry.Value + offset + 2);
                        var key = $"{lang:x4}{cp:x4}";
                        if (!preferredTranslations.Contains(key, StringComparer.OrdinalIgnoreCase))
                            preferredTranslations.Add(key);
                    }
                }
            }
            catch (InvalidDataException)
            {
                // Ignore malformed optional VarFileInfo metadata and fall back to table ranking.
            }
        }
        int TranslationRank(string tableKey)
        {
            for (var i = 0; i < preferredTranslations.Count; i++)
            {
                if (tableKey.Equals(preferredTranslations[i], StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            if (tableKey.StartsWith("0000", StringComparison.Ordinal)) return preferredTranslations.Count;
            if (tableKey.StartsWith("0409", StringComparison.Ordinal)) return preferredTranslations.Count + 1;
            return preferredTranslations.Count + 2;
        }
        var selected = Children(data, strings)
            .OrderBy(block => TranslationRank(block.Key))
            .ThenBy(block => block.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        if (selected == default) return result;
        foreach (var item in Children(data, selected))
        {
            if (item.ValueSize == 0 || (item.ValueSize & 1) != 0) continue;
            var raw = Encoding.Unicode.GetString(data, item.Value, item.ValueSize);
            var nul = raw.IndexOf('\0');
            var value = nul >= 0 ? raw[..nul] : raw;
            result = item.Key switch
            {
                "FileVersion" when !string.IsNullOrWhiteSpace(value) => result with { FileVersion = value },
                "InternalName" => result with { InternalName = value },
                "FileDescription" => result with { FileDescription = value },
                "ProductName" => result with { ProductName = value },
                "OriginalFilename" => result with { OriginalFilename = value },
                _ => result
            };
        }
        return result;
    }
}
