using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class TitleNormalizerTests
{
    [Theory]
    [InlineData("Café Racer: Édition Spéciale!", "caferacereditionspeciale")]
    [InlineData("Pokémon Legends: Z-A", "pokemonlegendsza")]
    [InlineData("Crème Brûlée — №1", "cremebrulee1")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Normalize_StripsUnicodeDiacriticsAndPunctuation(string? input, string expected)
    {
        Assert.Equal(expected, TitleNormalizer.Normalize(input));
    }
}
