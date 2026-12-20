using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace DlssSwapper.Shared;

// Reads PE resources as data only. Never loads a module or executes its code.
public static class PeIconReader
{
    private const int Limit = 16 * 1024 * 1024;
    private const int MaxDirectoryEntries = 4096;
    private sealed record Entry(uint Id, bool IsNamed, int Offset, bool Directory);

    public static byte[] Extract(Stream stream, int index = 0)
    {
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        var resource = pe.PEHeaders.PEHeader?.ResourceTableDirectory ?? default;
        if (resource.RelativeVirtualAddress <= 0 || resource.Size <= 0)
            throw new InvalidDataException("Executable has no supported icon resource directory.");

        PEMemoryBlock SectionData(int rva, int minSize, string message)
        {
            if (rva <= 0 || minSize < 0)
                throw new InvalidDataException(message);
            try
            {
                var block = pe.GetSectionData(rva);
                if (block.Length < minSize)
                    throw new InvalidDataException(message);
                return block;
            }
            catch (Exception error) when (error is ArgumentOutOfRangeException or BadImageFormatException)
            {
                throw new InvalidDataException(message, error);
            }
        }

        var resourceBlock = SectionData(resource.RelativeVirtualAddress, 16, "Icon resource is truncated.");
        var tableLimit = Math.Min(resourceBlock.Length, resource.Size);

        void Check(int offset, int count)
        {
            if (offset < 0 || count < 0 || offset > tableLimit - count)
                throw new InvalidDataException("Icon resource is truncated.");
        }

        List<Entry> Entries(int offset)
        {
            Check(offset, 16);
            var header = resourceBlock.GetReader(offset, 16);
            header.Offset = 12;
            var count = header.ReadUInt16() + header.ReadUInt16();
            if (count > MaxDirectoryEntries) throw new InvalidDataException("Icon resource directory has too many entries.");
            Check(offset + 16, count * 8);
            var reader = resourceBlock.GetReader(offset + 16, count * 8);
            var entries = new List<Entry>(count);
            for (var i = 0; i < count; i++)
            {
                var rawName = reader.ReadUInt32();
                var target = reader.ReadUInt32();
                entries.Add(new(rawName & 0x7fffffffu, (rawName & 0x80000000u) != 0,
                    (int)(target & 0x7fffffffu), (target & 0x80000000u) != 0));
            }
            return entries;
        }

        int Directory(Entry? entry) => entry is { Directory: true } ? entry.Offset
            : throw new InvalidDataException("Icon resource directory is missing.");

        byte[] Payload(Entry entry, uint? expectedLength = null)
        {
            var languages = Entries(Directory(entry));
            var leaf = languages.FirstOrDefault(item => !item.IsNamed && item.Id == 0)
                ?? languages.FirstOrDefault(item => !item.IsNamed && item.Id == 1033)
                ?? languages.FirstOrDefault()
                ?? throw new InvalidDataException("Icon language resource is missing.");
            if (leaf.Directory) throw new InvalidDataException("Invalid icon resource depth.");
            Check(leaf.Offset, 16);
            var dataEntry = resourceBlock.GetReader(leaf.Offset, 16);
            var rva = dataEntry.ReadUInt32();
            var length = dataEntry.ReadUInt32();
            if (rva == 0 || rva > int.MaxValue || length == 0 || length > Limit)
                throw new InvalidDataException("Invalid icon payload bounds.");
            if (expectedLength is not null && length < expectedLength.Value)
                throw new InvalidDataException("Icon image length is invalid.");
            var block = SectionData((int)rva, (int)length, "Invalid icon payload bounds.");
            var readLength = expectedLength is null ? (int)length : (int)expectedLength.Value;
            return block.GetReader(0, readLength).ReadBytes(readLength);
        }

        var types = Entries(0);
        var groups = Entries(Directory(types.FirstOrDefault(entry => !entry.IsNamed && entry.Id == 14)));
        var selected = index < 0
            ? groups.FirstOrDefault(entry => !entry.IsNamed && entry.Id == -(long)index)
            : index < groups.Count ? groups[index] : null;
        if (selected is null) throw new InvalidDataException("Requested executable icon was not found.");
        var group = Payload(selected);
        if (group.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(group) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(2)) != 1) throw new InvalidDataException("Invalid icon group header.");
        var count = BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(4));
        if (count == 0 || count > 256 || group.Length < 6 + count * 14) throw new InvalidDataException("Invalid icon group length.");
        var icons = Entries(Directory(types.FirstOrDefault(entry => !entry.IsNamed && entry.Id == 3)));
        var images = new List<byte[]>(count);
        var lengthTotal = 6 + count * 16;
        for (var i = 0; i < count; i++)
        {
            var offset = 6 + i * 14;
            var bytesInRes = BinaryPrimitives.ReadUInt32LittleEndian(group.AsSpan(offset + 8));
            var id = BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(offset + 12));
            if (bytesInRes == 0 || bytesInRes > (uint)(Limit - lengthTotal))
                throw new InvalidDataException("Icon image length is invalid.");
            var image = Payload(icons.FirstOrDefault(entry => !entry.IsNamed && entry.Id == id)
                ?? throw new InvalidDataException("Icon group references a missing image."), bytesInRes);
            images.Add(image);
            lengthTotal += image.Length;
        }
        var ico = new byte[lengthTotal]; group.AsSpan(0, 6).CopyTo(ico);
        var imageOffset = 6 + count * 16;
        for (var i = 0; i < count; i++)
        {
            group.AsSpan(6 + i * 14, 12).CopyTo(ico.AsSpan(6 + i * 16));
            BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(6 + i * 16 + 12), (uint)imageOffset);
            images[i].CopyTo(ico, imageOffset); imageOffset += images[i].Length;
        }
        return ico;
    }
}
