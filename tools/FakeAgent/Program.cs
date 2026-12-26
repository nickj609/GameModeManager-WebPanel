// A stand-in for GameModeManager's agent, for trying the panel without a game server. It connects like the real agent,
// sends docs/samples/status.json, and answers commands by changing that status.
//
//   dotnet run --project tools/FakeAgent -- ws://127.0.0.1:5085/agent <token> [server name]   (5085: the dev panel's port)
//
// Optional: GMMPANEL_ACCESS_ID and GMMPANEL_ACCESS_SECRET are sent as Cloudflare Access headers, to test through the tunnel.
// It claims the GameModeManager whose status it sends: the sample's (the newest the panel uses). "--gmm 2.5.0" (or
// GMM_VERSION=2.5.0) makes it an older one instead, which leaves out what came after it (as in the panel's
// Agents/AgentVersion.cs), to see the panel with a server that hasn't updated. "--allow maps,settings" (or ALLOW=...) says
// its Panel.Allow leaves out the rest, to see what the panel turns off.

using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var positional = new List<string>(args);
string? olderGmm = Environment.GetEnvironmentVariable("GMM_VERSION") is { Length: > 0 } fromEnvironment ? fromEnvironment : null;
if (positional.IndexOf("--gmm") is var flag and >= 0 && flag + 1 < positional.Count)
{
    olderGmm = positional[flag + 1];
    positional.RemoveRange(flag, 2);
}
// Panel.Allow, as the hello says it: "--allow maps,settings" (or ALLOW=maps,settings; "" for read only). Everything by default
string? allow = Environment.GetEnvironmentVariable("ALLOW");
if (positional.IndexOf("--allow") is var allowFlag and >= 0 && allowFlag + 1 < positional.Count)
{
    allow = positional[allowFlag + 1];
    positional.RemoveRange(allowFlag, 2);
}
if (positional.Count < 2 || (olderGmm != null && !Version.TryParse(olderGmm, out _)))
{
    Console.Error.WriteLine("Usage: FakeAgent <ws url> <token> [server name] [mode map hostname max players] [--gmm <version>] [--allow <groups>]");
    return 1;
}

string url = positional[0];
string token = positional[1];
string name = positional.ElementAtOrDefault(2) ?? "Fake";
// Optional, to look like a different server: mode, map, hostname, max players (the demo in tools/demo.sh)
string? fakeMode = positional.ElementAtOrDefault(3), fakeMap = positional.ElementAtOrDefault(4), fakeHost = positional.ElementAtOrDefault(5);
int fakeMax = int.TryParse(positional.ElementAtOrDefault(6), out int max) ? max : 0;
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
const string UnknownCommand = "This version of GameModeManager doesn't know that command. Update it, or the panel.";

using Stream sample = typeof(Program).Assembly.GetManifestResourceStream("status.json")!;
JsonNode message = JsonNode.Parse(sample)!;
JsonObject status = message["status"]!.AsObject();
string gmmVersion = olderGmm ?? (string)status["gmmVersion"]!;
Version gmm = Version.Parse(gmmVersion);
// Whether the GameModeManager it plays has what came in that version
bool Has(int major, int minor, int build) => OlderAgent.Has(gmm, major, minor, build);
if (fakeMode != null) { status["mode"] = new JsonObject { ["name"] = fakeMode, ["displayName"] = fakeMode }; }
if (fakeMode != null)
{
    // A server like a real one has many modes, whichever it plays: name, its maps, then what its cfgs set. Not in the sample, which stays short
    string[] modes =
    [
        "1v1 Arena|aim_map|mp_maxrounds=40 mp_match_can_clinch=0 mp_roundtime=1 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=0 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=0 mp_startmoney=0 mp_free_armor=2 sv_full_alltalk=1", "Aim|aim_map,de_palacio|mp_maxrounds=24 mp_match_can_clinch=1 mp_roundtime=1.92 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_buytime=0 mp_buy_anywhere=0 mp_free_armor=2 sv_full_alltalk=1", "Arms Race|ar_shoots,ar_baggage,ar_pool_day|mp_maxrounds=0 mp_timelimit=10 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_randomspawn=1 mp_buytime=0 sv_infinite_ammo=2 mp_free_armor=2 sv_full_alltalk=1", "AWP|de_vertigo,aim_map|mp_maxrounds=24 mp_match_can_clinch=1 mp_roundtime=1.92 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_buytime=0 mp_buy_anywhere=0 mp_ct_default_primary=weapon_awp mp_t_default_primary=weapon_awp mp_ct_default_secondary= mp_t_default_secondary= mp_weapons_allow_map_placed=0 mp_free_armor=2 sv_autobunnyhopping=1 sv_airaccelerate=1000 sv_falldamage_scale=0 sv_full_alltalk=1", "Battle Ball|battleball|mp_maxrounds=24 mp_match_can_clinch=1 mp_roundtime=1.92 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_buytime=0 mp_startmoney=0 mp_free_armor=2 sv_autobunnyhopping=1 sv_airaccelerate=1000 sv_falldamage_scale=0 sv_full_alltalk=1", "Bhop|bhop_example,bhop_colors|mp_ignore_round_win_conditions=1 mp_maxrounds=99 mp_timelimit=30 mp_friendlyfire=0 ff_damage_reduction_bullets=0 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=0 mp_buy_anywhere=0 mp_weapons_allow_map_placed=0 mp_free_armor=2 sv_full_alltalk=1 mp_ct_default_primary= mp_t_default_primary= mp_ct_default_secondary=weapon_usp_silencer mp_t_default_secondary=weapon_usp_silencer mp_solid_teammates=0 mp_startmoney=1000 sv_autobunnyhopping=1 sv_airaccelerate=1000 sv_falldamage_scale=0",
        "Casual|de_dust2,de_mirage,de_inferno,cs_office|mp_maxrounds=15 mp_match_can_clinch=1 mp_roundtime=3 mp_roundtime_defuse=2.25 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_buytime=45 mp_free_armor=2", "Competitive|de_golden,de_mirage,de_inferno,de_nuke,de_ancient,de_anubis|mp_maxrounds=24 mp_match_can_clinch=1 mp_overtime_enable=1 mp_roundtime=1.92 mp_roundtime_defuse=1.92 mp_friendlyfire=1 ff_damage_reduction_bullets=0.33 mp_solid_teammates=1 mp_buytime=20 mp_free_armor=0", "Course|course_example|mp_ignore_round_win_conditions=1 mp_maxrounds=99 mp_timelimit=30 mp_friendlyfire=0 ff_damage_reduction_bullets=0 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=0 mp_buy_anywhere=0 mp_weapons_allow_map_placed=0 mp_free_armor=2 sv_full_alltalk=1 mp_ct_default_primary= mp_t_default_primary= mp_ct_default_secondary=weapon_usp_silencer mp_t_default_secondary=weapon_usp_silencer mp_solid_teammates=0 mp_startmoney=1000 sv_airaccelerate=100 sv_falldamage_scale=0", "Deathmatch|de_palacio,de_dust2,ar_pool_day|mp_maxrounds=0 mp_timelimit=10 mp_teammates_are_enemies=1 mp_solid_teammates=0 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_randomspawn=1 mp_buy_anywhere=1 sv_infinite_ammo=2 mp_free_armor=2 sv_full_alltalk=1",
        "Executes|de_mirage,de_overpass|mp_maxrounds=20 mp_match_can_clinch=0 mp_roundtime=1.92 mp_roundtime_defuse=1.92 mp_friendlyfire=0 ff_damage_reduction_bullets=0.33 mp_solid_teammates=1 mp_buytime=20 mp_startmoney=800 mp_free_armor=0", "GunGame|ar_baggage,ar_shoots|mp_ignore_round_win_conditions=1 mp_maxrounds=99 mp_timelimit=30 mp_friendlyfire=0 ff_damage_reduction_bullets=0 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=45 mp_buy_anywhere=0 mp_weapons_allow_map_placed=0 mp_free_armor=2 sv_full_alltalk=1 mp_solid_teammates=0 mp_startmoney=1000", "Hide N Seek|cs_italy,cs_office|mp_maxrounds=15 mp_match_can_clinch=1 mp_roundtime=9999 mp_roundtime_defuse=2.25 mp_roundtime_hostage=2 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_buytime=45 mp_startmoney=1000 mp_free_armor=2 sv_full_alltalk=1", "Kreedz Climbing|kz_example,kz_garden|mp_ignore_round_win_conditions=1 mp_maxrounds=99 mp_timelimit=30 mp_friendlyfire=0 ff_damage_reduction_bullets=0 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=0 mp_buy_anywhere=0 mp_weapons_allow_map_placed=0 mp_free_armor=2 sv_full_alltalk=1 mp_ct_default_primary= mp_t_default_primary= mp_ct_default_secondary=weapon_usp_silencer mp_t_default_secondary=weapon_usp_silencer mp_solid_teammates=0 mp_startmoney=1000 sv_airaccelerate=100 sv_falldamage_scale=0", "Minigames|mg_example|mp_maxrounds=15 mp_match_can_clinch=1 mp_roundtime=9999 mp_roundtime_defuse=2.25 mp_roundtime_hostage=2 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_buytime=45 mp_startmoney=1000 mp_free_armor=2 sv_full_alltalk=1", "Prefire|de_inferno,de_nuke,de_ancient|mp_maxrounds=24 mp_match_can_clinch=1 mp_roundtime=1.92 mp_roundtime_defuse=1.92 mp_friendlyfire=1 ff_damage_reduction_bullets=0.33 mp_solid_teammates=1 mp_buytime=20 mp_startmoney=800 mp_free_armor=0 sv_full_alltalk=1",
        "Retakes|cs_alpine,de_anubis,de_nuke,de_train|mp_maxrounds=30 mp_match_can_clinch=0 mp_roundtime=1.92 mp_roundtime_defuse=0.25 mp_friendlyfire=0 ff_damage_reduction_bullets=0.33 mp_solid_teammates=1 mp_buytime=10 mp_buy_anywhere=1 mp_startmoney=65535 mp_free_armor=0", "Scoutzknivez|de_edin|mp_ignore_round_win_conditions=1 mp_timelimit=30 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=0 mp_buy_anywhere=0 mp_ct_default_primary=weapon_ssg08 mp_t_default_primary=weapon_ssg08 mp_ct_default_secondary= mp_t_default_secondary= mp_weapons_allow_map_placed=0 mp_free_armor=2 sv_gravity=240 sv_autobunnyhopping=1 sv_airaccelerate=500 sv_falldamage_scale=0 sv_full_alltalk=1", "Soccer|cs_agency|mp_maxrounds=500 mp_match_can_clinch=1 mp_roundtime=10 mp_roundtime_hostage=2 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=1 mp_buytime=0 mp_startmoney=0 mp_free_armor=2 sv_full_alltalk=1", "Surf|surf_kitsune,surf_example,surf_beginner|mp_ignore_round_win_conditions=1 mp_maxrounds=99 mp_timelimit=30 mp_friendlyfire=0 ff_damage_reduction_bullets=0 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=0 mp_buy_anywhere=0 mp_weapons_allow_map_placed=0 mp_free_armor=2 sv_full_alltalk=1 mp_ct_default_primary= mp_t_default_primary= mp_ct_default_secondary=weapon_usp_silencer mp_t_default_secondary=weapon_usp_silencer mp_solid_teammates=0 mp_startmoney=1000 sv_autobunnyhopping=1 sv_airaccelerate=800 sv_falldamage_scale=0", "Wingman|de_overpass,de_basalt|mp_maxrounds=16 mp_match_can_clinch=1 mp_roundtime=1.5 mp_roundtime_defuse=1.5 mp_friendlyfire=1 ff_damage_reduction_bullets=0.33 mp_solid_teammates=1 mp_buytime=20 mp_free_armor=0"
    ];
    status["modes"] = new JsonArray(modes.Select(m => m.Split('|')).Select(m => (JsonNode)new JsonObject
    {
        ["name"] = m[0], ["displayName"] = m[0], ["maps"] = new JsonArray(m[1].Split(',').Select(map => (JsonNode)map).ToArray()), ["defaultMap"] = m[1].Split(',')[0],
        ["rules"] = m.Length < 3 ? null : new JsonObject(m[2].Split(' ').Select(rule => rule.Split('=')).Select(rule => KeyValuePair.Create(rule[0], (JsonNode?)rule[1])))
    }).ToArray());
}
if (fakeMap != null) { status["map"] = new JsonObject { ["name"] = fakeMap, ["displayName"] = fakeMap }; }
// Each stand-in server gets its own example address (documentation range), so Connect and the address show in dev
static string AddressOf(string server) => $"203.0.113.10:{27015 + server.Sum(c => c) % 40}";
if (fakeHost != null) { status["server"]!["hostname"] = fakeHost; status["server"]!["address"] = AddressOf(name); }
// CS2-SimpleAdmin names each server by that address in its database (sa_servers), as a ban's origin: one database for all
if (status["data"]!.AsArray().FirstOrDefault(d => (string?)d!["id"] == "simpleadmin") is { } simpleAdminSource)
    simpleAdminSource["serverKey"] = AddressOf(name);
if (fakeMax > 0) { status["maxPlayers"] = fakeMax; }

// Players come and go, and some chat, so the panel's player history, graphs and chat log fill up
string[] fakeNames = { "Alex", "Sam", "Jordan", "Riley", "Casey", "Morgan", "Taylor", "Jamie", "Avery", "Quinn", "Drew", "Rowan", "Dev Player" };
string[] fakeLines = { "gg", "nice shot", "anyone up for another map?", "rtv", "lag?", "wp all", "who has the bomb", "!rank", "ez", "glhf" };
var rng = new Random();
// Alex stays, so a player always has someone to report (the browser tests' ticket); the rest come and go
string stays = "76561198000100000";
var roster = new List<(string SteamId, string Name, string Team, int Score)> { ("76561198000000003", "Dev Player", "CT", 12), (stays, fakeNames[0], "T", 9) };
bool empty = Environment.GetEnvironmentVariable("EMPTY") == "1";   // EMPTY=1 tools/demo.sh: nobody on, to see the quiet-hours page
void Churn()
{
    if (empty)
        roster.Clear();
    if (roster.Count > 0 && rng.Next(3) == 0)
    {
        int leaves = rng.Next(roster.Count);
        if (roster[leaves].SteamId != stays)
            roster.RemoveAt(leaves);
    }
    if (!empty && roster.Count < 10 && rng.Next(2) == 0)
    {
        int i = rng.Next(fakeNames.Length);
        string id = i == fakeNames.Length - 1 ? "76561198000000003" : $"76561198000{1000000 + i * 7919:D7}"[..17];
        if (roster.All(p => p.SteamId != id))
            roster.Add((id, fakeNames[i], rng.Next(2) == 0 ? "CT" : "T", rng.Next(30)));
    }
    status["players"] = roster.Count;
    status["roster"] = new JsonArray(roster.Select(p =>
    {
        var row = new JsonObject { ["steamId"] = p.SteamId, ["name"] = p.Name, ["team"] = p.Team, ["score"] = p.Score, ["kills"] = p.Score / 2, ["deaths"] = Math.Max(0, p.Score / 3 - 1), ["ping"] = 20 + (int)(ulong.Parse(p.SteamId) % 60), ["country"] = FakeCountry(p.SteamId) };
        if (Has(2, 4, 1))
            row["assists"] = p.Score / 5;
        return (JsonNode)row;
    }).ToArray());
}
Churn();

using var socket = new ClientWebSocket();
socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
if (Environment.GetEnvironmentVariable("GMMPANEL_ACCESS_ID") is { Length: > 0 } accessId)
{
    socket.Options.SetRequestHeader("CF-Access-Client-Id", accessId);
    socket.Options.SetRequestHeader("CF-Access-Client-Secret", Environment.GetEnvironmentVariable("GMMPANEL_ACCESS_SECRET") ?? "");
}
socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);

try
{
    await socket.ConnectAsync(new Uri(url), CancellationToken.None);
}
catch (WebSocketException exception)
{
    Console.Error.WriteLine($"Couldn't connect: {exception.Message}");
    return 1;
}

var picks = new Dictionary<string, Dictionary<string, string>>();   // The Skins page: SteamID/team/weapon
DescribeSkins(true);
// K4-System: one set of ranks for all, but Retakes has its own, Test still uses SQLite and Surf doesn't have it
JsonNode k4 = status["data"]!.AsArray().First(d => (string?)d!["id"] == "k4system")!;
if (name == "Retakes")
    k4["database"] = "0A1B2C3D4E5F-retakes_";
else if (name == "Test")
{
    k4["available"] = false;
    k4["database"] = null;
    k4["lists"] = new JsonArray();
    k4["reason"] = "K4-System keeps its data in SQLite. The panel needs \"type\": \"mysql\" under storage in k4-system.jsonc.";
}
else if (name == "Surf")
    status["data"]!.AsArray().Remove(k4);
// VIPCore's VIPs, kept in memory: one ends soon, one was added while off the server (no name yet). Surf doesn't have VIPCore
var vips = new List<FakeVip>
{
    new("76561198000000003", "Dev Player", "Gold", DateTimeOffset.UtcNow.AddDays(12), DateTimeOffset.UtcNow.AddHours(-3)),
    new("76561198001007919", "Sam", "Silver", DateTimeOffset.UtcNow.AddHours(20), DateTimeOffset.UtcNow.AddDays(-2)),
    new("76561198001015838", "", "Silver", null, null)
};
if (name == "Surf")
    status["data"]!.AsArray().Remove(status["data"]!.AsArray().First(d => (string?)d!["id"] == "vipcore"));
// An older GameModeManager (--gmm) sends its own status: without what came after it
OlderAgent.Shape(status, gmmVersion);

// The panel turns off and refuses what Panel.Allow leaves out, so nothing outside it comes here to refuse
await Send(OlderAgent.Hello(name, gmmVersion, allow));
string? welcome = await Receive();
Console.WriteLine($"Panel: {welcome}");
if (welcome == null || !welcome.Contains("\"welcome\""))
    return 1;

await Send(message);

// The two timers below and the command loop take turns (InTurn): a ClientWebSocket sends one message at a time, and the
// status mustn't change while it's being sent
var turn = new SemaphoreSlim(1, 1);

// Every 30 s a fresh status, like the real agent's timer
_ = Task.Run(async () =>
{
    while (socket.State == WebSocketState.Open)
    {
        await Task.Delay(TimeSpan.FromSeconds(30));
        await InTurn(async () =>
        {
            Churn();
            await Send(message);
        });
    }
});

_ = Task.Run(async () =>
{
    while (socket.State == WebSocketState.Open)
    {
        await Task.Delay(TimeSpan.FromSeconds(12));
        await InTurn(async () =>
        {
            if (roster.Count == 0)
                return;
            var who = roster[rng.Next(roster.Count)];
            await Send(new { type = "chat", steamId = who.SteamId, name = who.Name, team = who.Team, text = fakeLines[rng.Next(fakeLines.Length)], teamOnly = rng.Next(4) == 0, at = DateTimeOffset.UtcNow });
        });
    }
});

while (true)
{
    string? text = await Receive();
    if (text == null)
        break;
    await InTurn(() => Answer(text));
}

Console.WriteLine("Disconnected.");
return 0;

async Task InTurn(Func<Task> work)
{
    await turn.WaitAsync();
    try
    {
        await work();
    }
    finally
    {
        turn.Release();
    }
}

// A command from the panel: does it, answers, and sends the changed status
async Task Answer(string text)
{
    JsonNode command = JsonNode.Parse(text)!;
    if ((string?)command["type"] != "command")
        return;

    string id = (string)command["id"]!;
    string what = (string)command["name"]!;
    JsonObject given = command["args"]?.AsObject() ?? new JsonObject();
    string Arg(string key) => (string?)given[key] ?? "";
    Console.WriteLine($"Command from {command["adminName"]}: {what} {given.ToJsonString()}");

    // Skins and the store came in GameModeManager 2.5.0: an older one (--gmm) doesn't know them
    if (!Has(2, 5, 0) && what is "skins" or "skin_set" or "store" or "store_do")
    {
        await Send(new { type = "result", id, ok = false, message = UnknownCommand });
        return;
    }

    object? followUp = null;
    string? output = null;
    object? data = null;
    (bool ok, string reply, AgentEvent? happened) = what switch
    {
        "change_mode" => Set("mode", Item("modes", Arg("mode")), AgentEvent.Mode),
        "set_next_mode" => SetNext("mode", Item("modes", Arg("mode"))),
        "random_mode" => Set("mode", Item("modes", "Deathmatch"), AgentEvent.Mode),
        "change_map" => Set("map", Item("maps", Arg("map")), AgentEvent.Map),
        "set_next_map" => SetNext("map", Item("maps", Arg("map"))),
        "random_map" => Set("map", Item("maps", "de_inferno"), AgentEvent.Map),
        "start_vote" => Vote(Arg("kind")),
        "set_setting" => SetSetting(Arg("setting"), Arg("on") == "true", out followUp),
        "set_value" => SetValue(Arg("setting"), Arg("value"), out followUp),
        "run_action" => (true, $"Ran {ActionLabel(Arg("action"))}.", AgentEvent.Action(ActionLabel(Arg("action")))),
        "start_warmup" => StartWarmup(Arg("mode")),
        "schedule_warmup" => Warmup(Arg("mode")),
        "end_warmup" => EndWarmup(),
        "pause" => Pause("Pending", "The match pauses when the next round starts."),
        "cancel_pause" => Pause("Running", "The pending pause is cancelled."),
        "unpause" => Pause("Running", "Match unpaused."),
        "timeout" => (true, $"{Arg("team").ToUpperInvariant()} timeout called.", null),
        "replay_round" => Replay(Backup(0)),
        "replay_last" => Replay(Backup(1)),
        "restore_round" => Replay(Arg("round")),
        "freeze" => Toggle(status["rounds"]!, "frozen", Arg("on") == "true", "Players frozen. The round clock stands still until they're unfrozen.", "Players unfrozen."),
        "end_round" => (true, "Round ended as a draw.", null),
        "restart_match" => (true, "Restarting the match.", null),
        "set_rotation" => SetRotation(Arg("key"), Arg("value"), Arg("save") == "true"),
        "matchzy" => MatchZy(Arg("action")),
        "console" => RunConsole(Arg("line"), out output),
        "set_hostname" => SetServer("hostname", Arg("value"), "The hostname"),
        "set_teamname" => SetServer(Arg("team") == "ct" ? "teamCt" : "teamT", Arg("value"), "The team name"),
        "plugin" => Plugin(Arg("action"), Arg("plugin")),
        "query" => Query(given, out data),
        "moderate" => Moderate(given),
        "whois" => Whois(Arg("steamid"), out data),
        "skins" => Skins((string)command["adminSteamId"]!, given, out data),
        "store" => StorePage((string)command["adminSteamId"]!, out data),
        "store_do" => StoreDo((string)command["adminSteamId"]!, Arg("action"), Arg("item")),
        "skin_set" => SaveSkin((string)command["adminSteamId"]!, given, out output),
        _ => (false, UnknownCommand, null)
    };

    await Send(new { type = "result", id, ok, message = reply, followUp, output, data });
    if (happened != null)
        await Send(new { type = "event", name = happened.Name, text = happened.Text, at = DateTimeOffset.UtcNow });
    await Send(message);
}

JsonNode? Item(string list, string key) => status[list]!.AsArray().FirstOrDefault(item => (string?)item!["name"] == key)?.DeepClone();

(bool, string, AgentEvent?) Set(string field, JsonNode? item, Func<string, AgentEvent> happened)
{
    if (item == null)
        return (false, $"That {field} isn't on this server.", null);
    JsonObject value = item.AsObject();
    value.Remove("maps");
    status[field] = value;
    string label = (string?)value[field == "map" ? "displayName" : "name"] ?? "";
    return (true, $"Changing the {field} to {label}.", happened((string?)value["name"] ?? ""));
}

(bool, string, AgentEvent?) SetNext(string field, JsonNode? item)
{
    if (item == null)
        return (false, $"That {field} isn't on this server.", null);
    string label = (string?)item[field == "map" ? "displayName" : "name"] ?? "";
    status["nextMap"] = label;
    return (true, $"Next {field} set to {label}.", AgentEvent.Next(label));
}

// The newest backup is this round, the one after it the last round
string? Backup(int index) => status["rounds"]!["backups"]!.AsArray().ElementAtOrDefault(index)?.ToString();

(bool, string, AgentEvent?) Replay(string? round) => round is { Length: > 0 }
    ? (true, $"Back to the start of round {round}.", AgentEvent.Round(round))
    : (false, "There's no backup for that round.", null);

// Like GameModeManager: a change that applies after a restart or next round comes back with the question its menus ask
object? FollowUpFor(JsonNode setting)
{
    string applies = (string?)setting["applies"] ?? "now";
    string name = (string?)setting["displayName"] ?? "";
    var rounds = status["rounds"]!;
    int current = (int)rounds["currentRound"]!;
    bool canReplay = rounds["backups"]!.AsArray().Any(round => (int)round! == current);
    return applies switch
    {
        "restart" => new { kind = "restart", settings = name, canReplay = false, canEndRound = false },
        "round" => new { kind = "round", settings = name, canReplay, canEndRound = (bool)rounds["canEndRound"]! },
        _ => null
    };
}

(bool, string, AgentEvent?) SetSetting(string key, bool on, out object? followUp)
{
    followUp = null;
    JsonNode? setting = status["settings"]!.AsArray().FirstOrDefault(item => (string?)item!["name"] == key);
    if (setting == null)
        return (false, "That setting isn't on this server.", null);
    setting["state"] = on ? "On" : "Off";
    followUp = FollowUpFor(setting);
    return (true, $"{setting["displayName"]} {(on ? "enabled" : "disabled")}.", AgentEvent.Setting($"{setting["displayName"]}", on));
}

(bool, string, AgentEvent?) SetValue(string key, string value, out object? followUp)
{
    followUp = null;
    JsonNode? setting = status["valueSettings"]!.AsArray().FirstOrDefault(item => (string?)item!["name"] == key);
    if (setting == null)
        return (false, "That setting isn't on this server.", null);
    setting["value"] = value;
    followUp = FollowUpFor(setting);
    return (true, $"{setting["displayName"]} set to {value}.", AgentEvent.Value($"{setting["displayName"]}", value));
}

(bool, string, AgentEvent?) Vote(string kind)
{
    status["voteInProgress"] = true;
    status["votes"]!["canStart"] = false;
    status["votes"]!["unavailable"] = "A vote is running.";
    status["votes"]!["canStartRandom"] = false;
    status["votes"]!["randomUnavailable"] = "A vote is running.";
    return (true, $"A {kind} vote started.", null);   // The event comes when a vote ends, and this one never does
}

(bool, string, AgentEvent?) StartWarmup(string mode)
{
    status["warmup"]!["running"] = true;
    status["warmup"]!["mode"] = mode;
    return (true, $"Warmup started: {mode}.", AgentEvent.WarmupStarted(mode));
}

(bool, string, AgentEvent?) Toggle(JsonNode node, string field, bool on, string onText, string offText)
{
    node[field] = on;
    return (true, on ? onText : offText, null);
}

(bool, string, AgentEvent?) SetRotation(string key, string value, bool save)
{
    var rotation = status["rotation"]!;
    rotation[key] = key switch
    {
        "interval" or "emptyMinutes" => JsonValue.Create(int.Parse(value)),
        "modeVote" => JsonValue.Create(value),
        _ => JsonValue.Create(value == "true")
    };
    // Worded as GameModeManager's PanelCommands words it
    bool on = value == "true";
    int.TryParse(value, out int number);
    string said = key switch
    {
        "maps" => $"Map rotation is {(on ? "on" : "off")}",
        "modes" => $"Mode rotation is {(on ? "on" : "off")}",
        "countSkipped" => $"Count skipped maps is {(on ? "on" : "off")}",
        "rtv" => $"RTV / Nominate is {(on ? "on" : "off")}",
        "whenEmpty" => $"Rotate when empty is {(on ? "on" : "off")}",
        "interval" => $"Change mode every {number} map{(number == 1 ? "" : "s")}",
        "emptyMinutes" => $"Empty server wait is {number} minute{(number == 1 ? "" : "s")}",
        "modeVote" => value == "vote" ? "Mode change is by player vote" : "Mode change is random",
        _ => $"{key} is now {value}"
    };
    return (true, save ? $"{said}, and saved in GameModeManager.json." : $"{said}. It lasts until the server restarts.", null);
}

(bool, string, AgentEvent?) MatchZy(string action)
{
    var mz = status["matchZy"]!;
    switch (action)
    {
        case "start": mz["live"] = true; mz["readyUp"] = false; break;
        case "end": mz["live"] = false; mz["paused"] = false; mz["readyUp"] = true; break;
        case "pause": mz["paused"] = true; break;
        case "unpause": mz["paused"] = false; break;
        case "practice": mz["practice"] = true; mz["readyUp"] = false; break;
        case "exitpractice": mz["practice"] = false; mz["readyUp"] = true; break;
        case "knife": mz["knifeRound"] = !(bool)mz["knifeRound"]!; break;
        case "playout": mz["playout"] = !(bool)mz["playout"]!; break;
        case "whitelist": mz["whitelist"] = !(bool)mz["whitelist"]!; break;
    }
    return (true, $"MatchZy: {action}.", null);
}

(bool, string, AgentEvent?) RunConsole(string line, out string? output)
{
    output = line.Trim().ToLowerInvariant() switch
    {
        "status" => "hostname: Example Community | Casual\nversion : 1.40.8.1/14081 secure\nudp/ip  : 0.0.0.0:27015\nmap     : de_dust2\nplayers : 7 humans, 0 bots (16 max)\n# userid name   ping\n#  2 \"Alex\"      24\n#  3 \"Sam\"       31",
        "css_plugins list" => "  [#1:LOADED]: \"GameModeManager\" (2.4.0)\n  [#2:LOADED]: \"MenuManagerCore\" (1.3.01)\n  [#3:LOADED]: \"GG1MapChooser\" (1.9.4)",
        _ => ""
    };
    return (true, "Sent.", null);
}

(bool, string, AgentEvent?) SetServer(string field, string value, string what)
{
    status["server"]![field] = value;
    return (true, value.Length == 0 ? $"{what} is back to the default." : $"{what} is now {value}. It lasts until the server restarts.", null);
}

// As the agent does: WeaponPaints loaded or not. The stand-in called Surf has a database of its own, so the panel's warning shows
void DescribeSkins(bool loaded)
{
    // Not there before GameModeManager 2.5.0 (--gmm)
    if (status["data"]!.AsArray().FirstOrDefault(d => (string?)d!["id"] == "weaponpaints") is not { } source)
        return;
    source["available"] = loaded;
    source["reason"] = loaded ? null : "WeaponPaints isn't loaded.";
    source["database"] = loaded ? name == "Surf" ? "5F4E3D2C1B0A" : "0A1B2C3D4E5F" : null;
}

(bool, string, AgentEvent?) Plugin(string action, string name)
{
    JsonNode? plugin = status["plugins"]!.AsArray().FirstOrDefault(p => (string?)p!["name"] == name);
    if (plugin == null)
        return (false, "That plugin isn't on this server.", null);
    plugin["state"] = action == "unload" ? "unloaded" : "loaded";
    if (plugin["name"]!.ToString() == "WeaponPaints")
        DescribeSkins(action != "unload");
    return (true, action switch
    {
        "unload" => $"Unloading {name}.",
        "reload" => $"Reloading {name}. Plugins that use Harmony need a full restart to pick up a new DLL.",
        _ => $"Loading {name}."
    }, null);
}

// Sample rows for the Moderation page, so its tables, search and paging can be tried without a database
(bool, string, AgentEvent?) Query(JsonObject a, out object? page)
{
    page = null;
    string source = (string?)a["source"] ?? "", list = (string?)a["list"] ?? "";
    string search = ((string?)a["search"] ?? "").ToLowerInvariant();
    string filter = (string?)a["filter"] ?? "active";
    int number = int.TryParse((string?)a["page"], out int n) ? n : 1;
    var all = SampleRows(source, list, out var columns, int.TryParse((string?)a["min"], out int min) && min is >= 1 and <= 100000 ? min : 100)
        // Linked accounts: the other accounts on the sample player's IPs, for one of those players (the search is their SteamID)
        .Where(row => list != "linked" || search is "76561198000000003" or "76561198001000000" or "76561198001000077" && row["steamid"] != search)
        .Where(row => list == "linked" || search.Length == 0 || row.Values.Any(v => v != null && v.ToLowerInvariant().Contains(search)))
        .Where(row => list is "linked" or "evaders" || filter != "active" || !row.ContainsKey("status") || row["status"] == "ACTIVE")
        .ToList();
    if (columns.Count == 0)
        return (false, "That list isn't offered.", null);
    const int size = 25;
    // A ban's origin (the server that issued it) came in GameModeManager 2.7.0
    if (!Has(2, 7, 0))
        all.ForEach(row => row.Remove("origin"));
    page = new { columns, rows = all.Skip((number - 1) * size).Take(size), page = number, pageSize = size, total = all.Count };
    return (true, "", null);
}

// min: the kills the K/D and HS% boards need, as the panel sends it
List<Dictionary<string, string?>> SampleRows(string source, string list, out List<object> columns, int min = 100)
{
    object Col(string key, string label, string kind = "text") => new { key, label, kind };
    string[] names = { "Alex", "Sam", "Jordan", "Riley", "Casey", "Morgan", "Taylor", "Jamie", "Avery", "Quinn", "Drew", "Rowan" };
    string[] reasons = { "Cheating", "Toxic chat", "Mic spam", "Team killing", "Griefing", "Advertising", "" };
    string Steam(int i) => $"7656119800{(1000000 + i * 7919) % 10000000:D7}";
    string When(int i) => DateTime.UtcNow.AddHours(-i * 9).ToString("yyyy-MM-dd HH:mm");
    columns = new List<object>();
    var rows = new List<Dictionary<string, string?>>();
    switch ($"{source}/{list}")
    {
        case "server/players":
            columns.AddRange(new[] { Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("team", "Team"), Col("score", "Score", "number"), Col("kills", "K", "number"), Col("deaths", "D", "number"), Col("ping", "Ping", "number") });
            foreach (var p in roster)
                rows.Add(new() { ["name"] = p.Name, ["steamid"] = p.SteamId, ["team"] = p.Team, ["score"] = p.Score.ToString(), ["kills"] = (p.Score / 2).ToString(), ["deaths"] = (p.Score % 7).ToString(), ["ping"] = (20 + p.Score * 3 % 60).ToString() });
            break;
        case "server/admins":
            columns.AddRange(new[] { Col("name", "Admin"), Col("steamid", "SteamID", "steamid"), Col("groups", "Groups"), Col("flags", "Flags"), Col("immunity", "Immunity", "number") });
            rows.Add(new() { ["name"] = "", ["steamid"] = "76561198000000002", ["groups"] = "#admin", ["flags"] = "@css/ban @css/changemap @css/cvar @css/generic @css/kick @css/rcon", ["immunity"] = "50" });
            rows.Add(new() { ["name"] = "", ["steamid"] = "76561198000000001", ["groups"] = "#moderator", ["flags"] = "@css/chat @css/generic @css/kick", ["immunity"] = "20" });
            break;
        case "server/groups":
            columns.AddRange(new[] { Col("group", "Group"), Col("immunity", "Immunity", "number"), Col("flags", "Flags") });
            rows.Add(new() { ["group"] = "#admin", ["immunity"] = "50", ["flags"] = "@css/ban @css/changemap @css/cvar @css/generic @css/kick @css/rcon" });
            rows.Add(new() { ["group"] = "#moderator", ["immunity"] = "20", ["flags"] = "@css/chat @css/generic @css/kick" });
            break;
        case "simpleadmin/bans":
        case "simpleadmin/warns":
        case "simpleadmin/mutes":
            bool mutes = list == "mutes";
            columns.AddRange(new[] { Col("name", "Player"), Col("steamid", "SteamID", "steamid") });
            if (mutes) columns.Add(Col("type", "Type"));
            columns.AddRange(new[] { Col("reason", "Reason"), Col("admin", "Admin"), Col("created", "Issued", "time"), Col("length", "Length"), Col("status", "Status", "status") });
            for (int i = 0; i < (list == "bans" ? 63 : list == "mutes" ? 31 : 12); i++)
            {
                var row = new Dictionary<string, string?>
                {
                    ["name"] = names[i % names.Length] + (i >= names.Length ? (i / names.Length).ToString() : ""),
                    ["steamid"] = Steam(i),
                    ["reason"] = reasons[i % reasons.Length],
                    ["admin"] = i % 3 == 0 ? "Console" : "Admin",
                    ["created"] = When(i),
                    ["length"] = i % 5 == 0 ? "Permanent" : (i % 4 + 1) == 1 ? "1 hour" : $"{i % 4 + 1} hours",   // As the agent writes them (PluginDatabase.Minutes)
                    // Issued 9 hours apart, a few hours long: only a permanent one or the newest still runs, as the agent tells them apart
                    ["status"] = i % 4 == 3 ? (mutes ? "UNMUTED" : list == "bans" ? "UNBANNED" : "EXPIRED") : i % 4 == 2 || i > 0 && i % 5 != 0 ? "EXPIRED" : "ACTIVE"
                };
                if (mutes) row["type"] = new[] { "MUTE", "GAG", "SILENCE" }[i % 3];
                // Bans: as the agent sends it, from the ban's IP. Mutes and warnings: a live server's players were on when muted, so
                // the panel's history has their country; these made-up players were never on, so the demo sends it
                row["country"] = FakeCountry(row["steamid"]!);
                if (list == "bans") row["origin"] = AddressOf(new[] { "Production", "Deathmatch", "Surf" }[i % 3]);   // The server that issued it
                rows.Add(row);
            }
            // The sample player (...003) has an active ban, from Production, so My profile's appeal form can be tried: the appeal
            // goes to Production's staff (...005 moderates there only)
            if (list == "bans")
                rows.Insert(0, new() { ["name"] = "Dev Player", ["steamid"] = "76561198000000003", ["reason"] = "Toxic chat", ["admin"] = "Admin", ["created"] = When(0), ["length"] = "1 day", ["status"] = "ACTIVE", ["origin"] = AddressOf("Production") });
            break;
        case "simpleadmin/linked":
            // The sample player (...003, banned) shares IPs with two accounts, one of them banned too; IPs are never sent
            columns.AddRange(new[] { Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("shared", "Shared IPs", "number"), Col("lastseen", "Last seen", "time"), Col("status", "Status", "status") });
            rows.Add(new() { ["name"] = "xX_Smurf_Xx", ["steamid"] = "76561198001000000", ["shared"] = "2", ["lastseen"] = When(1), ["status"] = "BANNED" });
            rows.Add(new() { ["name"] = "Dev Player", ["steamid"] = "76561198000000003", ["shared"] = "2", ["lastseen"] = When(2), ["status"] = "BANNED" });
            rows.Add(new() { ["name"] = "Little Brother", ["steamid"] = "76561198001000077", ["shared"] = "1", ["lastseen"] = When(5), ["status"] = "" });
            break;
        case "simpleadmin/evaders":
            // Accounts with no ban that used a banned account's IP since its ban, in the last 30 days
            columns.AddRange(new[] { Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("banned", "Banned account"), Col("shared", "Shared IPs", "number"), Col("lastseen", "Last seen", "time") });
            rows.Add(new() { ["name"] = "Little Brother", ["steamid"] = "76561198001000077", ["banned"] = "Dev Player", ["shared"] = "1", ["lastseen"] = When(0) });
            rows.Add(new() { ["name"] = "fresh_acc_2", ["steamid"] = "76561198001000078", ["banned"] = "Toxic Tim", ["shared"] = "3", ["lastseen"] = When(3) });
            rows.Add(new() { ["name"] = "Night Owl", ["steamid"] = "76561198001000079", ["banned"] = "Cheater McGee", ["shared"] = "1", ["lastseen"] = When(9) });
            break;
        case "simpleadmin/admins":
            columns.AddRange(new[] { Col("name", "Admin"), Col("steamid", "SteamID", "steamid"), Col("group", "Group"), Col("flags", "Flags"), Col("immunity", "Immunity", "number"), Col("ends", "Ends", "time") });
            for (int i = 0; i < 6; i++)
                rows.Add(new() { ["name"] = names[(i + 5) % names.Length], ["steamid"] = Steam(i + 300), ["group"] = i == 0 ? "" : i < 3 ? "#admin" : "#moderator",
                    ["flags"] = i == 0 ? "@css/root" : "", ["immunity"] = i == 0 ? "100" : i < 3 ? "50" : "20", ["ends"] = i == 5 ? DateTime.UtcNow.AddDays(14).ToString("yyyy-MM-dd HH:mm") : "Never" });
            break;
        case "k4system/ranks":
        case "k4system/player":
            // The sample player, then the rest, with points falling; Retakes' own ranks are fewer and lower
            (string Title, int Points, int Number)[] ladder = { ("None", 0, 0), ("Silver I", 500, 1), ("Silver Elite", 7500, 5), ("Gold Nova I", 15000, 7), ("Master Guardian I", 35000, 11), ("Legendary Eagle", 70000, 15), ("Global Elite", 150000, 18) };
            columns.AddRange(new[] { Col("place", "#", "number"), Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("rank", "Rank"), Col("points", "Points", "number"), Col("lastseen", "Last seen", "time") });
            for (int i = 0; i < (name == "Retakes" ? 9 : 64); i++)
            {
                int points = (name == "Retakes" ? 12000 : 163400) * 10 / (10 + i * 3);
                int next = Array.FindIndex(ladder, l => l.Points > points);
                rows.Add(new()
                {
                    ["place"] = (i + 1).ToString(), ["name"] = i == 4 ? "Dev Player" : i == 7 ? "Dev Owner" : names[i % names.Length] + (i >= names.Length ? (i / names.Length).ToString() : ""),
                    ["steamid"] = i == 4 ? "76561198000000003" : i == 7 ? "76561198000000000" : Steam(i), ["rank"] = ladder.Last(l => l.Points <= points).Title, ["rank.no"] = ladder.Last(l => l.Points <= points).Number.ToString(), ["points"] = points.ToString("N0"), ["lastseen"] = When(i),
                    ["next"] = next < 0 ? null : ladder[next].Title, ["togo"] = next < 0 ? null : (ladder[next].Points - points).ToString("N0"), ["streak"] = "4"
                });
            }
            break;
        case "k4system/missions":
            columns.AddRange(new[] { Col("steamid", "SteamID", "steamid"), Col("difficulty", "Difficulty"), Col("mission", "Mission"), Col("progress", "Progress", "number"), Col("target", "Target", "number"), Col("reward", "Points", "number"), Col("done", "Done") });
            DateTimeOffset day = new(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero);
            foreach (string who in new[] { "76561198000000000", "76561198000000003" })   // The sample owner and player
            foreach (var (level, text, progress, target, reward, icon) in new[] { ("easy", "Get 15 kills", 15, 15, 150, "kill"), ("medium", "Earn 3 MVPs", 1, 3, 300, "stat_mvps"), ("hard", "Get 10 kills with the AWP", 3, 10, 600, "awp"), ("weekly", "Get 300 kills", 71, 300, 2500, "kill") })
                rows.Add(new() { ["steamid"] = who, ["difficulty"] = level, ["mission"] = text, ["icon"] = icon, ["progress"] = progress.ToString(), ["target"] = target.ToString(), ["reward"] = reward.ToString(),
                    ["done"] = progress >= target ? "yes" : "", ["ends.at"] = (level == "weekly" ? day.AddDays(3) : day).ToUnixTimeSeconds().ToString() });
            break;
        case "k4system/pool":
            // Every mission there is, easiest first, with the store credits it also pays (only sent while GMM's MissionCredits is on)
            columns.AddRange(new[] { Col("difficulty", "Difficulty"), Col("mission", "Mission"), Col("target", "Target", "number"), Col("reward", "Points", "number"), Col("credits", "Credits", "number") });
            DateTimeOffset tomorrow = new(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero);
            int daysToMonday = ((int)DayOfWeek.Monday - (int)DateTime.UtcNow.DayOfWeek + 7) % 7;
            foreach (var (level, text, target, reward, credits, icon) in new[]
            {
                ("easy", "Get 15 kills", 15, 150, 50, "kill"), ("easy", "Win 5 rounds", 5, 150, 50, "trophy"), ("easy", "Play for 30 minutes", 30, 150, 50, "clock"),
                ("medium", "Earn 3 MVPs", 3, 300, 100, "stat_mvps"), ("medium", "Get 8 headshot kills", 8, 300, 100, "kill_headshot"), ("medium", "Get 5 kills with the AK-47", 5, 300, 100, "ak47"),
                ("hard", "Get 10 kills with the AWP", 10, 600, 200, "awp"), ("hard", "Win 2 clutches", 2, 600, 200, "multipleenemieshere"),
                ("weekly", "Get 300 kills", 300, 2500, 500, "kill"), ("weekly", "Plant the bomb 25 times", 25, 2500, 500, "bomb_c4")
            })
                rows.Add(new() { ["difficulty"] = level, ["mission"] = text, ["icon"] = icon, ["target"] = target.ToString(), ["reward"] = reward.ToString(),
                    ["credits"] = credits.ToString(), ["ends.at"] = (level == "weekly" ? tomorrow.AddDays(daysToMonday == 0 ? 6 : daysToMonday - 1) : tomorrow).ToUnixTimeSeconds().ToString() });
            break;
        case "k4system/top":
            columns.AddRange(new[] { Col("place", "#", "number"), Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("completed", "Completed", "number"), Col("streak", "Streak", "number") });
            for (int i = 0; i < 31; i++)
                rows.Add(new() { ["place"] = (i + 1).ToString(), ["name"] = i == 2 ? "Dev Owner" : i == 5 ? "Dev Player" : names[i % names.Length] + (i >= names.Length ? (i / names.Length).ToString() : ""),
                    ["steamid"] = i == 2 ? "76561198000000000" : i == 5 ? "76561198000000003" : Steam(i), ["completed"] = (40 - i).ToString(), ["streak"] = (i % 4 == 3 ? 0 : 13 - i / 3).ToString() });
            break;
        case "k4system/completed":
            columns.AddRange(new[] { Col("steamid", "SteamID", "steamid"), Col("difficulty", "Difficulty"), Col("mission", "Mission"), Col("reward", "Points", "number"), Col("done", "Done") });
            foreach (string who in new[] { "76561198000000000", "76561198000000003" })   // The sample owner and player
            foreach (var (ago, level, text, reward, icon) in new[] { (0, "easy", "Get 15 kills", 150, "kill"), (1, "easy", "Win 5 rounds", 150, "trophy"), (1, "medium", "Get 8 headshot kills", 300, "kill_headshot"), (3, "hard", "Win 2 clutches", 600, "multipleenemieshere"), (6, "weekly", "Plant the bomb 25 times", 2500, "bomb_c4") })
                rows.Add(new() { ["steamid"] = who, ["difficulty"] = level, ["mission"] = text, ["icon"] = icon, ["reward"] = reward.ToString(), ["done"] = "yes", ["day"] = DateTime.UtcNow.AddDays(-ago).ToString("yyyy-MM-dd") });
            break;
        case "k4system/stats":
        case "k4system/statboard":
        case "k4system/kdboard":
        case "k4system/hsboard":
            // Most kills first; the sample owner and player are on it. The K/D and HS% boards: the same players with min kills
            // or more, best rate first, ties sharing a place (so the lucky few with 3 kills and no deaths aren't on them)
            columns.AddRange(new[] { Col("place", "#", "number"), Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("kills", "Kills", "number"), Col("deaths", "Deaths", "number"),
                Col("assists", "Assists", "number"), Col("headshots", "Headshots", "number"), Col("mvp", "MVPs", "number"), Col("lastseen", "Last seen", "time") });
            for (int i = 0; i < 40; i++)
            {
                int kills = 9000 * 10 / (10 + i * 2), deaths = kills * (70 + (i * 37) % 70) / 100, rounds = deaths * 2 + 40;
                rows.Add(new()
                {
                    ["place"] = (i + 1).ToString(), ["name"] = i == 3 ? "Dev Player" : i == 6 ? "Dev Owner" : names[i % names.Length] + (i >= names.Length ? (i / names.Length).ToString() : ""),
                    ["steamid"] = i == 3 ? "76561198000000003" : i == 6 ? "76561198000000000" : Steam(i), ["kills"] = kills.ToString(), ["deaths"] = deaths.ToString(), ["assists"] = (kills / 4).ToString(),
                    ["headshots"] = (kills * (25 + (i * 13) % 35) / 100).ToString(), ["mvp"] = (kills / 12).ToString(), ["lastseen"] = When(i), ["firstblood"] = (kills / 9).ToString(),
                    ["round_win"] = (rounds * (40 + (i * 7) % 25) / 100).ToString(), ["round_lose"] = (rounds * (60 - (i * 7) % 25) / 100).ToString(), ["game_win"] = (rounds / 30).ToString(),
                    ["game_lose"] = (rounds / 34).ToString(), ["rounds_overall"] = rounds.ToString(), ["shoots"] = (kills * 11).ToString(), ["hits_given"] = (kills * 3).ToString(), ["played"] = (rounds * 110).ToString()
                });
            }
            foreach (var (lucky, kills) in new[] { ("Fresh", 12), ("One Tap", 7), ("Lucky", 3) })
                rows.Add(new() { ["place"] = (rows.Count + 1).ToString(), ["name"] = lucky, ["steamid"] = Steam(rows.Count + 500), ["kills"] = kills.ToString(), ["deaths"] = "0", ["assists"] = "0",
                    ["headshots"] = kills.ToString(), ["mvp"] = "1", ["lastseen"] = When(1), ["firstblood"] = "1", ["round_win"] = "3", ["round_lose"] = "1", ["game_win"] = "0", ["game_lose"] = "0",
                    ["rounds_overall"] = "4", ["shoots"] = (kills * 3).ToString(), ["hits_given"] = kills.ToString(), ["played"] = "600" });
            if (list is "kdboard" or "hsboard")
            {
                double Rate(Dictionary<string, string?> r) => list == "kdboard" ? double.Parse(r["kills"]!) / Math.Max(1, double.Parse(r["deaths"]!)) : double.Parse(r["headshots"]!) / double.Parse(r["kills"]!);
                rows = rows.Where(r => int.Parse(r["kills"]!) >= min).OrderByDescending(r => Math.Round(Rate(r), 4)).ThenByDescending(r => int.Parse(r["kills"]!)).ToList();
                for (int i = 0; i < rows.Count; i++)
                    rows[i]["place"] = (i > 0 && Math.Round(Rate(rows[i]), 4) == Math.Round(Rate(rows[i - 1]), 4) ? rows[i - 1]["place"] : (i + 1).ToString());
            }
            break;
        case "k4system/achievements":
        case "k4system/allachievements":
            // K4's shipped list; the sample owner and player have the first few
            columns.AddRange(new[] { Col("name", "Achievement"), Col("goal", "Goal"), Col("target", "Target", "number"), Col("points", "Points", "number"), Col("players", "Players", "number") });
            var shipped = new[]
            {
                ("First Hundred", "Get 100 kills", 100, 100, "kill", 840), ("Veteran", "Get 1000 kills", 1000, 500, "kill", 212), ("Legend", "Get 10000 kills", 10000, 2500, "kill", 3),
                ("Sharpshooter", "Get 100 headshot kills", 100, 150, "kill_headshot", 610), ("Headhunter", "Get 1000 headshot kills", 1000, 750, "kill_headshot", 64),
                ("Team Player", "Get 500 assists", 500, 300, "stat_assists", 120), ("Most Valuable", "Earn 50 MVPs", 50, 300, "stat_mvps", 301), ("Champion", "Win 50 matches", 50, 500, "winner_ribbon", 41),
                ("Demolition Expert", "Plant the bomb 100 times", 100, 300, "bomb_c4", 88), ("No Scope Needed", "Get 25 no-scope kills", 25, 250, "awp", 57),
                ("Regular", "Play 10 hours", 10, 200, "clock", 455), ("Week of Missions", "Finish all daily missions 7 days in a row", 7, 1000, "icon_star", 19)
            };
            int[] mine = { 100, 1000, 1840, 100, 512, 233, 50, 31, 12, 25, 10, 4 };
            for (int i = 0; i < shipped.Length; i++)
            {
                var (title, goal, target, points, icon, players) = shipped[i];
                if (list == "allachievements")
                    rows.Add(new() { ["name"] = title, ["goal"] = goal, ["target"] = target.ToString(), ["points"] = points.ToString(), ["icon"] = icon, ["players"] = players.ToString() });
                else
                    foreach (string who in new[] { "76561198000000000", "76561198000000003" })
                        rows.Add(new() { ["steamid"] = who, ["name"] = title, ["goal"] = goal, ["target"] = target.ToString(), ["points"] = points.ToString(), ["icon"] = icon,
                            ["progress"] = Math.Min(mine[i], target * 3).ToString(), ["unlocked"] = mine[i] >= target ? DateTime.UtcNow.AddDays(-i * 9).ToString("yyyy-MM-dd HH:mm") : "" });
            }
            break;
        case "vipcore/vips":
            columns.AddRange(new[] { Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("group", "Group"), Col("ends", "Ends", "time"), Col("visit", "Last visit", "time") });
            string Moment(DateTimeOffset? at) => at?.UtcDateTime.ToString("yyyy-MM-dd HH:mm") ?? "Never";
            foreach (FakeVip vip in vips.OrderBy(v => v.Ends ?? DateTimeOffset.MaxValue))
                rows.Add(new() { ["name"] = vip.Name, ["steamid"] = vip.SteamId, ["group"] = vip.Group, ["ends"] = Moment(vip.Ends), ["ends.at"] = vip.Ends?.ToUnixTimeSeconds().ToString(),
                    ["visit"] = Moment(vip.Visit), ["visit.at"] = vip.Visit?.ToUnixTimeSeconds().ToString() });
            break;
        case "simpleadmin/groups":
            columns.AddRange(new[] { Col("group", "Group"), Col("immunity", "Immunity", "number"), Col("flags", "Flags"), Col("members", "Admins", "number") });
            rows.Add(new() { ["group"] = "#admin", ["immunity"] = "50", ["flags"] = "@css/ban @css/changemap @css/generic @css/kick @css/slay", ["members"] = "2" });
            rows.Add(new() { ["group"] = "#moderator", ["immunity"] = "20", ["flags"] = "@css/chat @css/generic @css/kick", ["members"] = "3" });
            break;
    }
    return rows;
}

// WeaponPaints, for the Skins page: a few of its items, and each player's picks kept in memory. Same rows as the real agent
List<(string Kind, int Weapon, string Name, int Paint, string Finish, string File)> SkinItems() => new()
{
    ("weapon", 7, "AK-47", 0, "Default", "weapon_ak47"), ("weapon", 7, "AK-47", 1449, "AUTOEXEC", "weapon_ak47-1449"), ("weapon", 7, "AK-47", 1425, "Crane Flight", "weapon_ak47-1425"),
    ("weapon", 7, "AK-47", 1207, "Searing Rage", "weapon_ak47-1207"),
    ("weapon", 7, "AK-47", 113, "The Outsiders", "weapon_ak47-113"),
    ("weapon", 7, "AK-47", 1171, "Inheritance", "weapon_ak47-1171"),
    ("weapon", 7, "AK-47", 456, "Hydroponic", "weapon_ak47-456"),
    ("weapon", 7, "AK-47", 394, "Cartel", "weapon_ak47-394"),
    ("weapon", 7, "AK-47", 44, "Case Hardened", "weapon_ak47-44"),
    ("weapon", 7, "AK-47", 941, "Phantom Disruptor", "weapon_ak47-941"),
    ("weapon", 7, "AK-47", 600, "Neon Revolution", "weapon_ak47-600"),
    ("weapon", 7, "AK-47", 959, "Legion of Anubis", "weapon_ak47-959"),
    ("weapon", 7, "AK-47", 801, "Asiimov", "weapon_ak47-801"),
    ("weapon", 7, "AK-47", 836, "Uncharted", "weapon_ak47-836"),
    ("weapon", 7, "AK-47", 282, "Redline", "weapon_ak47-282"),
    ("weapon", 7, "AK-47", 1143, "Ice Coaled", "weapon_ak47-1143"),
    ("weapon", 7, "AK-47", 474, "Aquamarine Revenge", "weapon_ak47-474"),
    ("weapon", 7, "AK-47", 422, "Elite Build", "weapon_ak47-422"),
    ("weapon", 7, "AK-47", 1141, "Nightwish", "weapon_ak47-1141"),
    ("weapon", 7, "AK-47", 506, "Point Disarray", "weapon_ak47-506"),
    ("weapon", 7, "AK-47", 302, "Vulcan", "weapon_ak47-302"),
    ("weapon", 7, "AK-47", 490, "Frontside Misty", "weapon_ak47-490"),
    ("weapon", 7, "AK-47", 1221, "Head Shot", "weapon_ak47-1221"),
    ("weapon", 7, "AK-47", 724, "Wild Lotus", "weapon_ak47-724"),
    ("weapon", 7, "AK-47", 1018, "Panthera onca", "weapon_ak47-1018"),
    ("weapon", 7, "AK-47", 707, "Neon Rider", "weapon_ak47-707"),
    ("weapon", 7, "AK-47", 1004, "X-Ray", "weapon_ak47-1004"),
    ("weapon", 13, "Galil AR", 0, "Default", "weapon_galilar"),
    ("weapon", 13, "Galil AR", 246, "Amber Fade", "weapon_galilar-246"),
    ("weapon", 13, "Galil AR", 460, "Aqua Terrace", "weapon_galilar-460"),
    ("weapon", 13, "Galil AR", 216, "Blue Titanium", "weapon_galilar-216"),
    ("weapon", 39, "SG 553", 0, "Default", "weapon_sg556"),
    ("weapon", 39, "SG 553", 765, "Desert Blossom", "weapon_sg556-765"),
    ("weapon", 39, "SG 553", 1022, "Lush Ruins", "weapon_sg556-1022"),
    ("weapon", 39, "SG 553", 61, "Hypnotic", "weapon_sg556-61"),
    ("weapon", 4, "Glock-18", 0, "Default", "weapon_glock"),
    ("weapon", 4, "Glock-18", 38, "Fade", "weapon_glock-38"),
    ("weapon", 4, "Glock-18", 694, "Moonrise", "weapon_glock-694"),
    ("weapon", 4, "Glock-18", 799, "High Beam", "weapon_glock-799"),
    ("weapon", 17, "MAC-10", 0, "Default", "weapon_mac10"),
    ("weapon", 17, "MAC-10", 38, "Fade", "weapon_mac10-38"),
    ("weapon", 17, "MAC-10", 246, "Amber Fade", "weapon_mac10-246"),
    ("weapon", 17, "MAC-10", 651, "Last Dive", "weapon_mac10-651"),
    ("weapon", 19, "P90", 0, "Default", "weapon_p90"),
    ("weapon", 19, "P90", 1020, "Ancient Earth", "weapon_p90-1020"),
    ("weapon", 19, "P90", 759, "Astral Jörmungandr", "weapon_p90-759"),
    ("weapon", 19, "P90", 67, "Cold Blooded", "weapon_p90-67"),
    ("weapon", 35, "Nova", 0, "Default", "weapon_nova"),
    ("weapon", 35, "Nova", 298, "Army Sheen", "weapon_nova-298"),
    ("weapon", 35, "Nova", 214, "Graphite", "weapon_nova-214"),
    ("weapon", 35, "Nova", 248, "Red Quartz", "weapon_nova-248"),
    ("weapon", 28, "Negev", 0, "Default", "weapon_negev"),
    ("weapon", 28, "Negev", 298, "Army Sheen", "weapon_negev-298"),
    ("weapon", 28, "Negev", 432, "Man-o'-war", "weapon_negev-432"),
    ("weapon", 28, "Negev", 28, "Anodized Navy", "weapon_negev-28"),
    ("weapon", 40, "SSG 08", 0, "Default", "weapon_ssg08"),
    ("weapon", 40, "SSG 08", 253, "Acid Fade", "weapon_ssg08-253"),
    ("weapon", 40, "SSG 08", 70, "Carbon Fiber", "weapon_ssg08-70"),
    ("weapon", 40, "SSG 08", 996, "Threat Detected", "weapon_ssg08-996"),
    ("weapon", 10, "FAMAS", 0, "Default", "weapon_famas"),
    ("weapon", 10, "FAMAS", 1066, "Faulty Wiring", "weapon_famas-1066"),
    ("weapon", 10, "FAMAS", 477, "Neural Net", "weapon_famas-477"),
    ("weapon", 10, "FAMAS", 1053, "Meltdown", "weapon_famas-1053"),
    ("weapon", 34, "MP9", 0, "Default", "weapon_mp9"),
    ("weapon", 34, "MP9", 630, "Sand Scale", "weapon_mp9-630"),
    ("weapon", 34, "MP9", 1094, "Mount Fuji", "weapon_mp9-1094"),
    ("weapon", 34, "MP9", 448, "Pandora's Box", "weapon_mp9-448"),
    ("weapon", 1, "Desert Eagle", 0, "Default", "weapon_deagle"),
    ("weapon", 1, "Desert Eagle", 37, "Blaze", "weapon_deagle-37"),
    ("weapon", 1, "Desert Eagle", 61, "Hypnotic", "weapon_deagle-61"),
    ("weapon", 1, "Desert Eagle", 425, "Bronze Deco", "weapon_deagle-425"),
    ("weapon", 9, "AWP", 0, "Default", "weapon_awp"),
    ("weapon", 9, "AWP", 1026, "Fade", "weapon_awp-1026"),
    ("weapon", 9, "AWP", 395, "Man-o'-war", "weapon_awp-395"),
    ("weapon", 9, "AWP", 718, "PAW", "weapon_awp-718"),
    ("weapon", 61, "USP-S", 0, "Default", "weapon_usp_silencer"),
    ("weapon", 61, "USP-S", 818, "Purple DDPAT", "weapon_usp_silencer-818"),
    ("weapon", 61, "USP-S", 221, "Serum", "weapon_usp_silencer-221"),
    ("weapon", 61, "USP-S", 1027, "Target Acquired", "weapon_usp_silencer-1027"),
    ("weapon", 16, "M4A4", 0, "Default", "weapon_m4a1"),
    ("weapon", 16, "M4A4", 780, "Mainframe", "weapon_m4a1-780"),
    ("weapon", 16, "M4A4", 471, "Daybreak", "weapon_m4a1-471"),
    ("weapon", 16, "M4A4", 155, "Bullet Rain", "weapon_m4a1-155"),
    ("knife", 507, "Karambit", 0, "Default", "weapon_knife_karambit"),
    ("knife", 507, "Karambit", 38, "Fade", "weapon_knife_karambit-38"),
    ("knife", 507, "Karambit", 417, "Doppler", "weapon_knife_karambit-417"),
    ("knife", 507, "Karambit", 418, "Doppler", "weapon_knife_karambit-418"),
    ("knife", 515, "Butterfly Knife", 0, "Default", "weapon_knife_butterfly"),
    ("knife", 515, "Butterfly Knife", 38, "Fade", "weapon_knife_butterfly-38"),
    ("knife", 515, "Butterfly Knife", 617, "Doppler", "weapon_knife_butterfly-617"),
    ("knife", 515, "Butterfly Knife", 418, "Doppler", "weapon_knife_butterfly-418"),
    ("gloves", 5032, "Hand Wraps", 10010, "Spruce DDPAT", "leather_handwraps-10010"),
    ("gloves", 5032, "Hand Wraps", 10081, "Desert Shamagh", "leather_handwraps-10081"),
    ("gloves", 5032, "Hand Wraps", 10036, "Badlands", "leather_handwraps-10036"),
    ("gloves", 5032, "Hand Wraps", 10084, "CAUTION!", "leather_handwraps-10084"),
    ("gloves", 5030, "Sport Gloves", 1405, "Violet Beadwork", "sporty_gloves-1405"),
    ("gloves", 5030, "Sport Gloves", 1406, "Frosty", "sporty_gloves-1406"),
    ("gloves", 5030, "Sport Gloves", 1407, "Blaze", "sporty_gloves-1407"),
    ("gloves", 5030, "Sport Gloves", 1408, "Creme Pinstripe", "sporty_gloves-1408"),
    ("agent", -1, "Agent", 4613, "Bloody Darryl The Strapped | The Professionals", "agent-4613"),
    ("agent", -1, "Agent", 4619, "'Blueberries' Buckshot | NSWC SEAL", "agent-4619"),
    ("agent", -1, "Agent", 4680, "'Two Times' McCoy | TACP Cavalry", "agent-4680"),
    ("agent", -1, "Agent", 4711, "Cmdr. Mae 'Dead Cold' Jamison | SWAT", "agent-4711"),
    ("agent", -1, "Agent", 4712, "1st Lieutenant Farlow | SWAT", "agent-4712"),
    ("agent", -1, "Agent", 4713, "John 'Van Healen' Kask | SWAT", "agent-4713"),
    ("agent", -1, "Agent", 4714, "Bio-Haz Specialist | SWAT", "agent-4714"),
    ("agent", -1, "Agent", 4715, "Sergeant Bombson | SWAT", "agent-4715"),
    ("agent", -1, "Agent", 4716, "Chem-Haz Specialist | SWAT", "agent-4716"),
    ("agent", -1, "Agent", 4718, "Rezan the Redshirt | Sabre", "agent-4718"),
    ("agent", -1, "Agent", 4726, "Sir Bloody Miami Darryl | The Professionals", "agent-4726"),
    ("agent", -1, "Agent", 4727, "Safecracker Voltzmann | The Professionals", "agent-4727"),
    ("agent", -1, "Agent", 4728, "Little Kev | The Professionals", "agent-4728"),
    ("agent", -1, "Agent", 4730, "Getaway Sally | The Professionals", "agent-4730"),
    ("agent", -1, "Agent", 4732, "Number K | The Professionals", "agent-4732"),
    ("agent", -1, "Agent", 4733, "Sir Bloody Silent Darryl | The Professionals", "agent-4733"),
    ("music", -2, "Music kit", 1, "Valve, Counter-Strike 2", "music_kit-1"),
    ("music", -2, "Music kit", 2, "Valve, CS:GO", "music_kit-2"),
    ("music", -2, "Music kit", 3, "Daniel Sadowski, Crimson Assault", "music_kit-3"),
    ("music", -2, "Music kit", 4, "Noisia, Sharpened", "music_kit-4"),
    ("music", -2, "Music kit", 5, "Robert Allaire, Insurgency", "music_kit-5"),
    ("music", -2, "Music kit", 6, "Sean Murray, A*D*8", "music_kit-6"),
    ("music", -2, "Music kit", 7, "Feed Me, High Noon", "music_kit-7"),
    ("music", -2, "Music kit", 8, "Dren, Death's Head Demolition", "music_kit-8"),
    ("music", -2, "Music kit", 9, "Austin Wintory, Desert Fire", "music_kit-9"),
    ("music", -2, "Music kit", 10, "Sasha, LNOE", "music_kit-10"),
    ("music", -2, "Music kit", 11, "Skog, Metal", "music_kit-11"),
    ("music", -2, "Music kit", 12, "Midnight Riders, All I Want for Christmas", "music_kit-12"),
    ("pin", -3, "Pin", 875, "Champion at DreamHack 2013", "collectible-875"),
    ("pin", -3, "Pin", 876, "Finalist at DreamHack 2013", "collectible-876"),
    ("pin", -3, "Pin", 877, "Semifinalist at DreamHack 2013", "collectible-877"),
    ("pin", -3, "Pin", 878, "Quarterfinalist at DreamHack 2013", "collectible-878"),
    ("pin", -3, "Pin", 879, "Champion at EMS One Katowice 2014", "collectible-879"),
    ("pin", -3, "Pin", 880, "Finalist at EMS One Katowice 2014", "collectible-880"),
    ("pin", -3, "Pin", 881, "Semifinalist at EMS One Katowice 2014", "collectible-881"),
    ("pin", -3, "Pin", 882, "Quarterfinalist at EMS One Katowice 2014", "collectible-882"),
    ("pin", -3, "Pin", 883, "Champion at ESL One Cologne 2014", "collectible-883"),
    ("pin", -3, "Pin", 884, "Finalist at ESL One Cologne 2014", "collectible-884"),
    ("pin", -3, "Pin", 885, "Semifinalist at ESL One Cologne 2014", "collectible-885"),
    ("pin", -3, "Pin", 886, "Quarterfinalist at ESL One Cologne 2014", "collectible-886"),
};

List<(int Id, string Name)> StickerItems() => new()
{
    (1, "Shooter"),
    (2, "Shooter (Foil)"),
    (3, "Shooter Close"),
    (4, "Shooter Close (Foil)"),
    (5, "Blue Snowflake"),
    (6, "Blue Snowflake (Foil)"),
    (7, "Polar Bears"),
    (8, "Polar Bears (Foil)"),
    (9, "Mountain"),
    (10, "Mountain (Foil)"),
    (11, "Frosty the Hitman"),
    (12, "Frosty the Hitman (Foil)"),
    (13, "Lucky 13"),
    (14, "Aces High"),
    (15, "Aces High (Holo)"),
    (16, "I Conquered"),
    (17, "Seek & Destroy"),
    (18, "Black Dog"),
    (19, "Fearsome"),
    (20, "Fearsome (Holo)"),
    (21, "Cerberus"),
    (22, "Easy Peasy"),
    (23, "Luck Skill"),
    (24, "Vigilance"),
    (25, "Vigilance (Holo)"),
    (26, "Lucky 13 (Foil)"),
    (27, "Luck Skill (Foil)"),
    (28, "Blacksite (Foil)"),
    (31, "Bish (Holo)"),
    (32, "Bash (Holo)"),
    (33, "Bosh (Holo)"),
    (34, "Banana"),
    (35, "Bomb Code"),
    (36, "Chicken Lover"),
    (37, "Crown (Foil)"),
    (38, "Good Game"),
    (39, "Good Luck"),
    (40, "Have Fun"),
    (41, "Let's Roll-oll"),
    (42, "Let's Roll-oll (Holo)"),
    (43, "Metal"),
    (44, "Nice Shot"),
    (46, "Stupid Banana (Foil)"),
    (47, "Welcome to the Clutch"),
    (48, "3DMAX | Katowice 2014"),
    (49, "3DMAX (Holo) | Katowice 2014"),
    (50, "compLexity Gaming | Katowice 2014"),
    (51, "compLexity Gaming (Holo) | Katowice 2014"),
    (52, "Team Dignitas | Katowice 2014"),
    (53, "Team Dignitas (Holo) | Katowice 2014"),
    (55, "Fnatic | Katowice 2014"),
    (56, "Fnatic (Holo) | Katowice 2014"),
    (57, "HellRaisers | Katowice 2014"),
    (58, "HellRaisers (Holo) | Katowice 2014"),
    (59, "iBUYPOWER | Katowice 2014"),
    (60, "iBUYPOWER (Holo) | Katowice 2014"),
    (61, "Team LDLC.com | Katowice 2014"),
    (62, "Team LDLC.com (Holo) | Katowice 2014"),
    (63, "LGB eSports | Katowice 2014"),
    (64, "LGB eSports (Holo) | Katowice 2014"),
    (65, "mousesports | Katowice 2014"),
    (66, "mousesports (Holo) | Katowice 2014"),
    (67, "Clan-Mystik | Katowice 2014"),
    (68, "Clan-Mystik (Holo) | Katowice 2014"),
    (69, "Natus Vincere | Katowice 2014"),
    (70, "Natus Vincere (Holo) | Katowice 2014"),
    (71, "Ninjas in Pyjamas | Katowice 2014"),
    (72, "Ninjas in Pyjamas (Holo) | Katowice 2014"),
    (73, "Reason Gaming | Katowice 2014"),
    (74, "Reason Gaming (Holo) | Katowice 2014"),
    (75, "Titan | Katowice 2014"),
    (76, "Titan (Holo) | Katowice 2014"),
    (77, "Virtus.Pro | Katowice 2014"),
    (78, "Virtus.Pro (Holo) | Katowice 2014"),
    (79, "Vox Eminor | Katowice 2014"),
    (80, "Vox Eminor (Holo) | Katowice 2014"),
    (81, "ESL Wolf (Foil) | Katowice 2014"),
    (82, "ESL Skull (Foil) | Katowice 2014"),
    (83, "3DMAX (Foil) | Katowice 2014"),
    (84, "compLexity Gaming (Foil) | Katowice 2014"),
    (85, "Team Dignitas (Foil) | Katowice 2014"),
    (86, "Fnatic (Foil) | Katowice 2014"),
    (87, "HellRaisers (Foil) | Katowice 2014"),
    (88, "iBUYPOWER (Foil) | Katowice 2014"),
    (89, "Team LDLC.com (Foil) | Katowice 2014"),
    (90, "LGB eSports (Foil) | Katowice 2014"),
    (91, "mousesports (Foil) | Katowice 2014"),
    (92, "Clan-Mystik (Foil) | Katowice 2014"),
    (93, "Natus Vincere (Foil) | Katowice 2014"),
    (94, "Ninjas in Pyjamas (Foil) | Katowice 2014"),
    (95, "Reason Gaming (Foil) | Katowice 2014"),
    (96, "Titan (Foil) | Katowice 2014"),
    (97, "Virtus.Pro (Foil) | Katowice 2014"),
    (98, "Vox Eminor (Foil) | Katowice 2014"),
    (99, "Gold ESL Wolf (Foil) | Katowice 2014"),
    (100, "Gold ESL Skull (Foil) | Katowice 2014"),
    (101, "Backstab"),
    (102, "King on the Field"),
    (103, "Howling Dawn"),
    (104, "Bomb Doge"),
    (105, "Burn Them All"),
    (106, "Harp of War (Holo)"),
    (107, "Flammable (Foil)"),
    (108, "Headhunter (Foil)"),
    (109, "Llama Cannon"),
    (110, "New Sheriff (Foil)"),
    (111, "My Other Awp"),
    (112, "Shave Master"),
    (113, "Rising Skull"),
    (114, "Sneaky Beaky Like"),
    (115, "Swag (Foil)"),
    (116, "Teamwork (Holo)"),
    (117, "To B or not to B"),
    (118, "Winged Defuser"),
    (119, "Pocket BBQ"),
    (120, "Death Comes"),
    (121, "Rekt (Holo)"),
    (122, "Cloud9 | Cologne 2014"),
    (123, "Cloud9 (Holo) | Cologne 2014"),
    (124, "Fnatic | Cologne 2014"),
    (125, "Fnatic (Holo) | Cologne 2014"),
    (126, "HellRaisers | Cologne 2014"),
    (127, "HellRaisers (Holo) | Cologne 2014"),
    (128, "Ninjas in Pyjamas | Cologne 2014"),
    (129, "Ninjas in Pyjamas (Holo) | Cologne 2014"),
    (130, "Team Dignitas | Cologne 2014"),
    (131, "Team Dignitas (Holo) | Cologne 2014"),
    (132, "Team LDLC.com | Cologne 2014"),
    (133, "Team LDLC.com (Holo) | Cologne 2014"),
    (134, "Virtus.Pro | Cologne 2014"),
};

List<(int Id, string Name)> CharmItems() => new()
{
    (1, "Lil' Ava"),
    (2, "That's Bananas"),
    (3, "Lil' Whiskers"),
    (4, "Lil' Sandy"),
    (5, "Chicken Lil'"),
    (6, "Lil' Crass"),
    (7, "Hot Howl"),
    (8, "Big Kev"),
    (9, "Lil' Monster"),
    (10, "Hot Sauce"),
    (11, "Diamond Dog"),
    (12, "Pinch O' Salt"),
    (13, "Diner Dog"),
    (14, "Lil' Teacup"),
    (15, "Lil' SAS"),
    (16, "Hot Wurst"),
    (17, "Baby's AK"),
    (18, "Die-cast AK"),
    (19, "Pocket AWP"),
    (20, "Titeenium AWP"),
};

// What a pick's sticker or charm is, for the panel: its value as saved, its name and picture
object? Attached(string? value, List<(int Id, string Name)> all, string file) =>
    all.FirstOrDefault(i => i.Id.ToString() == value?.Split(';')[0]) is { Name: not null } found
        ? new { value, name = found.Name, image = $"https://raw.githubusercontent.com/Nereziel/cs2-WeaponPaints/main/website/img/skins/{file}-{found.Id}.png" } : null;

(bool, string, AgentEvent?) Skins(string steamId, JsonObject a, out object? page)
{
    string Url(string file) => $"https://raw.githubusercontent.com/Nereziel/cs2-WeaponPaints/main/website/img/skins/{file}.png";
    var rows = new List<Dictionary<string, string?>>();
    if ((string?)a["view"] is "stickers" or "charms")
    {
        bool charms = (string?)a["view"] == "charms";
        var found = (charms ? CharmItems() : StickerItems()).Where(i => i.Name.Contains((string?)a["search"] ?? "", StringComparison.OrdinalIgnoreCase)).ToList();
        int at = int.Parse((string?)a["page"] ?? "1");
        rows.AddRange(found.Skip((at - 1) * 60).Take(60).Select(i => new Dictionary<string, string?> { ["id"] = i.Id.ToString(), ["name"] = i.Name, ["image"] = Url((charms ? "keychain-" : "sticker-") + i.Id) }));
        page = new { columns = Array.Empty<object>(), rows, page = at, pageSize = 60, total = found.Count };
        return (true, "", null);
    }
    if ((string?)a["view"] == "items")
        rows.AddRange(SkinItems().Where(i => i.Weapon.ToString() == (string?)a["weapon"]).Select(i => new Dictionary<string, string?> { ["paint"] = i.Paint.ToString(), ["name"] = i.Finish, ["image"] = Url(i.File), ["team"] = AgentTeam(i.Kind, i.Paint) }));
    else
        foreach (var weapon in SkinItems().GroupBy(i => i.Weapon))
        {
            var row = new Dictionary<string, string?> { ["kind"] = weapon.First().Kind, ["weapon"] = weapon.Key.ToString(), ["name"] = weapon.First().Name, ["image"] = Url(weapon.First().File) };
            foreach (string team in new[] { "t", "ct" })
            {
                var pick = picks.GetValueOrDefault($"{steamId}/{team}/{weapon.Key}");
                var item = weapon.FirstOrDefault(i => i.Paint.ToString() == pick?["paint"]);
                row[$"{team}_on"] = pick != null ? "true" : "false";
                row[$"{team}_paint"] = item.Paint.ToString();
                row[$"{team}_finish"] = item.Finish ?? "";
                row[$"{team}_image"] = item.File == null ? "" : Url(item.File);
                foreach (var (key, none) in new[] { ("wear", "0.01"), ("seed", "0"), ("nametag", ""), ("stattrak", "false") })
                    row[$"{team}_{key}"] = pick?[key] ?? none;
                string[] put = (pick?.GetValueOrDefault("stickers") ?? "").Split('|');
                row[$"{team}_stickers"] = JsonSerializer.Serialize(Enumerable.Range(0, 5).Select(s => Attached(put.ElementAtOrDefault(s), StickerItems(), "sticker")));
                row[$"{team}_charm"] = Attached(pick?.GetValueOrDefault("charm"), CharmItems(), "keychain") is { } hung ? JsonSerializer.Serialize(hung) : "";
            }
            rows.Add(row);
        }
    page = new { columns = Array.Empty<object>(), rows, page = 1, pageSize = rows.Count, total = rows.Count };
    return (rows.Count > 0, rows.Count > 0 ? "" : "That weapon isn't offered.", null);
}

// cs2-store: the first time, 2,500 credits and one trail. ...003 isn't on the server, ...004 is a VIP
(bool, string, AgentEvent?) StorePage(string steamId, out object? page)
{
    StoreBox box = Store.Of(steamId);
    var rows = new List<Dictionary<string, string?>> { new() { ["credits"] = box.Credits.ToString(), ["here"] = Store.Away(steamId) ? "" : "yes", ["vip"] = Store.Away(steamId) ? "" : Store.Vip(steamId) ? "yes" : "no",
        // How credits are earned, as cs2-store's example config.toml has it, with GameModeManager's mission credits on; VIPs' rate only for others
        ["earn.every"] = "60", ["earn.active"] = Store.Vip(steamId) ? "20" : "10", ["earn.idle"] = "1", ["earn.kill"] = Store.Vip(steamId) ? "2" : "1",
        ["earn.vip"] = Store.Vip(steamId) ? null : "20", ["earn.missions"] = "50-500" } };
    foreach (var (id, title, category, type, price, team, lasts, vip, value) in Store.Items)
    {
        bool free = id == "stking" && steamId.EndsWith("000"), has = box.Items.ContainsKey(id);   // The owner gets King free, as with a flag
        rows.Add(new()
        {
            ["id"] = id, ["name"] = title, ["category"] = category, ["type"] = type, ["price"] = price.ToString(), ["team"] = team, ["lasts"] = lasts > 0 ? lasts.ToString() : "", ["viponly"] = vip ? "yes" : "", ["value"] = value, ["image"] = Store.Image(id),
            ["owned"] = free ? "free" : has ? "yes" : "", ["on"] = box.On.Contains(id) ? "yes" : "", ["sell"] = has ? ((int)(price * 0.6)).ToString() : "",
            ["until"] = has && lasts > 0 ? box.Items[id].AddSeconds(lasts).ToUnixTimeSeconds().ToString() : ""
        });
    }
    // Agents' pictures came in GameModeManager 2.7.0
    if (!Has(2, 7, 0))
        rows.ForEach(row => row.Remove("image"));
    page = new { columns = Array.Empty<object>(), rows, page = 1, pageSize = rows.Count, total = rows.Count - 1 };
    return (true, "", null);
}

(bool, string, AgentEvent?) StoreDo(string steamId, string action, string id)
{
    StoreBox box = Store.Of(steamId);
    var item = Store.Items.FirstOrDefault(i => i.Id == id);
    if (Store.Away(steamId)) return (false, "Join the server to use the store.", null);
    if (item.Id == null) return (false, "That item isn't in the store.", null);
    bool has = box.Items.ContainsKey(id) || (id == "stking" && steamId.EndsWith("000"));
    switch (action)
    {
        case "buy":
            if (has) return (false, "You already have that.", null);
            if (item.VipOnly && !Store.Vip(steamId)) return (false, "That item is only for VIPs.", null);
            if (box.Credits < item.Price) return (false, "You don't have enough credits.", null);
            box.Credits -= item.Price;
            box.Items[id] = DateTimeOffset.UtcNow;
            return (true, "Bought.", null);
        case "equip":
            if (!has) return (false, "You don't have that.", null);
            if (item.Team == "T") return (false, "That item is for the other team.", null);
            box.On.RemoveWhere(on => Store.Items.First(i => i.Id == on).Type == item.Type);
            box.On.Add(id);
            return (true, "Equipped.", null);
        case "unequip":
            box.On.Remove(id);
            return (true, "Unequipped.", null);
        case "sell":
            if (!box.Items.Remove(id)) return (false, "You don't have that.", null);
            box.On.Remove(id);
            box.Credits += (int)(item.Price * 0.6);
            return (true, "Sold.", null);
        default:
            return (false, "That action isn't offered.", null);
    }
}

string AgentTeam(string kind, int id) => kind != "agent" ? "" : new[] { 4619, 4680, 4711, 4712, 4713, 4714, 4715, 4716 }.Contains(id) ? "ct" : "t";

(bool, string, AgentEvent?) SaveSkin(string steamId, JsonObject a, out string? left)
{
    left = null;
    // A loadout: "replace" clears those teams, then each skin as if it came alone
    if ((string?)a["skins"] is { } list)
    {
        foreach (string team in (string?)a["replace"] switch { "both" => new[] { "t", "ct" }, "t" or "ct" => new[] { (string)a["replace"]! }, _ => Array.Empty<string>() })
            foreach (string key in picks.Keys.Where(k => k.StartsWith($"{steamId}/{team}/")).ToList())
                picks.Remove(key);
        left = JsonNode.Parse(list)!.AsArray().Count(s => !SaveSkin(steamId, s!.AsObject(), out _).Item1).ToString();
        return (true, "Saved.", null);
    }
    var item = SkinItems().FirstOrDefault(i => i.Weapon.ToString() == (string?)a["weapon"] && ((string?)a["remove"] == "true" || i.Paint.ToString() == (string?)a["paint"]));
    if (item.Name == null)
        return (false, "That skin isn't offered.", null);
    foreach (string team in (string?)a["team"] == "both" ? new[] { "t", "ct" } : new[] { (string)a["team"]! })
    {
        // One knife and one pair of gloves at a time
        if (item.Kind != "weapon")
            foreach (int other in SkinItems().Where(i => i.Kind == item.Kind).Select(i => i.Weapon).Distinct())
                picks.Remove($"{steamId}/{team}/{other}");
        picks.Remove($"{steamId}/{team}/{item.Weapon}");
        if ((string?)a["remove"] != "true")
            picks[$"{steamId}/{team}/{item.Weapon}"] = new[] { "paint", "wear", "seed", "nametag", "stattrak", "stickers", "charm" }.ToDictionary(k => k, k => (string?)a[k] ?? "");
    }
    return (true, "Saved.", null);
}

(bool, string, AgentEvent?) Moderate(JsonObject a)
{
    string action = (string?)a["action"] ?? "", steam = (string?)a["steamid"] ?? "";
    if ((string?)a["source"] == "server" && action == "message")
        return roster.Find(p => p.SteamId == steam) is { } to ? (true, $"Message sent to {to.Name}.", null) : (false, "That player isn't on the server any more.", null);
    if ((string?)a["source"] == "server" && action == "kick")
    {
        string? gone = roster.Find(p => p.SteamId == steam).Name;
        roster.RemoveAll(p => p.SteamId == steam);
        Churn();
        return gone != null ? (true, $"Kicked {gone}.", null) : (false, "That player isn't on the server any more.", null);
    }
    string minutes = (string?)a["minutes"] ?? "";
    if ((string?)a["source"] == "vipcore")
    {
        int at = vips.FindIndex(v => v.SteamId == steam);
        DateTimeOffset? ends = minutes is "" or "0" ? null : DateTimeOffset.UtcNow.AddMinutes(int.Parse(minutes));
        string group = (string?)a["group"] ?? "";
        if (action is "addvip" or "setgroup" && group is not ("Gold" or "Silver" or "Platinum"))
            return (false, "VIPCore has no group with that name.", null);
        if (action == "addvip") { if (at >= 0) vips.RemoveAt(at); vips.Add(new(steam, "", group, ends, null)); }
        else if (at >= 0 && action == "removevip") vips.RemoveAt(at);
        else if (at >= 0) vips[at] = action == "setgroup" ? vips[at] with { Group = group } : vips[at] with { Ends = ends };
        return Sent("VIPCore");
    }
    return Sent("CS2-SimpleAdmin");

    (bool, string, AgentEvent?) Sent(string plugin)
    {
        var actions = status["data"]!.AsArray().SelectMany(d => d!["lists"]!.AsArray()).SelectMany(l => l!["actions"]!.AsArray());
        string label = (string?)actions.FirstOrDefault(x => (string?)x!["id"] == action)?["label"] ?? action;
        return (true, $"{label}: sent to {plugin}. Check its list in a moment.", null);
    }
}

(bool, string, AgentEvent?) Warmup(string mode)
{
    status["warmup"]!["scheduled"] = true;
    status["warmup"]!["mode"] = mode;
    return (true, $"Warmup {mode} scheduled.", null);
}

(bool, string, AgentEvent?) EndWarmup()
{
    status["warmup"]!["running"] = false;
    return (true, "Warmup ended.", AgentEvent.WarmupEnded());
}

(bool, string, AgentEvent?) Pause(string state, string reply)
{
    status["rounds"]!["pause"] = state;
    return (true, reply, null);
}

// After the hello, only in a turn (InTurn): one send at a time
async Task Send(object value)
{
    byte[] bytes = value is JsonNode node ? Encoding.UTF8.GetBytes(node.ToJsonString()) : JsonSerializer.SerializeToUtf8Bytes(value, web);
    if (socket.State == WebSocketState.Open)
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
}

async Task<string?> Receive()
{
    var buffer = new byte[64 * 1024];
    using var text = new MemoryStream();
    while (true)
    {
        WebSocketReceiveResult received;
        try { received = await socket.ReceiveAsync(buffer, CancellationToken.None); }
        catch (WebSocketException) { return null; }
        if (received.MessageType == WebSocketMessageType.Close)
            return null;
        text.Write(buffer, 0, received.Count);
        if (received.EndOfMessage)
            return Encoding.UTF8.GetString(text.ToArray());
    }
}

// Sample admins for trying the panel's roles with the Development sign-in (type the SteamID on /signin):
//   ...001 a #moderator, ...002 an #admin without @css/root, ...003 a player, ...004 a #vip; anyone else has no flags
(bool, string, AgentEvent?) Whois(string steamId, out object? page)
{
    (string Flags, string Groups) admin = steamId switch
    {
        "76561198000000001" => ("@css/ban @css/chat @css/generic @css/kick @css/unban", "#moderator"),
        "76561198000000002" => ("@css/ban @css/changemap @css/chat @css/config @css/cvar @css/generic @css/kick @css/rcon @css/unban", "#admin"),
        "76561198000000004" => ("@css/reservation @css/vip", "#vip"),
        // Staff on one server only (Production): to try that staff don't read other servers' reports, chat or players
        "76561198000000005" when name == "Production" => ("@css/ban @css/chat @css/generic @css/kick @css/unban", "#moderator"),
        _ => ("", "")
    };
    page = new
    {
        columns = new[] { new { key = "flags", label = "Flags", kind = "text" }, new { key = "groups", label = "Groups", kind = "text" } },
        rows = new[] { new Dictionary<string, string?> { ["flags"] = admin.Flags, ["groups"] = admin.Groups, ["immunity"] = steamId switch { "76561198000000002" => "50", "76561198000000001" => "10", _ => "0" } } },
        page = 1, pageSize = 1, total = 1
    };
    return (true, "", null);
}

// Each fake player's country, as the agent's DB-IP lookup would send it (a steady pick from their SteamID)
static string FakeCountry(string steamId) => new[] { "US", "US", "US", "US", "DE", "DE", "DE", "GB", "GB", "GB", "BR", "BR", "FR", "SE", "CA", "PL" }[(int)(ulong.Parse(steamId) % 16)];

// An action's name as GameModeManager shows it (its display name, not the cfg file)
string ActionLabel(string? file) => status["actions"]?.AsArray().FirstOrDefault(a => a?["name"]?.GetValue<string>() == file)?["displayName"]?.GetValue<string>() ?? file ?? "";

sealed record FakeVip(string SteamId, string Name, string Group, DateTimeOffset? Ends, DateTimeOffset? Visit);

sealed class StoreBox
{
    public int Credits = 2500;
    public Dictionary<string, DateTimeOffset> Items = new() { ["trailgreencolor"] = DateTimeOffset.UtcNow };
    public HashSet<string> On = new() { "trailgreencolor" };
}

static class Store
{
    private static readonly Dictionary<string, StoreBox> Boxes = new();
    public static StoreBox Of(string steamId) => Boxes.TryGetValue(steamId, out StoreBox? box) ? box : Boxes[steamId] = new StoreBox();
    public static bool Away(string steamId) => steamId.EndsWith("003");
    public static bool Vip(string steamId) => steamId[^3..] is "000" or "001" or "002" or "004" or "005";   // Staff too

    public static readonly (string Id, string Name, string Category, string Type, int Price, string Team, long Lasts, bool VipOnly, string Value)[] Items =
    {
        // Every kind of cs2-store item the page sells, as GameModeManager reads them, with cs2-store's example ids
        // (cs2-store-example.json): each in a few colours and at random, the particles, agents with WeaponPaints' picture of their
        // model, the chicken, wings and tags. Named as a server might: a category for each kind, and the colour alone in it
        ("colorsmoke", "Random", "Smoke", "smoke", 1000, "", 0, false, "random"), ("redsmoke", "Red", "Smoke", "smoke", 1000, "", 0, false, "255 0 0"),
        ("smokegold", "Gold", "Smoke", "smoke", 1200, "", 0, false, "255 200 0"), ("smokeblue", "Blue", "Smoke", "smoke", 1000, "", 0, false, "40 120 255"),
        ("smokepurple", "Purple", "Smoke", "smoke", 1000, "", 0, false, "160 60 255"),
        ("energycircltrail", "Energy circle", "Trails", "trail", 2500, "", 0, true, ""), ("trailrandomcolor", "Random", "Trails", "trail", 1500, "", 0, false, "random"),
        ("trailgreencolor", "Green", "Trails", "trail", 1000, "", 0, false, "0 255 0"), ("trailgold", "Gold", "Trails", "trail", 1000, "", 0, false, "255 200 0"),
        ("trailblue", "Blue", "Trails", "trail", 1000, "", 0, false, "40 120 255"), ("trailpurple", "Purple", "Trails", "trail", 1000, "", 2592000, false, "160 60 255"),
        ("molotovfire01", "Molotov", "Grenade trails", "grenadetrail", 1500, "", 0, false, ""), ("nadegold", "Gold", "Grenade trails", "grenadetrail", 800, "", 0, false, "255 200 0"),
        ("naderandom", "Random", "Grenade trails", "grenadetrail", 1000, "", 0, false, "random"),
        ("energycirctracer", "Energy circle", "Tracers", "tracer", 2000, "", 0, false, ""), ("tracerred", "Red", "Tracers", "tracer", 1000, "", 0, false, "255 60 60"),
        ("tracerblue", "Blue", "Tracers", "tracer", 1000, "", 0, false, "40 120 255"), ("tracerrandom", "Random", "Tracers", "tracer", 1500, "", 0, false, "random"),
        ("coloredskin_random", "Random", "Player colors", "coloredskin", 1500, "", 0, false, "random"), ("coloredskin_green", "Green", "Player colors", "coloredskin", 1000, "", 0, false, "0 255 0"),
        ("coloredskin_gold", "Gold", "Player colors", "coloredskin", 1000, "", 0, false, "255 200 0"), ("coloredskin_blue", "Blue", "Player colors", "coloredskin", 1000, "", 0, false, "40 120 255"),
        ("frogman", "Fernandez Frogman", "Agents", "playerskin", 3000, "CT", 0, false, ""), ("agentava", "Special Agent Ava", "Agents", "playerskin", 3000, "CT", 0, true, ""),
        ("numberk", "Number K", "Agents", "playerskin", 3000, "T", 0, false, ""), ("muhlik", "The Elite Mr. Muhlik", "Agents", "playerskin", 3000, "T", 0, false, ""),
        ("mychicken", "Chicken", "Accessories", "equipment", 2000, "", 0, false, ""), ("mywings", "Wings", "Accessories", "wings", 2000, "", 0, false, ""),
        ("chatcolorred", "Red", "Chat colors", "chatcolor", 600, "", 0, false, "{Red}"), ("chatcolorgold", "Gold", "Chat colors", "chatcolor", 600, "", 0, false, "{Gold}"),
        ("chatcolorblue", "Light blue", "Chat colors", "chatcolor", 600, "", 0, false, "{LightBlue}"),
        ("ncred", "Red", "Name colors", "namecolor", 600, "", 0, false, "{Red}"), ("ncpurple", "Purple", "Name colors", "namecolor", 600, "", 0, false, "{Purple}"),
        ("nclime", "Lime", "Name colors", "namecolor", 600, "", 0, false, "{Lime}"),
        ("stking", "King", "Tags", "scoretag", 500, "", 0, false, "King"), ("stpro", "Pro", "Tags", "scoretag", 500, "", 0, false, "PRO"),
        ("ctqueen", "Queen", "Tags", "chattag", 400, "", 0, false, "{red}[Queen] "), ("ctregular", "Regular", "Tags", "chattag", 400, "", 0, false, "{Gold}[Regular] "),
        ("ctvip", "VIP", "Tags", "chattag", 0, "", 0, true, "{Gold}[{Red}VIP{Gold}] ")
    };

    // WeaponPaints' pictures of the agents' models, as GameModeManager sends them
    public static string Image(string id) => id switch
    {
        "frogman" => Picture(4771), "agentava" => Picture(5308), "numberk" => Picture(4732), "muhlik" => Picture(5108), _ => ""
    };

    private static string Picture(int agent) => $"https://raw.githubusercontent.com/Nereziel/cs2-WeaponPaints/main/website/img/skins/agent-{agent}.png";
}
