using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// A form Site settings refuses: the page that comes back has what was typed (staff.js puts it back into its form:
// GmmPanel.BrowserTests' RefusedFormTests), the settings are as they were, and nothing secret is drawn
[Collection(AloneCollection.Name)]
public sealed partial class SiteRefusedTests(PanelApp app) : IClassFixture<PanelApp>
{
    private const string Rules = "## General\n[heart] Be \"kind\" <b>&</b> fair\nNo spam | mute";   // A mute needs a length
    private const string Webhook = "https://discord.com/api/webhooks/123/example-secret";
    private PanelApp.Person Owner => app.As(PanelApp.Owner);
    private string Settings => File.ReadAllText(Path.Combine(app.Get<PanelStore>().DataDirectory, "panel.json"));

    // What the page's banner says, the form it's for, and what was typed in it
    private static (string Says, string Form, Dictionary<string, string[]> Typed) Refused(string html)
    {
        Match banner = Banner().Match(html);
        Assert.True(banner.Success, "No banner for a refused form");
        return (WebUtility.HtmlDecode(banner.Groups["says"].Value), banner.Groups["form"].Value,
            JsonSerializer.Deserialize<Dictionary<string, string[]>>(WebUtility.HtmlDecode(banner.Groups["typed"].Value))!);
    }

    private static async Task<string> HtmlAsync(HttpResponseMessage answer)
    {
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return await answer.Content.ReadAsStringAsync();
    }

    // Every form of the page with something to type, filled in with what it can't take: mark and has find it (PageForm)
    [Theory]
    [InlineData("look-form", "", "accent", "red", "footer")]
    [InlineData("id=\"page-form-rules\"", "", "text", Rules, "about")]
    [InlineData("id=\"page-form-vip\"", "", "link", "example.com/pay", "text")]
    [InlineData("id=\"page-form-privacy\"", "", "slug", "not an address", "text")]
    [InlineData("handler=AddLink", "", "url", "http://example.gg", "label")]
    [InlineData("handler=MenuLink", "value=\"-1\"", "url", "skins", "label")]
    [InlineData("handler=MenuName", "", "name", "A menu name of more than twenty characters", null)]
    [InlineData("handler=Integrations", "", "publicUrl", "example.gg/panel", null)]
    [InlineData("handler=AddAdmin", "", "steamId", "123", "name")]
    [InlineData("srv-form-Alpha", "", "tags", "one, two, three, four, five, six, seven, eight, nine", "about")]
    [InlineData("handler=Token", "name=\"add\"", "server", "not an ID", "label")]
    [InlineData("handler=AgentUrl", "", "url", "http://example.gg", null)]
    [InlineData("handler=BackupPlan", "", "time", "soon", "folder")]
    public async Task ARefusedFormComesBackAsTyped(string mark, string has, string field, string wrong, string? alsoField)
    {
        const string Also = "Typed for ten minutes";
        string before = Settings;
        var form = new PageForm(await (await Owner.GetAsync("/site")).Content.ReadAsStringAsync(), mark, has).With(field, wrong);
        if (alsoField != null)
            form.With(alsoField, Also);

        var (says, name, typed) = Refused(await HtmlAsync(await Owner.PostAsync(form.Action, form.Body)));

        Assert.NotEmpty(says);
        Assert.EndsWith("handler=" + name, form.Action);
        Assert.Equal(wrong, typed[field][0]);
        if (alsoField != null)
            Assert.Equal(Also, typed[alsoField][0]);
        Assert.Equal(before, Settings);
    }

    // The webhook's address posts to the channel for whoever has it: never on the page, wherever it was typed
    [Theory]
    [InlineData("Discord", "url", "https://example.com/api/webhooks/123/example-secret")]
    [InlineData("Discord", "url", "example-secret")]
    [InlineData("AddLink", "url", "http://discord.com/api/webhooks/123/example-secret")]
    public async Task ARefusedWebhookAddressIsntDrawn(string form, string field, string address)
    {
        string html = await HtmlAsync(await Owner.PostAsync($"/site?handler={form}", $"{field}={Uri.EscapeDataString(address)}&tickets=true&label=Discord"));

        var (_, _, typed) = Refused(html);
        Assert.DoesNotContain("example-secret", html);
        Assert.False(typed.ContainsKey(field));
        Assert.Equal("true", typed["tickets"][0]);
        Assert.DoesNotContain(typed.Keys, key => key.StartsWith("__"));
    }

    // Typed past the hour: refused with the text on the page, and the next save goes through once they've signed in again in
    // another tab, with the form as this tab has it
    [Fact]
    public async Task AnOldSignInKeepsWhatWasTyped()
    {
        const string Text = "## General\nNo cheating\nBe kind to new players";
        PanelApp.Person late = app.SignedIn(PanelApp.Owner, TimeSpan.FromMinutes(61));
        string page = await (await late.GetAsync("/site")).Content.ReadAsStringAsync();
        Assert.Contains("Saving and backups need a sign-in from the last hour.", page);
        var form = new PageForm(page, "id=\"page-form-rules\"").With("text", Text);

        string html = await HtmlAsync(await late.PostAsync(form.Action, form.Body));
        var (says, name, typed) = Refused(html);
        Assert.Equal(("Page", Text), (name, typed["text"][0]));
        Assert.Equal("Your sign-in is over an hour old. Sign in again, then try again here.", says);
        Assert.Contains("<a class=\"button small\" href=\"/signin?ReturnUrl=%2Fsite\" target=\"_blank\" rel=\"noopener\">Sign in again</a>", html);
        Assert.DoesNotContain("Saving and backups need a sign-in", html);   // One banner about it
        Assert.DoesNotContain("Be kind to new players", app.Get<PanelStore>().Current.Rules);
        // Nor does its webhook address come back this way
        Assert.DoesNotContain("example-secret", await HtmlAsync(await late.PostAsync("/site?handler=Discord", "url=" + Uri.EscapeDataString(Webhook))));

        string token = Token().Match(html).Groups[1].Value;   // The one that page's forms have
        await late.PostAsync("/signin?handler=Dev", $"steamId={PanelApp.Owner}");
        HttpResponseMessage saved = await late.PostAsync(form.Action, form.Body + "&__RequestVerificationToken=" + Uri.EscapeDataString(token), token: false);
        Assert.Equal("/site#pages", saved.Headers.Location?.OriginalString, ignoreCase: true);
        Assert.Contains("Be kind to new players", app.Get<PanelStore>().Current.Rules);
    }

    // Saved by someone else meanwhile: refused once, and what's sent again from the page that comes back is saved
    [Fact]
    public async Task ASectionSavedByAnotherAdminMeanwhileIsRefusedOnce()
    {
        var form = new PageForm(await (await Owner.GetAsync("/site")).Content.ReadAsStringAsync(), "look-form").With("name", "Mine").With("footer", "Mine too");
        app.Get<PanelStore>().Change(data => data.Site.Name = "Theirs");

        string html = await HtmlAsync(await Owner.PostAsync(form.Action, form.Body));
        var (says, _, typed) = Refused(html);
        Assert.Equal("Someone else saved these settings while this page was open. Saving again replaces theirs.", says);
        Assert.Equal(("Mine", "Mine too"), (typed["name"][0], typed["footer"][0]));
        Assert.Equal("Theirs", app.Get<PanelStore>().Current.Site.Name);

        form.With("stamp", new PageForm(html, "look-form")["stamp"]);
        Assert.Equal(HttpStatusCode.Redirect, (await Owner.PostAsync(form.Action, form.Body)).StatusCode);
        Assert.Equal("Mine", app.Get<PanelStore>().Current.Site.Name);
    }

    [GeneratedRegex("<div class=\"banner\" role=\"alert\"[^>]* data-refused=\"(?<form>[^\"]*)\" data-typed=\"(?<typed>[^\"]*)\">.*?<span>(?<says>.*?)</span>", RegexOptions.Singleline)]
    private static partial Regex Banner();
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
