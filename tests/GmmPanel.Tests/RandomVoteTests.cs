using GmmPanel.Commands;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The random map vote is GG1MapChooser's, so a config that turns the players' own votes off doesn't hold it back, as in game
public class RandomVoteTests
{
    private static string? Start(string kind, VotesInfo votes) =>
        CommandCatalog.Check("start_vote", new StatusSnapshot { Votes = votes }, new Dictionary<string, string> { ["kind"] = kind, ["map"] = "de_nuke" });

    [Fact]
    public void PlayerVotesTurnedOffDontStopIt()
    {
        var votes = new VotesInfo { CanStart = false, Unavailable = "Player votes are turned off.", CanStartRandom = true };
        Assert.Null(Start("random", votes));
        Assert.Equal("Player votes are turned off.", Start("map", votes));
    }

    [Fact]
    public void ItsOwnReasonIsGiven()
    {
        var votes = new VotesInfo { CanStart = true, CanStartRandom = false, RandomUnavailable = "This mode only has one map." };
        Assert.Equal("This mode only has one map.", Start("random", votes));
    }

    // A GameModeManager before 2.7.0 says nothing about it: one rule for both, as before
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "A vote is running.")]
    public void AnOlderPluginHasOneRuleForBoth(bool can, string? why)
    {
        Assert.Equal(why, Start("random", new VotesInfo { CanStart = can, Unavailable = why }));
    }
}
