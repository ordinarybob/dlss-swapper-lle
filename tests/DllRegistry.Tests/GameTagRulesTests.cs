using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class GameTagRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n  ")]
    public void NormalizeTag_NullOrWhitespace_ReturnsNullAndTryReturnsFalse(string? raw)
    {
        Assert.Null(GameTagRules.NormalizeTag(raw));
        Assert.False(GameTagRules.TryNormalizeTag(raw, out var normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Theory]
    [InlineData("RPG", "RPG")]
    [InlineData("  Anti-Cheat  ", "Anti-Cheat")]
    [InlineData("  My\tTag  ", "My Tag")]
    [InlineData("Open   World\t\tAction\r\nGame", "Open World Action Game")]
    [InlineData("Co\u00A0\u00A0Op", "Co Op")]
    [InlineData("  Café   Racer  ", "Café Racer")]
    public void NormalizeTag_TrimsAndCollapsesWhitespace(string raw, string expected)
    {
        Assert.Equal(expected, GameTagRules.NormalizeTag(raw));
        Assert.True(GameTagRules.TryNormalizeTag(raw, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("\u0000")]
    [InlineData("  \u0000  ")]
    [InlineData("Tag\u0007")]
    [InlineData("\u001BTag")]
    [InlineData("Bad\u007FTag")]
    [InlineData("Bad\u0080Tag")]
    public void NormalizeTag_ControlCharacters_ThrowsAndTryReturnsFalse(string raw)
    {
        Assert.Throws<ArgumentException>(() => GameTagRules.NormalizeTag(raw));
        Assert.False(GameTagRules.TryNormalizeTag(raw, out var normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void NormalizeTag_MaxLengthBoundary_Allows64AndRejects65()
    {
        var exact = new string('a', GameTagRules.MaxTagLength);
        var exactWithPadding = $"   {exact}   ";
        var exactWithSpace = new string('a', GameTagRules.MaxTagLength - 2) + "   b";
        var overlong = new string('a', GameTagRules.MaxTagLength + 1);
        var overlongAfterSpace = new string('a', GameTagRules.MaxTagLength - 1) + " b";

        Assert.Equal(exact, GameTagRules.NormalizeTag(exact));
        Assert.Equal(exact, GameTagRules.NormalizeTag(exactWithPadding));
        Assert.Equal(new string('a', GameTagRules.MaxTagLength - 2) + " b", GameTagRules.NormalizeTag(exactWithSpace));

        Assert.True(GameTagRules.TryNormalizeTag(exact, out var normalizedExact));
        Assert.Equal(exact, normalizedExact);

        Assert.Throws<ArgumentException>(() => GameTagRules.NormalizeTag(overlong));
        Assert.False(GameTagRules.TryNormalizeTag(overlong, out var normalizedOverlong));
        Assert.Equal(string.Empty, normalizedOverlong);

        Assert.Throws<ArgumentException>(() => GameTagRules.NormalizeTag(overlongAfterSpace));
        Assert.False(GameTagRules.TryNormalizeTag(overlongAfterSpace, out var normalizedOverlongSpace));
        Assert.Equal(string.Empty, normalizedOverlongSpace);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(", ; \r\n , ;")]
    public void ParseTagsInput_EmptyOrDelimitersOnly_ReturnsEmpty(string? rawInput)
    {
        Assert.Empty(GameTagRules.ParseTagsInput(rawInput));
    }

    [Fact]
    public void ParseTagsInput_SplitsDeduplicatesPreservingFirstCasingAndSorts()
    {
        const string input = "  rpg, Action ; Co-Op\r\naction\nRPG,  My\tTag ; my tag ";

        var result = GameTagRules.ParseTagsInput(input);

        Assert.Equal(new[] { "Action", "Co-Op", "My Tag", "rpg" }, result);
    }

    [Fact]
    public void ParseTagsInput_InvalidOrOverlongToken_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => GameTagRules.ParseTagsInput("RPG, Bad\u0007Tag"));
        Assert.Throws<ArgumentException>(() => GameTagRules.ParseTagsInput($"RPG, {new string('x', GameTagRules.MaxTagLength + 1)}"));
    }

    [Fact]
    public void ParseTagsInput_EnforcesMaxTagsPerGameLimit()
    {
        var sixtyFour = Enumerable.Range(1, GameTagRules.MaxTagsPerGame)
            .Select(i => $"Tag{i:D2}")
            .ToArray();
        var withDuplicate = string.Join(", ", sixtyFour.Concat(new[] { "tag01" }));

        var parsed = GameTagRules.ParseTagsInput(withDuplicate);
        Assert.Equal(GameTagRules.MaxTagsPerGame, parsed.Count);
        Assert.Equal("Tag01", parsed[0]);
        Assert.Equal("Tag64", parsed[^1]);

        var sixtyFive = string.Join(", ", sixtyFour.Concat(new[] { "Tag65" }));
        Assert.Throws<ArgumentException>(() => GameTagRules.ParseTagsInput(sixtyFive));
    }

    [Fact]
    public void NormalizeTags_SkipsBlankDeduplicatesSortsAndThrowsOnInvalidOrExcess()
    {
        Assert.Empty(GameTagRules.NormalizeTags(null));
        Assert.Empty(GameTagRules.NormalizeTags(Array.Empty<string>()));

        var normalized = GameTagRules.NormalizeTags(new[] { " ", "multiplayer", "Multiplayer", "Anti-Cheat", "\t" });
        Assert.Equal(new[] { "Anti-Cheat", "multiplayer" }, normalized);

        Assert.Throws<ArgumentException>(() => GameTagRules.NormalizeTags(new[] { "RPG", "Bad\u0000Tag" }));
        Assert.Throws<ArgumentException>(() => GameTagRules.NormalizeTags(new[] { new string('z', GameTagRules.MaxTagLength + 1) }));

        var tooMany = Enumerable.Range(1, GameTagRules.MaxTagsPerGame + 1).Select(i => $"Tag{i:D2}");
        Assert.Throws<ArgumentException>(() => GameTagRules.NormalizeTags(tooMany));
    }

    [Fact]
    public void NormalizeTagsLenient_DropsInvalidOverlongAndExcessWithoutThrowing()
    {
        Assert.Empty(GameTagRules.NormalizeTagsLenient(null));

        var mixed = new[]
        {
            "",
            "   ",
            "Bad\u0007Tag",
            new string('a', GameTagRules.MaxTagLength + 1),
            "rpg",
            "RPG",
            "  Action\tGame  ",
        };
        Assert.Equal(new[] { "Action Game", "rpg" }, GameTagRules.NormalizeTagsLenient(mixed));

        var excess = Enumerable.Range(1, GameTagRules.MaxTagsPerGame + 10)
            .Select(i => $"Tag{i:D2}")
            .Prepend("Bad\u0000Tag")
            .Prepend(new string('q', GameTagRules.MaxTagLength + 5))
            .ToArray();

        var capped = GameTagRules.NormalizeTagsLenient(excess);
        Assert.Equal(GameTagRules.MaxTagsPerGame, capped.Count);
        Assert.Equal("Tag01", capped[0]);
        Assert.Equal("Tag64", capped[^1]);
    }

    [Fact]
    public void AddTags_PreservesExistingCasingAddsNewAndEnforcesLimit()
    {
        var addedFromNull = GameTagRules.AddTags(null, new[] { "Multiplayer", "Anti-Cheat" });
        Assert.Equal(new[] { "Anti-Cheat", "Multiplayer" }, addedFromNull);

        var merged = GameTagRules.AddTags(
            new[] { "rpg", "Bad\u0007Persisted", "Anti-Cheat" },
            new[] { "RPG", "  Co-Op  ", "co-op" });
        Assert.Equal(new[] { "Anti-Cheat", "Co-Op", "rpg" }, merged);

        Assert.Throws<ArgumentException>(() => GameTagRules.AddTags(new[] { "RPG" }, new[] { "Bad\u001BTag" }));
        Assert.Throws<ArgumentNullException>(() => GameTagRules.AddTags(new[] { "RPG" }, null!));

        var full = Enumerable.Range(1, GameTagRules.MaxTagsPerGame).Select(i => $"Tag{i:D2}").ToArray();

        var reAddingExistingCaseVariant = GameTagRules.AddTags(full, new[] { "tag01" });
        Assert.Equal(GameTagRules.MaxTagsPerGame, reAddingExistingCaseVariant.Count);
        Assert.Equal("Tag01", reAddingExistingCaseVariant[0]);

        Assert.Throws<ArgumentException>(() => GameTagRules.AddTags(full, new[] { "Tag65" }));
    }

    [Fact]
    public void RemoveTags_RemovesCaseInsensitivelyAndIsSafeOnMissingOrBlank()
    {
        Assert.Empty(GameTagRules.RemoveTags(null, new[] { "RPG" }));
        Assert.Empty(GameTagRules.RemoveTags(Array.Empty<string>(), new[] { "RPG" }));

        var existing = new[] { "Anti-Cheat", "My Tag", "RPG" };

        var unchanged = GameTagRules.RemoveTags(existing, new[] { "", "   ", "Missing", "Bad\u0000Tag" });
        Assert.Equal(existing, unchanged);

        var remaining = GameTagRules.RemoveTags(existing, new[] { "  my\ttag  ", "rpg" });
        var single = Assert.Single(remaining);
        Assert.Equal("Anti-Cheat", single);

        Assert.Empty(GameTagRules.RemoveTags(existing, new[] { "anti-cheat", "my tag", "RPG" }));
        Assert.Throws<ArgumentNullException>(() => GameTagRules.RemoveTags(existing, null!));
    }

    [Fact]
    public void SerializeJson_And_DeserializeJson_RoundTripAndHandleMalformedOrLegacyData()
    {
        Assert.Equal(string.Empty, GameTagRules.SerializeJson(null));
        Assert.Equal(string.Empty, GameTagRules.SerializeJson(Array.Empty<string>()));
        Assert.Equal(string.Empty, GameTagRules.SerializeJson(new[] { "   ", "Bad\u0007Tag" }));

        var compact = GameTagRules.SerializeJson(new[] { "Multiplayer", "Anti-Cheat", "multiplayer" });
        Assert.Equal("[\"Anti-Cheat\",\"Multiplayer\"]", compact);
        Assert.Equal(new[] { "Anti-Cheat", "Multiplayer" }, GameTagRules.DeserializeJson(compact));

        var specialTags = new[]
        {
            "C++ & RT",
            "Café Racer",
            "He said \"Go\"",
            "One, Two; Three",
            "Path\\To\\Mod",
            "[Beta]",
            "日本語 タグ",
        };
        var specialJson = GameTagRules.SerializeJson(specialTags);
        Assert.Equal(GameTagRules.NormalizeTags(specialTags), GameTagRules.DeserializeJson(specialJson));

        Assert.Empty(GameTagRules.DeserializeJson(null));
        Assert.Empty(GameTagRules.DeserializeJson(""));
        Assert.Empty(GameTagRules.DeserializeJson("   "));
        Assert.Empty(GameTagRules.DeserializeJson("[]"));
        Assert.Empty(GameTagRules.DeserializeJson("[not valid json"));
        Assert.Empty(GameTagRules.DeserializeJson("[\"unterminated]"));
        Assert.Empty(GameTagRules.DeserializeJson("[123, null, true, {}, []]"));

        var mixedJson = "  [\"rpg\", 42, null, \"Bad\\u0007Tag\", \"RPG\", \"Action\"]  ";
        Assert.Equal(new[] { "Action", "rpg" }, GameTagRules.DeserializeJson(mixedJson));

        var legacyDelimited = "RPG, Action; Co-Op\r\naction, Bad\u0000Tag";
        Assert.Equal(new[] { "Action", "Co-Op", "RPG" }, GameTagRules.DeserializeJson(legacyDelimited));
    }

    [Fact]
    public void BuildSortKey_HandlesEmptySingleMultipleAndDeterministicOrdering()
    {
        Assert.Equal(string.Empty, GameTagRules.BuildSortKey(null));
        Assert.Equal(string.Empty, GameTagRules.BuildSortKey(Array.Empty<string>()));
        Assert.Equal("rpg", GameTagRules.BuildSortKey(new[] { "RPG" }));
        Assert.Equal("action\tco-op\trpg", GameTagRules.BuildSortKey(new[] { "Action", "Co-Op", "RPG" }));

        var upperKey = GameTagRules.BuildSortKey(new[] { "Action", "RPG" });
        var lowerKey = GameTagRules.BuildSortKey(new[] { "action", "rpg" });
        Assert.Equal(upperKey, lowerKey);

        var shorterKey = GameTagRules.BuildSortKey(new[] { "Action" });
        var twoTagKey = GameTagRules.BuildSortKey(new[] { "Action", "Z" });
        var spacedTagKey = GameTagRules.BuildSortKey(new[] { "Action 2" });
        Assert.True(StringComparer.Ordinal.Compare(shorterKey, upperKey) < 0);
        Assert.True(StringComparer.Ordinal.Compare(twoTagKey, spacedTagKey) < 0);
    }

    [Fact]
    public void FormatSummary_FormatsVisibleTagsAndOverflowCount()
    {
        Assert.Equal(string.Empty, GameTagRules.FormatSummary(null));
        Assert.Equal(string.Empty, GameTagRules.FormatSummary(Array.Empty<string>()));
        Assert.Equal("RPG", GameTagRules.FormatSummary(new[] { "RPG" }));
        Assert.Equal("Action, Co-Op, RPG", GameTagRules.FormatSummary(new[] { "Action", "Co-Op", "RPG" }));
        Assert.Equal("Action, Co-Op, RPG +1", GameTagRules.FormatSummary(new[] { "Action", "Co-Op", "RPG", "VR" }));
        Assert.Equal("Action, Co-Op +3", GameTagRules.FormatSummary(new[] { "Action", "Co-Op", "RPG", "VR", "Indie" }, maxVisible: 2));
        Assert.Equal("Action +1", GameTagRules.FormatSummary(new[] { "Action", "Co-Op" }, maxVisible: 0));
        Assert.Equal("Action +1", GameTagRules.FormatSummary(new[] { "Action", "Co-Op" }, maxVisible: -3));
        Assert.Equal("Action", GameTagRules.FormatSummary(new[] { "Action" }, maxVisible: 0));
    }

    [Fact]
    public void MatchesFilter_EvaluatesInactiveSelectedUntaggedAndCombinedModes()
    {
        var tagged = new[] { "Action", "RPG" };
        var otherTagged = new[] { "Indie", "VR" };
        var emptyTags = Array.Empty<string>();

        // Inactive filter returns true for tagged and untagged games.
        Assert.True(GameTagRules.MatchesFilter(null, null, includeUntagged: false));
        Assert.True(GameTagRules.MatchesFilter(emptyTags, Array.Empty<string>(), includeUntagged: false));
        Assert.True(GameTagRules.MatchesFilter(tagged, null, includeUntagged: false));
        Assert.True(GameTagRules.MatchesFilter(tagged, Array.Empty<string>(), includeUntagged: false));

        // Untagged-only filter.
        Assert.True(GameTagRules.MatchesFilter(null, null, includeUntagged: true));
        Assert.True(GameTagRules.MatchesFilter(emptyTags, Array.Empty<string>(), includeUntagged: true));
        Assert.False(GameTagRules.MatchesFilter(tagged, null, includeUntagged: true));
        Assert.False(GameTagRules.MatchesFilter(tagged, Array.Empty<string>(), includeUntagged: true));

        // Single selected tag (case-insensitive).
        var singleFilter = new[] { "rpg" };
        Assert.True(GameTagRules.MatchesFilter(tagged, singleFilter, includeUntagged: false));
        Assert.False(GameTagRules.MatchesFilter(otherTagged, singleFilter, includeUntagged: false));
        Assert.False(GameTagRules.MatchesFilter(null, singleFilter, includeUntagged: false));
        Assert.False(GameTagRules.MatchesFilter(emptyTags, singleFilter, includeUntagged: false));

        // Multi-tag OR semantics (case-insensitive).
        var multiFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "rpg", "vr" };
        Assert.True(GameTagRules.MatchesFilter(tagged, multiFilter, includeUntagged: false));
        Assert.True(GameTagRules.MatchesFilter(otherTagged, multiFilter, includeUntagged: false));
        Assert.False(GameTagRules.MatchesFilter(new[] { "Co-Op", "Indie" }, multiFilter, includeUntagged: false));
        Assert.False(GameTagRules.MatchesFilter(null, multiFilter, includeUntagged: false));

        // Combined selected tag + untagged.
        Assert.True(GameTagRules.MatchesFilter(null, singleFilter, includeUntagged: true));
        Assert.True(GameTagRules.MatchesFilter(emptyTags, singleFilter, includeUntagged: true));
        Assert.True(GameTagRules.MatchesFilter(tagged, singleFilter, includeUntagged: true));
        Assert.False(GameTagRules.MatchesFilter(otherTagged, singleFilter, includeUntagged: true));
    }
}
