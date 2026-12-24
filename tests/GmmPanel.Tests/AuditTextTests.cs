using GmmPanel.Data;

namespace GmmPanel.Tests;

// The Audit log page words each entry as what was done ("Turned off Store"), without ticket or task ids, and with the
// player it's about by name. Entries written before it (a Features save as the whole list) read as well as they can
public class AuditTextTests
{
    private const string Id = "76561198000000002";

    [Theory]
    [InlineData("set_setting setting=Friendly fire on=false", "Turned off Friendly fire")]
    [InlineData("set_value setting=Gravity value=Low", "Set Gravity to Low")]
    [InlineData("change_map map=de_dust2", "Changed the map to de_dust2")]
    [InlineData("set_next_mode mode=Battle Ball", "Set the next mode to Battle Ball")]
    [InlineData("set_rotation key=rtv value=false", "Turned off RTV / Nominate")]
    [InlineData("restore_round round=3", "Went back to round 3")]
    [InlineData("plugin action=reload plugin=GameModeManager", "Reloaded GameModeManager")]
    [InlineData("sign in", "Signed in")]
    [InlineData("link card Discord True", "Turned on the Discord card for Discord")]
    [InlineData("page store Store /store", "Updated the Store page")]
    [InlineData("something new", "Something new")]
    public void SaysWhatWasDone(string what, string title) => Assert.Equal(title, AuditText.Describe(what).Title);

    [Fact]
    public void ConsoleLinesStayCode()
    {
        AuditText.Action a = AuditText.Describe("console line=mp_restartgame 1");
        Assert.Equal("Ran a console command", a.Title);
        Assert.Equal("mp_restartgame 1", a.Code);
    }

    [Fact]
    public void ModerationNamesThePlayerAndTheLength()
    {
        AuditText.Action a = AuditText.Describe($"moderate action=ban steamid={Id} name=Dev player minutes=1440 reason=Cheating");
        Assert.Equal("Banned Dev player", a.Title);
        Assert.Equal("1 day · Cheating", a.Note);
        Assert.Equal(Id, a.Player?.SteamId);
        Assert.Equal("Permanent", AuditText.Describe($"moderate action=mute steamid={Id} minutes=0").Note);
        Assert.Equal($"Muted {Id}", AuditText.Describe($"moderate action=mute steamid={Id} minutes=0").Title);
    }

    [Theory]
    [InlineData($"appeal 1f3a9c accepted (Dev player {Id})", "Accepted Dev player's appeal")]
    [InlineData($"appeal 1f3a9c rejected (Dev player {Id})", "Rejected Dev player's appeal")]
    [InlineData($"report 1f3a9c closed (Dev player {Id})", "Closed the report on Dev player")]
    [InlineData($"report 1f3a9c ban (Dev player {Id})", "Banned Dev player after a report")]
    [InlineData($"report 1f3a9c closed ( {Id})", $"Closed the report on {Id}")]
    [InlineData("report 1f3a9c comment (shown to the writer)", "Replied to a report")]
    [InlineData("appeal 1f3a9c comment", "Commented on an appeal")]
    [InlineData($"panel admin add Dev player ({Id})", "Added panel admin Dev player")]
    [InlineData($"note added on {Id}", $"Added a staff note on {Id}")]
    public void TicketsWithoutTheirId(string what, string title)
    {
        AuditText.Action a = AuditText.Describe(what);
        Assert.Equal(title, a.Title);
        Assert.DoesNotContain("1f3a9c", AuditText.Text(what));
    }

    [Fact]
    public void RepliesHideTheTicketId() => Assert.Null(AuditText.Detail("appeal reply", "1f3a9c", true));

    [Fact]
    public void SentToShortens() =>
        Assert.Equal("Sent to CS2-SimpleAdmin", AuditText.Detail($"moderate action=kick steamid={Id}", "Kick: sent to CS2-SimpleAdmin (css_kick). Check its list in a moment.", true));

    [Fact]
    public void TasksInWords()
    {
        AuditText.Action scheduled = AuditText.Describe("task scheduled: Set next mode: Battle Ball (Every day at 21:00)");
        Assert.Equal("Scheduled a task", scheduled.Title);
        Assert.Equal("Set next mode Battle Ball · Every day at 21:00", scheduled.Note);
        AuditText.Action deleted = AuditText.Describe("task 9b2c delete: Restart the match");
        Assert.Equal("Deleted a task", deleted.Title);
        Assert.Equal("Restart the match", deleted.Note);
        Assert.Equal("Paused a task", AuditText.Describe("task 9b2c pause").Title);
    }

    [Fact]
    public void ExportsSayWhat()
    {
        AuditText.Action a = AuditText.Describe("audit export csv (everything, 12 entries)");
        Assert.Equal("Exported the audit log as CSV", a.Title);
        Assert.Equal("everything, 12 entries", a.Note);
        Assert.Equal("Exported the bans list as JSON", AuditText.Describe("list export json bans (3 rows)").Title);
    }

    // ---------- Features ----------

    private static PanelData Data(params (string Id, bool On)[] switches)
    {
        var data = new PanelData();
        foreach (var (id, on) in switches)
            data.Integrations["feature:" + id] = on;
        return data;
    }

    [Fact]
    public void FeaturesWriteOnlyWhatChanged()
    {
        string before = AuditText.FeatureState(Data(("store", true)));
        PanelData after = Data(("store", false), ("vip", true));
        after.Stats.MinKills = 50;
        string what = AuditText.FeatureChanges(before, AuditText.FeatureState(after));
        Assert.Equal("features changed: feature:store off, feature:vip on, stats min kills 50", what);
        Assert.Equal("Turned off Store, turned on VIP, set the K/D and HS% boards to 50 kills", AuditText.Describe(what).Title);
    }

    [Fact]
    public void FeaturesSavedAsTheyWere()
    {
        string same = AuditText.FeatureState(Data());
        Assert.Equal("Saved features, nothing changed", AuditText.Describe(AuditText.FeatureChanges(same, same)).Title);
    }

    // Before only the changes were written, a save listed every switch it had stored; it reads by the save before it
    [Fact]
    public void OldFeatureListsReadByTheOneBefore()
    {
        const string first = "features: feature:store on, stats min kills 100, hall of fame top 10";
        const string second = "features: feature:store on, feature:vip on, feature:skins on, stats min kills 100, hall of fame top 5";
        Assert.Equal("Turned on Skins and VIP, set the hall of fame to the top 5", AuditText.Describe(second, first).Title);
        // The first one, by how a new panel starts
        Assert.Equal("Turned on Store", AuditText.Describe(first, null).Title);
    }
}
