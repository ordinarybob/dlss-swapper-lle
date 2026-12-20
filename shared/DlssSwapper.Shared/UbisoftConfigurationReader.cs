using System.Text;

namespace DlssSwapper.Shared;

public sealed record UbisoftConfigurationRecord(uint InstallId, uint LaunchId, int Offset, int Length);
public sealed record UbisoftConfigurationReadResult(IReadOnlyList<UbisoftConfigurationRecord> Records, IReadOnlyList<string> Warnings);

// Reads length-delimited records without interpreting YAML or accessing launcher files.
public static class UbisoftConfigurationReader
{
    public static UbisoftConfigurationReadResult Read(ReadOnlySpan<byte> data)
    {
        var records = new List<UbisoftConfigurationRecord>();
        var warnings = new List<string>();
        var position = 0;
        while (position < data.Length)
        {
            var start = position;
            int end;
            try
            {
                if (Number(data, ref position) != 10) throw new InvalidDataException("Expected a configuration record.");
                end = End(data, ref position);
            }
            catch (InvalidDataException error)
            {
                warnings.Add($"Configuration framing at byte {start}: {error.Message}");
                break; // No reliable next boundary; do not guess at bytes inside YAML.
            }
            try
            {
                var record = data[..end];
                uint? installId = null; uint launchId = 0;
                var yamlOffset = -1; var yamlLength = 0;
                while (position < end)
                {
                    var tag = Number(record, ref position);
                    switch (tag)
                    {
                        case 8: installId = Number(record, ref position); break;
                        case 16: launchId = Number(record, ref position); break;
                        case 26:
                            var yamlEnd = End(record, ref position);
                            yamlOffset = position; yamlLength = yamlEnd - position; position = yamlEnd;
                            break;
                        default:
                            if (tag >> 3 == 0) throw new InvalidDataException("Invalid field number.");
                            switch (tag & 7)
                            {
                                case 0: SkipVarint(record, ref position); break;
                                case 2: position = End(record, ref position); break;
                                case 1: Skip(record, ref position, 8); break;
                                case 5: Skip(record, ref position, 4); break;
                                default: throw new InvalidDataException("Unsupported field encoding.");
                            }
                            break;
                    }
                }
                if (installId is null || yamlOffset < 0) throw new InvalidDataException("Missing installation ID or YAML payload.");
                records.Add(new(installId.Value, launchId == 0 ? installId.Value : launchId, yamlOffset, yamlLength));
            }
            catch (InvalidDataException error) { warnings.Add($"Configuration record at byte {start}: {error.Message}"); }
            position = end;
        }
        return new(records, warnings);
    }

    private static int End(ReadOnlySpan<byte> data, ref int position)
    {
        var length = Number(data, ref position);
        if (length > data.Length - position) throw new InvalidDataException("Truncated payload.");
        return position + (int)length;
    }

    private static void Skip(ReadOnlySpan<byte> data, ref int position, int length)
    {
        if (data.Length - position < length) throw new InvalidDataException("Truncated field.");
        position += length;
    }

    private static void SkipVarint(ReadOnlySpan<byte> data, ref int position)
    {
        for (var shift = 0; shift < 70; shift += 7)
        {
            if (position == data.Length) throw new InvalidDataException("Truncated integer.");
            var next = data[position++];
            if (shift == 63 && next > 1) throw new InvalidDataException("Integer overflow.");
            if ((next & 128) == 0) return;
        }
        throw new InvalidDataException("Invalid integer.");
    }

    private static uint Number(ReadOnlySpan<byte> data, ref int position)
    {
        uint number = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            if (position == data.Length) throw new InvalidDataException("Truncated integer.");
            var next = data[position++];
            if (shift == 28 && next > 15) throw new InvalidDataException("Integer overflow.");
            number |= (uint)(next & 127) << shift;
            if ((next & 128) == 0) return number;
        }
        throw new InvalidDataException("Invalid integer.");
    }
}

public static class UbisoftInstallStateReader
{
    private const int MaxStateFileBytes = 4 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string? TryReadGameName(string stateFilePath)
    {
        if (string.IsNullOrWhiteSpace(stateFilePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(stateFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length <= 0 || length > MaxStateFileBytes)
            {
                return null;
            }

            var buffer = new byte[length];
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = stream.Read(buffer, offset, buffer.Length - offset);
                if (read == 0)
                {
                    break;
                }

                offset += read;
            }

            return offset == 0 ? null : TryReadGameName(buffer.AsSpan(0, offset));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static string? TryReadGameName(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        var position = 0;
        while (position < data.Length)
        {
            if (!TryReadVarint(data, ref position, out var tag))
            {
                return null;
            }

            var fieldNumber = tag >> 3;
            var wireType = tag & 7;
            if (fieldNumber == 0)
            {
                return null;
            }

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(data, ref position, out _))
                    {
                        return null;
                    }

                    break;
                case 1:
                    if (data.Length - position < 8)
                    {
                        return null;
                    }

                    position += 8;
                    break;
                case 2:
                    if (!TryReadVarint(data, ref position, out var length))
                    {
                        return null;
                    }

                    if (length > (ulong)(data.Length - position))
                    {
                        return null;
                    }

                    var byteLength = (int)length;
                    if (fieldNumber == 22)
                    {
                        try
                        {
                            var trimmed = StrictUtf8.GetString(data.Slice(position, byteLength)).Trim();
                            return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
                        }
                        catch (DecoderFallbackException)
                        {
                            return null;
                        }
                    }

                    position += byteLength;
                    break;
                case 5:
                    if (data.Length - position < 4)
                    {
                        return null;
                    }

                    position += 4;
                    break;
                default:
                    return null;
            }
        }

        return null;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int position, out ulong value)
    {
        value = 0;
        for (var shift = 0; shift < 70; shift += 7)
        {
            if (position >= data.Length)
            {
                return false;
            }

            var next = data[position++];
            if (shift == 63 && next > 1)
            {
                return false;
            }

            value |= (ulong)(next & 0x7F) << shift;
            if ((next & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }
}
