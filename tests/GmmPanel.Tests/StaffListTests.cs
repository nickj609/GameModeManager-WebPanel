using System.Net;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// What staff read before they decide: when a ban ends in the list and in the appeal about it, and whether Who's on offers Ban
[Collection(AloneCollection.Name)]
public sealed class StaffListTests(PanelApp app) : IClassFixture<PanelApp>
{
    private static string Ago(TimeSpan before) => (DateTime.UtcNow - before).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static Dictionary<string, string?> Ban(string reason, TimeSpan before, string length, string status, string steamId = PanelApp.Player) => new()
    {
        ["name"] = "Penny Player", ["steamid"] = steamId, ["reason"] = reason, ["admin"] = "Example admin", ["created"] = Ago(before), ["length"] = length, ["status"] = status
    };

    // The bans while a test runs. Both servers have them, one database: a player's own page may ask either
    private async Task WithBansAsync(Func<Task> test, params Dictionary<string, string?>[] bans)
    {
        var (alpha, beta) = (app.Alpha.Answers, app.Beta.Answers);
        ResultMessage? Bans(CommandMessage command) => command.Name != "query" || command.Args["list"] != "bans" ? null : new ResultMessage
        {
            Ok = true,
            Data = new DataPage
            {
                Columns =
                {
                    new DataColumn { Key = "name", Label = "Name" }, new DataColumn { Key = "steamid", Label = "SteamID", Kind = "steamid" }, new DataColumn { Key = "reason", Label = "Reason" },
                    new DataColumn { Key = "admin", Label = "Admin" }, new DataColumn { Key = "created", Label = "Issued", Kind = "time" }, new DataColumn { Key = "length", Label = "Length" },
                    new DataColumn { Key = "status", Label = "Status", Kind = "status" }
                },
                Rows = bans.ToList(), Page = 1, PageSize = 25, Total = bans.Length
            }
        };
        app.Alpha.Answers = command => Bans(command) ?? alpha(command);
        app.Beta.Answers = command => Bans(command) ?? beta(command);
        try
        {
            await test();
        }
        finally
        {
            (app.Alpha.Answers, app.Beta.Answers) = (alpha, beta);
        }
    }

    [Fact]
    public Task TheBansListSaysWhenEachEnds() => WithBansAsync(async () =>
    {
        string list = await app.As(PanelApp.ModAlpha).ReadAsync("/moderate?server=Alpha&handler=List&source=simpleadmin&list=bans&filter=all");
        Assert.Contains("Ends", list);
        Assert.Matches(@"<td class=""time"" title=""[^""]+"">in 3 h", list);
        // The status says Expired, so Ends is the day alone
        string expired = list[list.IndexOf("Old one", StringComparison.Ordinal)..];
        Assert.Contains(">Expired<", expired);
        Assert.Matches(@"<td class=""time"" title=""Expired [^""]+"">\w{3} \d{1,2}</td>", expired);
        Assert.DoesNotContain(">Expired ", expired);
    }, Ban("New one", TimeSpan.FromMinutes(30), "4 hours", "ACTIVE"), Ban("Old one", TimeSpan.FromDays(3), "1 hour", "EXPIRED"));

    [Fact]
    public Task AnAppealShowsTheBanItIsAbout() => WithBansAsync(async () =>
    {
        var tickets = app.Get<Tickets>();
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "appeal", SteamId = PanelApp.Player, Name = "Penny Player", TargetSteamId = PanelApp.Player, TargetName = "Penny Player", Text = "Please lift it, it was my brother.", Servers = ["Alpha"] }));
        string id = tickets.By(PanelApp.Player).Single(t => t.Kind == "appeal").Id;
        PanelApp.Person moderator = app.As(PanelApp.ModAlpha);
        foreach (string address in new[] { $"/tickets/{id}?server=Alpha", $"/tickets/{id}?server=Alpha&handler=Pane" })
        {
            string page = await moderator.ReadAsync(address);
            Assert.Contains("<dd>Cheating</dd>", page);   // The one in force, not the newer one that's over
            Assert.DoesNotContain("<dd>Chat spam</dd>", page);
            Assert.Contains("<dd>Example admin</dd>", page);
            Assert.Contains($"href=\"/players/{PanelApp.Player}#bans\"", page);
            Assert.Matches(@"<dt>Ends</dt><dd>[^<]*\(in ", page);
        }

        // A server that doesn't answer: the appeal without it
        app.Alpha.Hung = true;
        HttpResponseMessage silent = await moderator.GetAsync($"/tickets/{id}?server=Alpha");
        app.Alpha.Hung = false;
        app.Alpha.Release();
        Assert.Equal(HttpStatusCode.OK, silent.StatusCode);
        Assert.Contains("it was my brother", await silent.Content.ReadAsStringAsync());

        // Their own page: one appeal at a time, so no form over the one that waits
        PanelApp.Person player = app.As(PanelApp.Player);
        Assert.DoesNotContain("id=\"appeal-form\"", await player.ReadAsync("/profile"));
        Assert.True(tickets.SetStatus(id, "REJECTED", "Owner", PanelApp.Owner, "", null, ""));
        Assert.Contains("id=\"appeal-form\"", await player.ReadAsync("/profile"));
    }, Ban("Chat spam", TimeSpan.FromHours(3), "1 hour", "EXPIRED"), Ban("Cheating", TimeSpan.FromDays(1), "7 days", "ACTIVE"));

    // Site settings, Features: a list that's switched off isn't there by its address either, for a moderator or a panel admin
    [Theory]
    [InlineData("alts", "source=simpleadmin&list=evaders")]
    [InlineData("alts", "source=simpleadmin&list=linked")]
    [InlineData("alts", "source=simpleadmin&list=%20evaders")]
    [InlineData("reports", "source=panel&list=reports&filter=all")]
    [InlineData("appeals", "source=panel&list=appeals&filter=all")]
    public async Task ASwitchedOffListDoesntAnswer(string feature, string list)
    {
        PanelStore store = app.Get<PanelStore>();
        // The other lists are asked for once: more than 30 questions a minute from one person are refused (CommandService)
        async Task AnswersAsync(HttpStatusCode expected, string of, params string[] handlers)
        {
            foreach (string person in new[] { PanelApp.ModAlpha, PanelApp.Owner })
                foreach (string handler in handlers.Length > 0 ? handlers : ["List", "Export", "Export&format=csv"])
                    Assert.Equal((person, handler, expected), (person, handler, (await app.As(person).GetAsync($"/moderate?server=Alpha&handler={handler}&{of}")).StatusCode));
        }
        await AnswersAsync(HttpStatusCode.OK, list);
        store.Change(data => data.Integrations["feature:" + feature] = false);
        try
        {
            await AnswersAsync(HttpStatusCode.NotFound, list);
            await AnswersAsync(HttpStatusCode.OK, "source=simpleadmin&list=bans", "List");
        }
        finally
        {
            store.Change(data => data.Integrations.Remove("feature:" + feature));
        }
    }

    // Only where CS2-SimpleAdmin bans, and for who may ban
    [Fact]
    public async Task BanOnWhosOnGoesToTheServerTheyAreOn()
    {
        const string address = "/moderate?server=Alpha&handler=List&source=panel&list=online";
        const string ban = "name=\"action\" value=\"ban\"";
        PanelApp.Person moderator = app.As(PanelApp.ModAlpha);
        Assert.Contains(ban, await moderator.ReadAsync(address));

        int before = app.Alpha.Asked("moderate");
        string said = await (await moderator.PostAsync("/moderate?server=Alpha&handler=Moderate", $"source=panel&list=online&action=ban&where=Alpha&steamid={PanelApp.OnAlpha}&minutes=1440")).Content.ReadAsStringAsync();
        Assert.Contains("Done.", said);
        Assert.Equal(before + 1, app.Alpha.Asked("moderate"));
        CommandMessage sent = app.Alpha.Last("moderate");
        Assert.Equal(("simpleadmin", "bans", "ban", PanelApp.OnAlpha, "1440"), (sent.Args["source"], sent.Args["list"], sent.Args["action"], sent.Args["steamid"], sent.Args["minutes"]));
    }

    // Its pop-up asks what the Bans form asks: the reason goes along, and a rule picked counts for the next time
    [Fact]
    public async Task BanOnWhosOnSendsTheReasonAndCountsForTheRule()
    {
        app.Get<PanelStore>().Change(data => data.Rules = "No cheats | ban 1d, permanent\nNo idling | kick, ban 1h");
        PanelApp.Person moderator = app.As(PanelApp.ModAlpha);
        string page = await moderator.ReadAsync("/moderate?server=Alpha");
        Assert.Contains("id=\"punish-dlg\"", page);

        await moderator.PostAsync("/moderate?server=Alpha&handler=Moderate", $"source=panel&list=online&action=ban&where=Alpha&steamid={PanelApp.OnAlpha}&minutes=1440&rule=1&reason=No+cheats");
        Assert.Equal("No cheats", app.Alpha.Last("moderate").Args["reason"]);
        await moderator.PostAsync("/moderate?server=Alpha&handler=Moderate", $"source=panel&list=online&action=kick&where=Alpha&steamid={PanelApp.OnAlpha}&rule=2");
        Assert.Equal(("players", "kick"), (app.Alpha.Last("moderate").Args["list"], app.Alpha.Last("moderate").Args["action"]));

        var counted = app.Get<Offences>().For(PanelApp.OnAlpha).Select(o => (o.RuleNumber, o.Action, o.Minutes, o.Server)).Order().ToArray();
        Assert.Equal([(1, "ban", 1440, "Alpha"), (2, "kick", -1, "Alpha")], counted);
    }
}
