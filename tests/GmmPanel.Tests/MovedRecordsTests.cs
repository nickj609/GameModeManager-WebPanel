using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// GameModeManager says when a ban or mute was made in UTC, where it used to say it in the game server's own time zone: the bell
// takes the same records at another time for the same ones, and a new one among them for news
public sealed class MovedRecordsTests : IDisposable
{
    private const string Player = "76561198000000003";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly List<History> _histories = new();
    private readonly FakeTime _time = new();
    private readonly AgentRegistry _registry = new();
    private List<Dictionary<string, string?>> _bans = new(), _mutes = new();

    public MovedRecordsTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), """{"servers":[{"name":"Production"}]}""");
        _ = new FakeServer(_registry, "Production", command => command.Args.GetValueOrDefault("list") switch
        {
            "bans" => FakeServer.Rows(_bans.ToArray()), "mutes" => FakeServer.Rows(_mutes.ToArray()), _ => FakeServer.Rows()
        });
    }

    public void Dispose()
    {
        foreach (History history in _histories)
            history.Dispose();
        TestFolder.Delete(_dir);
    }

    private static Dictionary<string, string?> Row(string created, string reason, string status = "EXPIRED", string type = "") =>
        new() { ["steamid"] = Player, ["created"] = created, ["reason"] = reason, ["type"] = type, ["length"] = "1 day", ["status"] = status };

    // What the bell says at its next look, the panel started again
    private async Task<List<Notices.Notice>> LookAsync()
    {
        _time.Advance(TimeSpan.FromMinutes(11));
        var store = new PanelStore(_dir);
        var history = new History(store, NullLogger<History>.Instance);
        _histories.Add(history);
        var bell = new Notices(store, new PublicData(_registry), new Tickets(store, NullLogger<Tickets>.Instance), new Vips(_registry, store), new Ranks(_registry, store, new UserPrefs(store, NullLogger<UserPrefs>.Instance)),
            new Stores(_registry, history), NullLogger<Notices>.Instance, _time);
        await bell.CheckQuickAsync(PanelUser.ForTask(Player, "Player", store), null);
        return bell.For(Player);
    }

    [Fact]
    public async Task TheSameRecordsInUtcArentNews()
    {
        _bans = new() { Row("2026-07-01 20:15", "Cheating"), Row("2026-12-20 00:30", "Cheating", "ACTIVE") };
        _mutes = new() { Row("2026-12-01 09:00", "Spam", type: "GAG") };
        Assert.Empty(await LookAsync());

        // New York: 4 hours in summer, 5 in winter
        _bans = new() { Row("2026-07-02 00:15", "Cheating"), Row("2026-12-20 05:30", "Cheating", "ACTIVE") };
        _mutes = new() { Row("2026-12-01 14:00", "Spam", type: "GAG") };
        Assert.Empty(await LookAsync());
        Assert.Empty(await LookAsync());

        // What was known of each stays known: this one ends
        _bans[1]["status"] = "UNBANNED";
        Assert.Equal("ended", Assert.Single(await LookAsync()).Kind);
    }

    [Fact]
    public async Task ANewOneAmongThemIsNews()
    {
        _bans = new() { Row("2026-12-20 12:00", "Cheating"), Row("2026-12-20 14:00", "Cheating"), Row("2026-12-20 16:00", "Cheating") };
        Assert.Empty(await LookAsync());
        _bans = new() { Row("2026-12-20 10:00", "Cheating"), Row("2026-12-20 12:00", "Cheating"), Row("2026-12-20 14:00", "Cheating"), Row("2026-12-20 18:00", "Cheating", "ACTIVE") };
        Assert.Equal("ban", Assert.Single(await LookAsync()).Kind);
        Assert.Single(await LookAsync());
    }

    private static string Ban(string created, string reason = "Cheating") => $"bans|BAN|{created}|{reason}";

    [Theory]
    [InlineData("2026-12-20 12:00", "2026-12-20 06:15", true)]    // Nepal, 5:45
    [InlineData("2026-12-20 12:00", "2026-12-21 02:00", true)]    // 14 hours
    [InlineData("2026-12-20 12:00", "2026-12-21 02:15", false)]   // No zone is that far off
    [InlineData("2026-12-20 12:00", "2026-12-20 12:20", false)]   // Nor by twenty minutes
    [InlineData("2026-12-20 12:00", "yesterday", false)]
    [InlineData("", "2026-12-20 12:00", false)]
    public void OnlyWhatAZoneCanMove(string before, string now, bool moved) =>
        Assert.Equal(moved ? Ban(now) : null, Notices.Moved(new[] { Ban(before) }, new[] { Ban(now) })?[Ban(before)]);

    [Fact]
    public void AnotherReasonOrKindIsAnotherRecord()
    {
        Assert.Null(Notices.Moved(new[] { Ban("2026-12-20 12:00") }, new[] { Ban("2026-12-20 10:00", "Griefing") }));
        Assert.Null(Notices.Moved(new[] { "mutes|GAG|2026-12-20 12:00|Spam" }, new[] { "mutes|MUTE|2026-12-20 10:00|Spam" }));
        Assert.NotNull(Notices.Moved(new[] { Ban("2026-12-20 12:00", "a|b") }, new[] { Ban("2026-12-20 10:00", "a|b") }));
    }

    // Three for one reason on one day, two hours apart: each finds its own, not the neighbour that has its old time
    [Fact]
    public void SeveralOnOneDayFindTheirOwn()
    {
        string[] before = { Ban("2026-12-20 12:00"), Ban("2026-12-20 14:00"), Ban("2026-12-20 16:00") };
        var moved = Notices.Moved(before, new[] { Ban("2026-12-20 10:00"), Ban("2026-12-20 12:00"), Ban("2026-12-20 14:00"), Ban("2026-12-20 18:00") })!;
        Assert.Equal(new[] { Ban("2026-12-20 10:00"), Ban("2026-12-20 12:00"), Ban("2026-12-20 14:00") }, before.Select(key => moved[key]));
    }

    // Nothing moved: a new one, one gone from the list, both the same
    [Fact]
    public void WhatDidntMoveIsLeftAlone()
    {
        string first = Ban("2026-12-20 12:00"), second = Ban("2026-12-20 14:00");
        Assert.Null(Notices.Moved(new[] { first }, new[] { first, second }));
        Assert.Null(Notices.Moved(new[] { first, second }, new[] { first }));
        Assert.Null(Notices.Moved(new[] { first, second }, new[] { second, first }));
        Assert.Null(Notices.Moved(Array.Empty<string>(), new[] { first }));
    }
}
