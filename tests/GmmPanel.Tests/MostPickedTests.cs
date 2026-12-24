using GmmPanel.Pages;

namespace GmmPanel.Tests;

// VIP's "Most picked": the tier most VIPs have, only when VIPCore's list says so clearly (two or more have it, and no
// other tier has as many), matched to the owner's tiers by name whatever the case
public sealed class MostPickedTests
{
    private static readonly List<VipModel.Tier> Tiers = new[] { "Silver", "Gold", "Platinum" }.Select(name => new VipModel.Tier(null, name, "", "", new(), null)).ToList();

    [Fact]
    public void TheTierMostVipsHave() =>
        Assert.Equal("Silver", VipModel.MostPicked(Tiers, new Dictionary<string, int> { ["silver"] = 2, ["Gold"] = 1 })?.Name);

    [Theory]
    [InlineData(1, 0)]   // One VIP isn't a pick
    [InlineData(3, 3)]   // A tie
    public void NotWhenUnclear(int silver, int gold) =>
        Assert.Null(VipModel.MostPicked(Tiers, new Dictionary<string, int> { ["Silver"] = silver, ["Gold"] = gold }));

    [Fact]
    public void NotWithoutTheListOrASecondTier()
    {
        Assert.Null(VipModel.MostPicked(Tiers, null));
        Assert.Null(VipModel.MostPicked(Tiers.Take(1).ToList(), new Dictionary<string, int> { ["Silver"] = 5 }));
    }

    [Fact]
    public void GroupsWithoutATierDontCount() =>
        Assert.Null(VipModel.MostPicked(Tiers, new Dictionary<string, int> { ["Diamond"] = 9, ["Gold"] = 1 }));
}
