using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DlssSwapper.Shared;

public static class GameTagRules
{
    public const int MaxTagLength = 64;
    public const int MaxTagsPerGame = 64;

    private static readonly char[] InputDelimiters = [',', ';', '\r', '\n'];

    private enum TagValidationStatus
    {
        Valid,
        Empty,
        ControlCharacter,
        TooLong,
    }

    public static string? NormalizeTag(string? raw)
    {
        return TryNormalizeCore(raw, out var normalized) switch
        {
            TagValidationStatus.Valid => normalized,
            TagValidationStatus.Empty => null,
            TagValidationStatus.ControlCharacter => throw new ArgumentException("Tag cannot contain control characters.", nameof(raw)),
            TagValidationStatus.TooLong => throw new ArgumentException($"Tag cannot exceed {MaxTagLength} characters.", nameof(raw)),
            _ => throw new ArgumentException("Invalid tag.", nameof(raw)),
        };
    }

    public static bool TryNormalizeTag(string? raw, out string normalized)
    {
        return TryNormalizeCore(raw, out normalized) == TagValidationStatus.Valid;
    }

    public static IReadOnlyList<string> ParseTagsInput(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return Array.Empty<string>();
        }

        return NormalizeTagsCore(rawInput.Split(InputDelimiters), nameof(rawInput));
    }

    public static IReadOnlyList<string> NormalizeTags(IEnumerable<string>? tags)
    {
        if (tags is null)
        {
            return Array.Empty<string>();
        }

        return NormalizeTagsCore(tags, nameof(tags));
    }

    public static IReadOnlyList<string> NormalizeTagsLenient(IEnumerable<string>? tags)
    {
        if (tags is null)
        {
            return Array.Empty<string>();
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in tags)
        {
            if (!TryNormalizeTag(raw, out var normalized))
            {
                continue;
            }

            if (seen.Add(normalized))
            {
                result.Add(normalized);
                if (result.Count >= MaxTagsPerGame)
                {
                    break;
                }
            }
        }

        return SortAndReturn(result);
    }

    public static IReadOnlyList<string> AddTags(IEnumerable<string>? existing, IEnumerable<string> tagsToAdd)
    {
        ArgumentNullException.ThrowIfNull(tagsToAdd);

        var normalizedExisting = NormalizeTagsLenient(existing);
        var normalizedToAdd = NormalizeTagsCore(tagsToAdd, nameof(tagsToAdd));
        if (normalizedToAdd.Length == 0)
        {
            return normalizedExisting;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<string>(Math.Min(MaxTagsPerGame, normalizedExisting.Count + normalizedToAdd.Length));

        foreach (var tag in normalizedExisting)
        {
            if (seen.Add(tag))
            {
                merged.Add(tag);
            }
        }

        foreach (var tag in normalizedToAdd)
        {
            if (!seen.Add(tag))
            {
                continue;
            }

            if (merged.Count >= MaxTagsPerGame)
            {
                throw new ArgumentException($"A game cannot have more than {MaxTagsPerGame} tags.", nameof(tagsToAdd));
            }

            merged.Add(tag);
        }

        return SortAndReturn(merged);
    }

    public static IReadOnlyList<string> RemoveTags(IEnumerable<string>? existing, IEnumerable<string> tagsToRemove)
    {
        ArgumentNullException.ThrowIfNull(tagsToRemove);

        var normalizedExisting = NormalizeTagsLenient(existing);
        if (normalizedExisting.Count == 0)
        {
            return Array.Empty<string>();
        }

        var removals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tagsToRemove)
        {
            if (TryNormalizeTag(raw, out var normalized))
            {
                removals.Add(normalized);
            }
        }

        if (removals.Count == 0)
        {
            return normalizedExisting;
        }

        var remaining = new List<string>(normalizedExisting.Count);
        foreach (var tag in normalizedExisting)
        {
            if (!removals.Contains(tag))
            {
                remaining.Add(tag);
            }
        }

        return SortAndReturn(remaining);
    }

    public static string SerializeJson(IEnumerable<string>? tags)
    {
        var normalized = NormalizeTagsLenient(tags);
        if (normalized.Count == 0)
        {
            return string.Empty;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var tag in normalized)
            {
                writer.WriteStringValue(tag);
            }

            writer.WriteEndArray();
            writer.Flush();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static IReadOnlyList<string> DeserializeJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<string>();
        }

        var trimmed = json.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return Array.Empty<string>();
                }

                var values = new List<string>();
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    if (element.ValueKind == JsonValueKind.String)
                    {
                        var text = element.GetString();
                        if (text is not null)
                        {
                            values.Add(text);
                        }
                    }
                }

                return NormalizeTagsLenient(values);
            }
            catch (JsonException)
            {
                return Array.Empty<string>();
            }
        }

        return NormalizeTagsLenient(trimmed.Split(InputDelimiters));
    }

    public static string BuildSortKey(IReadOnlyList<string>? tags)
    {
        if (tags is null || tags.Count == 0)
        {
            return string.Empty;
        }

        return string.Join('\t', tags.Select(static tag => tag.ToLowerInvariant()));
    }

    public static string FormatSummary(IReadOnlyList<string>? tags, int maxVisible = 3)
    {
        if (tags is null || tags.Count == 0)
        {
            return string.Empty;
        }

        maxVisible = Math.Max(1, maxVisible);
        if (tags.Count <= maxVisible)
        {
            return string.Join(", ", tags);
        }

        var remaining = (tags.Count - maxVisible).ToString(CultureInfo.InvariantCulture);
        return $"{string.Join(", ", tags.Take(maxVisible))} +{remaining}";
    }

    public static bool MatchesFilter(
        IReadOnlyList<string>? gameTags,
        IReadOnlyCollection<string>? selectedTags,
        bool includeUntagged)
    {
        if ((selectedTags is null || selectedTags.Count == 0) && !includeUntagged)
        {
            return true;
        }

        if (gameTags is null || gameTags.Count == 0)
        {
            return includeUntagged;
        }

        if (selectedTags is { Count: > 0 })
        {
            foreach (var tag in gameTags)
            {
                if (selectedTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string[] NormalizeTagsCore(IEnumerable<string> tags, string paramName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in tags)
        {
            var normalized = NormalizeTag(raw);
            if (normalized is null)
            {
                continue;
            }

            if (seen.Add(normalized))
            {
                if (result.Count >= MaxTagsPerGame)
                {
                    throw new ArgumentException($"A game cannot have more than {MaxTagsPerGame} tags.", paramName);
                }

                result.Add(normalized);
            }
        }

        return SortAndReturn(result);
    }

    private static string[] SortAndReturn(List<string> tags)
    {
        if (tags.Count == 0)
        {
            return Array.Empty<string>();
        }

        var array = tags.ToArray();
        Array.Sort(array, CompareTags);
        return array;
    }

    private static int CompareTags(string left, string right)
    {
        var comparison = StringComparer.OrdinalIgnoreCase.Compare(left, right);
        return comparison != 0 ? comparison : StringComparer.Ordinal.Compare(left, right);
    }

    private static TagValidationStatus TryNormalizeCore(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return TagValidationStatus.Empty;
        }

        var builder = new StringBuilder(Math.Min(raw.Length, MaxTagLength));
        var pendingSpace = false;

        foreach (var c in raw)
        {
            if (char.IsWhiteSpace(c))
            {
                if (builder.Length > 0)
                {
                    pendingSpace = true;
                }

                continue;
            }

            if (char.IsControl(c))
            {
                return TagValidationStatus.ControlCharacter;
            }

            if (pendingSpace)
            {
                if (builder.Length >= MaxTagLength)
                {
                    return TagValidationStatus.TooLong;
                }

                builder.Append(' ');
                pendingSpace = false;
            }

            if (builder.Length >= MaxTagLength)
            {
                return TagValidationStatus.TooLong;
            }

            builder.Append(c);
        }

        if (builder.Length == 0)
        {
            return TagValidationStatus.Empty;
        }

        normalized = builder.ToString();
        return TagValidationStatus.Valid;
    }
}
