using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Html;

namespace GmmPanel.Tests;

// GameModeManager's Panel.Allow, as the server's hello says it (Commands/ServerAllow): what the panel turns off and refuses
public class ServerAllowTests
{
    private static HelloMessage Hello(params string[]? allow) => new() { Protocol = 1, Server = "Production", GmmVersion = "2.7.0", Allow = allow?.ToList() };

    private static ServerView Server(HelloMessage hello)
    {
        var registry = new AgentRegistry();
        registry.Claim(hello.Server, new AgentConnection(hello.Server, new ClientWebSocket(), hello, "hash"));
        return registry.Get(hello.Server);
    }

    // The hello's allow is read when there; an older agent's hello has none
    [Fact]
    public void TheHelloSaysWhatTheServerTakes()
    {
        var with = Assert.IsType<HelloMessage>(AgentHub.Read("""{"type":"hello","protocol":1,"server":"Production","gmmVersion":"2.7.0","cssVersion":"1.0.379","allow":["maps","settings"]}"""));
        Assert.Equal(new[] { "maps", "settings" }, with.Allow);
        var older = Assert.IsType<HelloMessage>(AgentHub.Read("""{"type":"hello","protocol":1,"server":"Production","gmmVersion":"2.6.0","cssVersion":"1.0.378"}"""));
        Assert.Null(older.Allow);
        var none = Assert.IsType<HelloMessage>(AgentHub.Read("""{"type":"hello","protocol":1,"server":"Production","gmmVersion":"2.7.0","cssVersion":"1.0.379","allow":[]}"""));
        Assert.Empty(none.Allow!);
    }

    // Limited only when it leaves something out: an older agent, "all" (any case) and no hello take everything
    [Fact]
    public void LimitedOnlyWhenItLeavesSomethingOut()
    {
        Assert.Null(ServerAllow.Limited(null));
        Assert.Null(ServerAllow.Limited(Hello(null)));
        Assert.Null(ServerAllow.Limited(Hello("all")));
        Assert.Null(ServerAllow.Limited(Hello("maps", "ALL")));
        Assert.Equal(new[] { "maps" }, ServerAllow.Limited(Hello("maps")));
        Assert.Empty(ServerAllow.Limited(Hello())!);
    }

    // As GameModeManager decides: whois always, a command in no group only while nothing is left out
    [Fact]
    public void TakesWhatGameModeManagerWould()
    {
        HelloMessage maps = Hello("maps", "Warmup");
        Assert.True(ServerAllow.Takes(maps, "change_map"));
        Assert.True(ServerAllow.Takes(maps, "end_warmup"));
        Assert.False(ServerAllow.Takes(maps, "set_setting"));
        Assert.False(ServerAllow.Takes(maps, "console"));
        Assert.False(ServerAllow.Takes(maps, "some_newer_command"));
        Assert.True(ServerAllow.Takes(maps, "whois"));
        Assert.True(ServerAllow.Takes(Hello(), "whois"));
        Assert.False(ServerAllow.Takes(Hello(), "change_map"));
        Assert.True(ServerAllow.Takes(Hello("all"), "some_newer_command"));
        Assert.True(ServerAllow.Takes(Hello(null), "console"));
        Assert.True(ServerAllow.Takes(null, "console"));
    }

    // A section's controls are off, with the server's words on hover, only where its group is left out
    [Fact]
    public void ARefusedSectionIsFencedOff()
    {
        ServerView view = Server(Hello("maps"));
        Assert.Null(ServerAllow.Refusal(view, "maps"));
        Assert.Null(ServerAllow.Refusal(Server(Hello("all")), "settings"));
        Assert.Null(ServerAllow.Refusal(null, "settings"));
        string? refused = ServerAllow.Refusal(view, "settings");
        Assert.Equal("This server's Panel.Allow leaves out settings.", refused);

        Assert.Same(HtmlString.Empty, ServerAllow.Open(null));
        Assert.Same(HtmlString.Empty, ServerAllow.Close(null));
        string open = ((HtmlString)ServerAllow.Open("It's <out> & \"off\".")).Value!;
        Assert.StartsWith("<fieldset class=\"allow-off\" disabled title=\"", open);
        Assert.DoesNotContain("<out>", open);
        Assert.DoesNotContain("\"off\"", open);
        Assert.Equal("</fieldset>", ((HtmlString)ServerAllow.Close(refused)).Value);
    }

    // Every command the panel sends is in a group but whois, and every group's command is one the panel knows, so a
    // limited server's refusal is seen before sending. The Skins and Store pages' own (Agents/Skins, Agents/Stores) skip
    // a server that leaves them out
    [Fact]
    public void EveryCommandIsInAGroup()
    {
        var catalog = (System.Collections.IDictionary)typeof(CommandCatalog).GetField("Commands", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        foreach (string name in catalog.Keys.Cast<string>().Where(name => name != "whois"))
            Assert.True(ServerAllow.GroupOf(name) != null, $"{name} is in no Panel.Allow group");
        Assert.Null(ServerAllow.GroupOf("whois"));
        string[] ownPages = { "skins", "skin_set", "store", "store_do" };
        Assert.All(ServerAllow.Groups.Values.SelectMany(commands => commands).Except(ownPages), name => Assert.True(CommandCatalog.Exists(name), name));
        Assert.All(ownPages, name => Assert.False(CommandCatalog.Exists(name), name));
    }

    // The protocol doc's table of groups is this one (and GameModeManager's: Panel/PanelAllow.cs)
    [Fact]
    public void TheDocsListTheSameGroups()
    {
        string doc = File.ReadAllText(Path.Combine(Root(), "docs", "wiki", "Agent-Protocol.md"));
        var groups = Regex.Matches(doc, @"(?m)^\| `([a-z]+)` \| (`[a-z_]+`(?:, `[a-z_]+`)*) \|\r?$")
            .ToDictionary(m => m.Groups[1].Value, m => Regex.Matches(m.Groups[2].Value, "`([a-z_]+)`").Select(c => c.Groups[1].Value).ToArray());
        Assert.Equal(ServerAllow.Groups.Keys, groups.Keys);
        foreach (var (group, commands) in ServerAllow.Groups)
            Assert.Equal(commands, groups[group]);
    }

    // The Panel block to paste keeps a limited Panel.Allow, which would otherwise go back to all
    [Fact]
    public void ThePanelBlockKeepsALimit()
    {
        string limited = GmmSettings.PanelBlock("wss://panel.example.com/agent", "Production", allow: new[] { "maps", "settings" });
        using JsonDocument parsed = JsonDocument.Parse("{" + limited + "}");
        Assert.Equal(new[] { "maps", "settings" }, parsed.RootElement.GetProperty("Panel").GetProperty("Allow").EnumerateArray().Select(g => g.GetString()));
        using JsonDocument none = JsonDocument.Parse("{" + GmmSettings.PanelBlock("wss://panel.example.com/agent", "Production", allow: Array.Empty<string>()) + "}");
        Assert.Equal(0, none.RootElement.GetProperty("Panel").GetProperty("Allow").GetArrayLength());
        Assert.DoesNotContain("Allow", GmmSettings.PanelBlock("wss://panel.example.com/agent", "Production"));
    }

    // FakeAgent's hello: "all" from 2.7.0 unless --allow says otherwise, none before
    [Fact]
    public void FakeAgentSaysItsAllow()
    {
        static HelloMessage Read(JsonObject hello) => Assert.IsType<HelloMessage>(AgentHub.Read(hello.ToJsonString()));

        Assert.Equal(new[] { "all" }, Read(OlderAgent.Hello("Fake", AgentVersion.Expected.ToString(), null)).Allow);
        Assert.Equal(new[] { "maps", "settings" }, Read(OlderAgent.Hello("Fake", "2.7.0", "Maps, settings")).Allow);
        Assert.Empty(Read(OlderAgent.Hello("Fake", "2.7.0", "")).Allow!);
        Assert.Null(Read(OlderAgent.Hello("Fake", "2.6.0", "maps")).Allow);
    }

    private static string Root()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "GmmPanel.slnx")))
            folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("GmmPanel.slnx isn't above " + AppContext.BaseDirectory);
    }
}
