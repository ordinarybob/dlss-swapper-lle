using System.Globalization;
using System.Text;

namespace DlssSwapper.Linux.Cli.Platform;

public sealed record WineRegistrySection(string Key, IReadOnlyDictionary<string, string> Values);
public sealed record WineRegistryReadResult(IReadOnlyList<WineRegistrySection> Sections, IReadOnlyList<string> Warnings);

public static class WineRegistryReader
{
    private const int MaximumLogicalLineLength = 4 * 1024 * 1024;

    public static WineRegistryReadResult Read(string path, Func<string, bool> include, CancellationToken token)
    {
        var sections = new List<WineRegistrySection>();
        var warnings = new List<string>();
        if (!File.Exists(path)) return new(sections, warnings);
        try
        {
            if (new FileInfo(path).Length > 64 * 1024 * 1024) throw new IOException("Registry exceeds 64 MiB.");
            using var reader = File.OpenText(path);
            if (reader.ReadLine() != "WINE REGISTRY Version 2") throw new IOException("Unsupported Wine registry format.");
            Dictionary<string, string>? values = null;
            string sectionKey = string.Empty;
            void AddSection()
            {
                if (values is not null) sections.Add(new(sectionKey, values));
            }
            while (reader.ReadLine() is { } raw)
            {
                token.ThrowIfCancellationRequested();
                var line = raw.Trim();
                try
                {
                    if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    {
                        continue;
                    }

                    if (!line.StartsWith('[') && HasTrailingContinuation(line))
                    {
                        var continued = new StringBuilder(line);
                        while (HasTrailingContinuation(continued))
                        {
                            token.ThrowIfCancellationRequested();
                            var next = reader.ReadLine();
                            if (next is null) break;
                            continued.Length--;
                            continued.Append(next.TrimStart());
                            while (continued.Length > 0 && char.IsWhiteSpace(continued[^1]))
                            {
                                continued.Length--;
                            }
                            if (continued.Length > MaximumLogicalLineLength)
                            {
                                throw new IOException("Continued registry value exceeds the supported length limit.");
                            }
                        }

                        line = continued.ToString();
                    }

                    if (line.StartsWith("[-", StringComparison.Ordinal))
                    {
                        AddSection();
                        values = null;
                        var index = 2;
                        var deletedKey = Decode(line, ref index, ']');
                        sections.RemoveAll(section =>
                            section.Key.Equals(deletedKey, StringComparison.OrdinalIgnoreCase)
                            || section.Key.StartsWith(deletedKey + @"\", StringComparison.OrdinalIgnoreCase));
                    }
                    else if (line.StartsWith('['))
                    {
                        AddSection();
                        values = null;
                        var index = 1;
                        sectionKey = Decode(line, ref index, ']');
                        if (include(sectionKey)) values = new(StringComparer.OrdinalIgnoreCase);
                    }
                    else if (values is not null && (line.StartsWith('"') || line.StartsWith('@')))
                    {
                        string key;
                        int index;
                        if (line.StartsWith('@'))
                        {
                            key = string.Empty;
                            index = 1;
                        }
                        else
                        {
                            index = 1;
                            key = Decode(line, ref index, '"');
                        }

                        var remaining = line[index..].TrimStart();
                        if (!remaining.StartsWith('=')) throw new IOException("Malformed registry value.");
                        remaining = remaining[1..].TrimStart();
                        if (remaining.StartsWith('"'))
                        {
                            index = 1;
                            values[key] = Decode(remaining, ref index, '"');
                        }
                        else if (remaining.StartsWith("str(2):", StringComparison.OrdinalIgnoreCase)
                            || remaining.StartsWith("str(7):", StringComparison.OrdinalIgnoreCase))
                        {
                            values[key] = DecodeTypedString(remaining[7..].TrimStart());
                        }
                        else
                        {
                            // String values only; discard stale values of another type or '-' deletion markers.
                            values.Remove(key);
                        }
                    }
                }
                catch (IOException error)
                {
                    warnings.Add($"Malformed Wine registry entry in {path}: {error.Message}");
                    values = null; // Discard this entry, then resume at the next section.
                }
            }
            AddSection();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { warnings.Add($"Could not read Wine registry {path}: {error.Message}"); }
        return new(sections, warnings);
    }

    private static bool HasTrailingContinuation(string line)
    {
        var count = 0;
        for (var i = line.Length - 1; i >= 0 && line[i] == '\\'; i--)
        {
            count++;
        }

        return (count & 1) == 1;
    }

    private static bool HasTrailingContinuation(StringBuilder line)
    {
        var count = 0;
        for (var i = line.Length - 1; i >= 0 && line[i] == '\\'; i--)
        {
            count++;
        }

        return (count & 1) == 1;
    }

    private static string DecodeTypedString(string payload)
    {
        if (payload.Length == 0)
        {
            return string.Empty;
        }

        if (payload.StartsWith('"'))
        {
            var index = 1;
            return Decode(payload, ref index, '"');
        }

        var parts = payload.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var bytes = new byte[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!byte.TryParse(parts[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i]))
            {
                throw new IOException("Malformed hex registry string value.");
            }
        }

        if ((bytes.Length & 1) != 0)
        {
            throw new IOException("Malformed UTF-16 registry string value.");
        }

        return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
    }

    private static string Decode(string input, ref int index, char terminator)
    {
        var result = new StringBuilder();
        while (index < input.Length)
        {
            var value = input[index++];
            if (value == terminator) return result.ToString();
            if (value == '\\')
            {
                if (index == input.Length) break;
                value = input[index++];
                if (value == 'x' && index < input.Length && char.IsAsciiHexDigit(input[index]))
                {
                    var number = 0; var digits = 0;
                    while (index < input.Length && digits < 4 && char.IsAsciiHexDigit(input[index]))
                    {
                        var digit = input[index++];
                        number = number * 16 + (digit <= '9' ? digit - '0' : char.ToLowerInvariant(digit) - 'a' + 10);
                        digits++;
                    }
                    value = (char)number;
                }
                else if (value is >= '0' and <= '7')
                {
                    var number = value - '0'; var digits = 1;
                    while (index < input.Length && digits < 3 && input[index] is >= '0' and <= '7')
                    { number = number * 8 + input[index++] - '0'; digits++; }
                    value = (char)number;
                }
                else value = value switch
                {
                    'a' => '\a',
                    'b' => '\b',
                    'e' => '\u001b',
                    'f' => '\f',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    'v' => '\v',
                    _ => value
                };
            }
            result.Append(value);
        }
        throw new IOException("Unterminated registry string.");
    }
}
