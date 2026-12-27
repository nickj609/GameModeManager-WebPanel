using GmmPanel.Pages;

namespace GmmPanel.Tests;

// An achievement's rarity, as a share of the ranked players: whole numbers from 10%, one decimal below, never 0% while
// anyone has it, and nothing without a board to count against
public sealed class RarityTests
{
    [Theory]
    [InlineData(250, 1000, "25% of players")]
    [InlineData(4, 1000, "0.4% of players")]
    [InlineData(1, 100000, "0.1% of players")]
    [InlineData(0, 1000, "0% of players")]
    [InlineData(1200, 1000, "100% of players")]   // More than the board (players since dropped from it): all of them
    public void TheShareReadsAsSteamsDoes(int players, int total, string expected) =>
        Assert.Equal(expected, Rarity.Text(players, total)?.Replace(',', '.'));

    [Fact]
    public void NoBoardNoShare() => Assert.Null(Rarity.Text(5, 0));
}
