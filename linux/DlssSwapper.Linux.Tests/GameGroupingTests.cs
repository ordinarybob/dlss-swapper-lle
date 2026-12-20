using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class GameGroupingTests
{
    private sealed record Row(string Library, bool Favorite)
    {
        public bool Selected { get; set; }
    }

    [Fact]
    public void Build_SharesFavoritesAndPreservesVisibleMembership()
    {
        var favorite = new Row("Steam", true);
        var other = new Row("Gog", false);
        var groups = GameGrouping.Build([favorite, other], row => row.Favorite, row => row.Library, true);
        Assert.Equal(3, groups.Count);
        Assert.Equal("Favourites", groups[0].Name);
        Assert.Same(groups[0].Items[0], groups.Single(group => group.Name == "Steam").Items[0]);
        groups[0].Items[0].Selected = true;
        Assert.True(groups.Single(group => group.Name == "Steam").Items[0].Selected);
        Assert.Equal(1, new[] { favorite, other }.Count(row => row.Selected));
        var flat = GameGrouping.Build([favorite, other], row => row.Favorite, row => row.Library, false);
        Assert.Equal(2, flat.Count);
        Assert.False(flat[1].HasHeader);
        Assert.Equal(new[] { favorite, other }, flat[1].Items);
        var filtered = GameGrouping.Build([other], row => row.Favorite, row => row.Library, true);
        Assert.Single(filtered);
        Assert.Single(filtered[0].Items);
        Assert.Empty(GameGrouping.Build(Array.Empty<Row>(), row => row.Favorite, row => row.Library, true));
    }
}
