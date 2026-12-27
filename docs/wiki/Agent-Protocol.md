# Agent protocol, version 1

How GameModeManager's agent and the panel talk. GameModeManager opens the link; the panel never connects to a game
server.

## Connecting

`wss://<agent hostname>/agent`, with these headers:

| Header | Value |
| --- | --- |
| `CF-Access-Client-Id`, `CF-Access-Client-Secret` | The Cloudflare Access service token (checked by Cloudflare) |
| `Authorization` | `Bearer <server token>` (checked by the panel; made with `gmmpanel token new <server>`) |

The panel answers:

| Status | Meaning | Agent should |
| --- | --- | --- |
| 101 | Accepted | Send `hello` within 10 seconds |
| 401 | Unknown or missing server token | Log what's wrong once, and keep trying with the backoff below |
| 429 | Too many connects from this address (60 a minute) | Back off |

The panel logs every 401 and writes the first from each address in 10 minutes to the audit log.

Cloudflare closes idle WebSockets after about 100 seconds. Both sides ping every 30 s. The panel drops a link that
hasn't answered for 75 s, the agent (2.7.0+) one that hasn't for 45 s. The agent also gives up on a connection, or on its
`welcome`, after 15 s. It connects again after 1 s, doubling to 60 s, each 20 % shorter or longer at random, and starts from
1 s again only after a link that lasted 30 s. After an `error` it waits 5 minutes: one side needs an update first. A server
that connects again while the panel still holds its old link (a network cut with no close) replaces that link; a reconnect
within 60 s keeps its "online for" running. A panel that stops closes every link with 1000 first, and drops one that doesn't
answer within 2 s.

## Messages

JSON text frames, camelCase, each with a `type`. Up to 1 MB. Unknown types are ignored, so a newer side can add
messages without breaking an older one; anything that changes a meaning raises the protocol number. The panel speaks a
range of protocol numbers (today 1 to 1): a `hello` inside it is welcomed and the link uses the agent's number; outside
it the panel answers `error` and says which side to update.

The panel checks each message's shape before it uses it: an object with a string `type`, no `null` inside a list, no
`null` in a field its types don't mark nullable (`src/GmmPanel/Protocol/Messages.cs`), `status` an object, and a
`result`'s `id` a string and `ok` true or false. A message that fails, or that the panel can't use, is logged and the link
closes with 1007 (invalid data); the agent reconnects as usual.

The panel also limits how much one server sends: 600 chat lines a minute, the rest of that minute's aren't kept, and 3000
messages of any kind, after which it closes the link with 1008 (policy violation).

The agent is as strict the other way. It ignores a frame without a string `id` of up to 128 characters, answers a command
it doesn't know, or one with a missing or wrong field, with `ok: false`, and keeps 64 characters of a command's `name` and
`adminName` and 32 of its `adminSteamId`. It never sends a frame over 1 MB: a result that big becomes `ok: false`, and a
status that big isn't sent. It closes with 1000 when GameModeManager unloads, which the panel answers with its own close.

| Direction | `type` | Fields |
| --- | --- | --- |
| agent → panel | `hello` | `protocol` (1), `server` (`Panel.ServerName`. The token decides which server it is; a name that's another server's on the panel gets a warning in Site settings, as the two may have each other's token), `gmmVersion`, `cssVersion`, `allow` (2.7.0+: `Panel.Allow`'s groups, below, or `["all"]`; none sent = all) |
| panel → agent | `welcome` | `protocol` (the agent's own, when the panel speaks it), `server` (the name the panel knows it by) |
| panel → agent | `error` | `message`, then the panel closes. For example a protocol mismatch, with which side to update |
| agent → panel | `status` | `status`: the whole snapshot, below. Sent on connect, every 30 s, after an event and after a command that isn't only a read, and (2.7.0+) after a map start, when a player leaves and when the server falls asleep or wakes. Several at once become one |
| agent → panel | `event` | `name`, `text` (below), `at` (ISO 8601) |
| agent → panel | `chat` | `steamId`, `name` (up to 128, the panel keeps 64), `team` (CT, T, Spectator, or empty for someone who hasn't picked one), `text` (up to 256), `teamOnly`, `at`: a human player's say or say_team line, as it happens. The panel keeps it for the chat log (30 days), with the time it came in, so a game server's wrong clock can't move it |
| panel → agent | `command` | `id`, `name`, `args` (strings), `adminSteamId`, `adminName` |
| agent → panel | `result` | `id`, `ok`, `message` (the same reason a player would get, in English), `followUp` (below, or null), `output` (`console`'s reply, and how many skins `skin_set` left out), `data` (`query`, `whois`, `skins` and `store`: rows, below) |

The panel waits 15 s for a `result`. The `result` comes first, then the new `status`. The agent (2.7.0+) doesn't run a
command that waited more than 12 s for the game: the admin has seen that nothing answered by then, so it says that nothing was
changed. While the map changes it refuses commands that change the game at once, and still answers `query`, `whois`,
`skins` and `store`.

A newer agent works with an older panel: what the panel doesn't know is ignored. The panel's log says so when a server's
GameModeManager is newer than the one it was made for.

### Empty servers

CS2 puts an empty server to sleep (`sv_hibernate_when_empty`), and most of a plugin's code with it.

| GameModeManager | On a sleeping server |
| --- | --- |
| 2.7.0 or newer | The agent works as usual: a status every 30 s and every command. A command that changes the game keeps the server awake for up to 3 minutes, so a map change goes through |
| Older | The link stays up, but no status comes and no command is answered. A command sent then runs when the server wakes, usually as someone joins. `sv_hibernate_when_empty 0` or `Rotation.WhenServerEmpty` keeps the server awake |

Site settings (Servers) says so on a server that's connected and hasn't sent a status for 3 minutes.

### Events

In English, for a server's Recent events. A pause, a timeout, a kick, a plugin or the rotation sends none.

| Name | Text |
| --- | --- |
| `mode` | `Mode changed to <mode>` |
| `map` | `Map changing to <map>`, by its file name (`de_dust2`). The panel keys on this event: the change it then sees in the status isn't listed twice |
| `next` | `Next: <map or mode>` |
| `setting` | `<setting> turned on`, `<setting> turned off` or `<setting> set to <value>` |
| `action` | `Action <action> run` |
| `vote` | `Vote passed (5 yes, 2 no): <title>` or `Vote failed (2 yes, 5 no): <title>` |
| `round` | `Back to the start of round <round>` |
| `warmup` | `Warmup started: <mode>` or `Warmup ended` |

### Follow-ups

After a setting change GameModeManager's menus ask a question; the agent returns it as `followUp` and the panel asks it
in the same words, then sends the chosen command.

| `kind` | Asked | Choices the panel offers |
| --- | --- | --- |
| `restart` | "Changes need a match restart" | Restart now (`restart_match`), Restart later |
| `round` | "Changes apply next round" | Replay round (`replay_round`, only if `canReplay`), End round (`end_round`, only if `canEndRound`), Restart match, Next round |

Fields: `kind`, `settings` (the changed settings' names), `canReplay`, `canEndRound`.

## Status

[docs/samples/status.json](https://github.com/nickj609/GameModeManager-WebPanel/blob/main/docs/samples/status.json) is a
full example; `tools/FakeAgent` sends it. GameModeManager's tests hold a copy, so a change goes in both.

| Field | Contents |
| --- | --- |
| `gmmVersion`, `cssVersion`, `players`, `maxPlayers` | |
| `mode`, `map` | `{ name, displayName }` |
| `nextMap` | As players see it, or null |
| `voteInProgress` | A GameModeManager or GG1MapChooser vote |
| `votes` | `{ canStart, unavailable, canStartRandom, randomUnavailable }`: whether an admin can start a yes/no vote now, and why not, then the same for the random map vote, which `Votes.Enabled` and `AllowInWarmup` don't hold back. Without the last two (before 2.7.0), the first two count for both |
| `modes` | `[{ name, displayName, maps: [map names], defaultMap, rules }]`. `defaultMap` is the map a change to the mode goes to (its `DefaultMap`), or null; Discord posts show its picture for a mode change. `rules` is what the mode's cfgs leave a few ConVars at (`{ "mp_friendlyfire": "1", ... }`, the names in the panel's `ModeRules.cs`), for the Game modes page; null from agents before 2.7.0 or while they're being read |
| `maps` | `[{ name, displayName }]` |
| `settings` | `[{ name, displayName, state: On / Off / Mixed / Unknown, applies: now / round / restart / map, cheats, flag, group }]`. `flag`: the admin flag it needs; `cheats`: turning it on leaves sv_cheats on; `group`: the cfg's `// group:` (its menu page), "" for none |
| `valueSettings` | `[{ name, displayName, value (or null), choices: [labels], cheatChoices: [labels], flag, applies, group }]` |
| `actions` | `[{ name, displayName, flag, group }]`. `group` is the cfg's `// group:` (or its subfolder), `""` for none; the panel shows actions under their group |
| `warmup` | `{ enabled, scheduled, running, mode, modes: [warmup mode names], unavailable }`. `modes` are the warmup modes, not the game modes; `unavailable` says why the panel can't start one (MatchZy loaded, Arms Race) |
| `rotation` | `{ maps, modes, interval, intervalChoices, modeVote: random / vote, countSkipped, rtv, whenEmpty, emptyMinutes, emptyChoices, schedules, mapsCounted, modeChangeDue }` |
| `rounds` | `{ enabled, flag, pause: Running / Pending / Paused, pauseUnavailable, canTimeout, timeoutsByMatchZy, matchZyLive, frozen, canEndRound, currentRound, backups: [round numbers, newest first] }`. `enabled` is `Actions.Rounds`, `flag` is `Actions.RoundsPermission` |
| `matchZy` | `{ live, practice, veto, readyUp, paused, knifeRound, playout, whitelist }`, or null when MatchZy isn't loaded |
| `console` | `{ available, reason }`: whether the agent can reach the server's own RCON. False while `Panel.Console` is off, its default |
| `integrations` | `[{ name, found, detail }]` |
| `server` | `{ hostname, address, port, teamCt, teamT }`. `address` is the public `ip:port` for `steam://connect` (GameModeManager's `Panel.PublicAddress`, else `net_public_adr`, else a public `ip`), or null; then the panel uses the public address the agent connected from with `port` (`hostport`). `teamCt`/`teamT` are `mp_teamname_1`/`_2` |
| `plugins` | `[{ name, module, version, author, description, state, protected }]`, or null when CounterStrikeSharp's plugin list can't be read. `name` is the `plugins/` folder; `state` is `loaded`, `unloaded`, `loading`, `notloaded` (a folder never loaded) or `disabled` (in `plugins/disabled`, which CounterStrikeSharp skips at start); `protected` is GameModeManager itself |
| `roster` | `[{ steamId, name, team, score, kills, assists, deaths, ping, country }]`: the human players on now, with the scoreboard (`assists` is optional: Discord posts show kills / assists / deaths when it comes, kills / deaths when not) (the panel's Who's on shows it like the in-game Tab board; older agents send no scores). `country` is the ISO 3166-1 alpha-2 code the agent looked up from the player's IP in DB-IP's free country database (`Panel.Countries`, on by default), or null; the IP itself is never sent. The panel keeps each player's last country for "Player countries". The panel keeps player history and "who's on" from it, and samples `players` every 5 minutes for its graphs |
| `data` | `[{ id, name, available, reason, database, serverKey, lists: [{ id, label, search, filters, groups, flag, actions: [{ id, label, row, flag, fields, when }] }] }]`. `flag` is the admin flag reading the list or running the action needs: the plugin's own command flag (SimpleAdmin `css_addban` @css/ban, `css_unban` @css/unban, mutes @css/chat, warnings @css/kick, admins and groups @css/root): CS2-SimpleAdmin, whose database GameModeManager reads (id `simpleadmin`). Its `serverKey` is this server as SimpleAdmin's `sa_servers` names it (`ip:port`), and each ban's `origin` names the server that issued it the same way, so the panel sends an appeal to that server's staff; GameModeManager 2.7.0 or newer. While SimpleAdmin's `CheckMultiAccountsByIp` is on, also `linked` (by exact SteamID64 in `search`: the other accounts that used one of that player's IPs, with `shared`, how many, `lastseen` and `status` `BANNED` for one with an active ban) and `evaders` (players with no active ban who used an actively banned player's IP, or a banned IP, after the ban, in the last 30 days, with `banned`, that player's name, `shared` and `lastseen`), both @css/ban; GameModeManager 2.6.0 or newer. The IPs are compared on the game server from SimpleAdmin's `sa_players_ips` and never sent. VIPCore (id `vipcore`) has `vips`, @css/root as its own commands: this server's VIPs (its `ServerId`) that haven't ended, with the groups its `group` field takes in `groups`. K4-System (id `k4system`) is read only: `ranks` (everyone with points, best first), `top` (who finished the most missions in the last 14 days, with their streak), `pool` (every mission in `missions.jsonc`, easiest first, with its `difficulty`, `target`, `reward`, `credits` while GameModeManager's Store.MissionCredits is on, and `ends.at` when that difficulty's next ones come; GameModeManager 2.5.0 or newer), and by exact SteamID64 in `search` `player` (place, rank, points, next rank, streak), `missions` (today's and the week's) and `completed` (those finished in the last 14 days, as long as K4 keeps them; `day` is the day, or the week's Monday). A rank's `rank.no` is its number by points, 0 for unranked, for its emblem; a mission's `icon` is the name of CS2's icon for what it counts. While K4's stats module is on, also `statboard` (everyone with a kill, most first: kills, deaths, assists, headshots, MVPs) and by SteamID64 `stats` (one player's `kills`, `deaths`, `assists`, `headshots`, `mvp`, `firstblood`, `round_win`, `round_lose`, `game_win`, `game_lose`, `rounds_overall`, `shoots`, `hits_given`, and `played` in seconds while K4 counts playtime; plain digits, so the panel works out K/D, HS% and win rate). While its achievements module is on: `allachievements` (every achievement in `achievements.jsonc`, in its order, with `name`, `goal`, `target`, `points`, `icon` and how many `players` have it) and by SteamID64 `achievements` (each with the player's `progress`, empty when the module it counts is off, and `unlocked`, its time, empty while locked); GameModeManager 2.6.0 or newer for these four. Also with the stats module, `kdboard` (best K/D first: kills over deaths, no deaths counting as one) and `hsboard` (best HS% first: headshots over kills), the same columns as `statboard` but only players with at least `min` kills (the `query` argument, 100 when it isn't sent), the most kills first on a tie, which shares the place; GameModeManager 2.7.0 or newer. Missions and achievements are worded by K4's own translations in the language given as `filter`. Its `database`, like WeaponPaints', is a hash of which database it is, with K4's table prefix: servers with the same one share their ranks. Always first: `server` ("This server"), read on the game thread with no database: `players` (live: name, SteamID, team, score, kills, deaths, ping; row actions `kick`, which runs `kickid`, and `message`, offered only while CS2-SimpleAdmin is loaded), `admins` and `groups` (CounterStrikeSharp's AdminManager, as `css_admins_list`: admins.json, admin_groups.json and CS2-SimpleAdmin's admins; read only). The panel applies its own Permissions flags to `server`'s lists. `fields` are form fields (`steamid`, `minutes`, `reason`, `group`, `amount`, `name`, `flags`, `immunity`, `text`); a `row` action takes its fields from the row (its SteamID, a group's `group`) and shows only on rows matching `when` |

Fields added after the first release (`server`, `plugins`, `data`) may be missing from an older GameModeManager; the panel then says to update it.

### Data pages

`query`'s `data`: `{ columns: [{ key, label, kind }], rows: [{ key: text }], page, pageSize, total }`. `kind` is `text`,
`steamid`, `time` (`2026-11-13 18:38`, seconds optional, always in UTC: the panel shows it in its own time zone), `status` (shown as a status dot) or `number`. Values are already text for people. A row may carry keys that aren't columns: CS2-SimpleAdmin's bans have `country`, the code GameModeManager looked up from the ban's stored IP (the IP itself is never sent), shown as a flag after the name; a `<key>.at` beside a `time` is the moment itself in Unix seconds, shown as "in 5 days" (VIPCore's `ends.at` and `visit.at`); a mission's `ends.at` is when it's replaced.

GameModeManager is the only database client: the panel holds no database credentials and opens no database port. It
reads each plugin's own settings (its config, or SimpleAdmin's API), runs fixed parameterized SELECTs from
`Integrations/<Plugin>/<Plugin>Data.cs` inside a `READ ONLY` transaction, 25 rows a page, and never builds SQL from what
the panel sends (a list id picks a query, a search is a parameter).

## Commands

Everything GameModeManager's in-game admin menus do. The panel only sends these, and only with values from the last
status; the agent checks them again.

The server owner can also limit the panel on top of each admin's flags. GameModeManager's `Panel.Allow` (2.7.0+) lists
the groups of commands the server takes, `["all"]` by default. While it's limited, a command outside them gets
`ok: false` with the reason, and so does one in no group, so a command added later can't get past it. `whois` and the
status always go. The hello's `allow` says which groups it takes (`[]` for none), so the panel turns the others off on its
pages, with that reason on hover, and refuses them itself without sending them.

| Group | Commands |
| --- | --- |
| `maps` | `change_mode`, `set_next_mode`, `random_mode`, `change_map`, `set_next_map`, `random_map`, `start_vote` |
| `settings` | `set_setting`, `set_value` |
| `actions` | `run_action` |
| `warmup` | `start_warmup`, `schedule_warmup`, `end_warmup` |
| `rounds` | `pause`, `cancel_pause`, `unpause`, `timeout`, `replay_round`, `replay_last`, `restore_round`, `freeze`, `end_round`, `restart_match` |
| `rotation` | `set_rotation` |
| `matchzy` | `matchzy` |
| `server` | `set_hostname`, `set_teamname` |
| `plugins` | `plugin` |
| `moderation` | `moderate` |
| `console` | `console` |
| `lists` | `query` |
| `skins` | `skins`, `skin_set` |
| `store` | `store`, `store_do` |

| `name` | `args` | GameModeManager does |
| --- | --- | --- |
| `change_mode` | `mode` | Changes mode (and map) now |
| `set_next_mode` | `mode` | `SetNextMode` |
| `random_mode` | | The Modes page's Random mode |
| `change_map` | `map` | `ChangeMap` with the usual delay |
| `set_next_map` | `map` | `SetNextMap` (refused while GG1MapChooser's vote runs) |
| `random_map` | | The Maps page's Random map, from the current mode |
| `start_vote` | `kind`: `random`, or `map` + `map`, or `mode` + `mode` | As the in-game Start vote pages: GG1MapChooser's random map vote, or a yes/no vote on one map or mode. GG1's random mode vote needs a player in game, so it isn't offered |
| `set_setting` | `setting`, `on`, `confirm` (`true` when it turns on sv_cheats) | `SetSetting`; result carries `followUp` |
| `set_value` | `setting`, `value`, `confirm` (for a `cheatChoices` value) | `SetValue`; result carries `followUp` |
| `run_action` | `action` | `RunAction` |
| `start_warmup` | `mode` (a warmup mode) | Start warmup now (refused while MatchZy is loaded, or in Arms Race) |
| `schedule_warmup` | `mode` | `ScheduleWarmup` |
| `end_warmup` | | `EndWarmup` |
| `pause` / `cancel_pause` / `unpause` | | The Rounds page's pause (through MatchZy during a live match) |
| `timeout` | `team`: `ct` / `t` | CT / T timeout (refused during a live MatchZy match: players' .tac) |
| `replay_round` / `replay_last` | | Replay this round / Replay last round: the newest and second-newest backup |
| `restore_round` | `round` | `RestoreRound` |
| `freeze` | `on` | Freeze players |
| `end_round` | `settings` | The follow-up's End round: ends the round as a draw and names the settings in chat. The panel asks for `rounds.flag` and `@css/cvar` |
| `restart_match` | `settings` | The follow-up's Restart now / Restart match, naming the settings in chat. The panel asks for `rounds.flag` and `@css/cvar` |
| `set_rotation` | `key`, `value`, optional `save` | The Rotation page and Tasks. Lasts until the server restarts; with `save=true` GameModeManager also writes it into GameModeManager.json (the panel asks for `@css/config` then; the file from before the first save is kept as `GameModeManager.json.before-panel.bak`). Keys: `maps`, `modes`, `countSkipped`, `rtv`, `whenEmpty` (`true`/`false`), `interval`, `emptyMinutes` (a listed choice), `modeVote` (`random`/`vote`) |
| `matchzy` | `action`: `start`, `restart`, `end`, `skipveto`, `knife`, `playout`, `whitelist`, `practice`, `exitpractice`, `pause`, `unpause` | MatchZy's console commands, as the !matchzy page runs them (`knife`, `playout`, `whitelist` toggle). Player-bound ones (ready, coach, bots, smokes, spawns) aren't offered |
| `console` | `line` | **@css/rcon.** Sent to the server's own RCON; the reply comes back as `output` (cut at 64 KB). A line is up to 512 characters. Both sides refuse one with `rcon_password`, `sv_password`, `tv_password`, `tv_relaypassword` or the command `rcon` (a guard against slips, not a wall). The panel also asks for a Steam sign-in from the last hour; in Tasks, only panel admins schedule one |
| `set_hostname` | `value` | `hostname "<value>"`: 1–64 characters. Lasts until the server restarts or a cfg sets it; no cfg is written |
| `set_teamname` | `team`: `ct` / `t`, `value` | `mp_teamname_1` / `mp_teamname_2`: up to 32 characters, empty for the default |
| `plugin` | `action`: `load` / `unload` / `reload`, `plugin` (a `plugins` name) | **@css/root.** `css_plugins load <folder>` (a `disabled` one by its path, for this run only: it stays in `disabled`), or `unload` / `reload` by the plugin's id. Refused for GameModeManager itself |
| `whois` | `steamid` | The admin flags and groups CounterStrikeSharp's AdminManager has for that SteamID on this server (CS2-SimpleAdmin's admins, admins.json, admin_groups.json, group flags merged), as `data` with one row: `flags`, `groups`, `immunity` (space-separated). The panel asks it for the person signed in, at most every 2 minutes per server, and gives them what those flags give in game. Not logged |
| `query` | `source`, `list`, `page` (from 1), `search` (name or SteamID64, up to 64), `filter` (one of the list's `filters`), `min` (K4-System's `kdboard` and `hsboard`: the kills a player needs, digits, 1 to 100000; GameModeManager 2.7.0 or newer, older ones ignore it) | A page of the list as `data`. Read only; not in the audit log unless refused |
| `moderate` | `source`, `list`, `action`, and the action's `fields` | The plugin's own console command: SimpleAdmin `css_addban` / `css_unban` / `css_addmute` / `css_addgag` / `css_addsilence` / `css_unmute` / `css_ungag` / `css_unsilence`, `css_warn #<userid>` (warn: only while the player is on that server, else refused), and (@css/root) `css_addadmin` / `css_deladmin` / `css_addgroup` / `css_delgroup`; VIPCore `css_vip_adduser` (`addvip`), `css_vip_updateuser` (`setgroup`, `settime`) and `css_vip_deleteuser` (`removevip`), with `minutes` turned into its `TimeMode` unit; and `server`'s `kick` (`kickid <userid>`) and `message` (SimpleAdmin's `css_psay #<userid> <text>`, up to 160 characters). Each action's `flag` is checked against the admin's flags on that server |
| `skins` | `view`: `loadout`, `items` with `weapon` (item definition; `-1` agents, `-2` music kits, `-3` pins), or `stickers` / `charms` with `search` and `page` | The signed-in player's own WeaponPaints skins as `data`. `loadout`: one row per weapon, knife and pair of gloves (`kind`, `weapon`, `name`, `image`, and for each team `t_` / `ct_`: `on`, `paint`, `finish`, `image`, `wear`, `seed`, `nametag`, `stattrak`, `stickers`: a JSON array of five, null or `value`, `name`, `image`, and `charm`: one of those as JSON). `items`: that weapon's finishes (`paint`, `name`, `image`, and an agent's `team`). `stickers`, `charms`: 60 a page (`id`, `name`, `image`) |
| `skin_set` | `weapon`, `team`: `t` / `ct` / `both`, `paint`, `wear` (0–1), `seed` (0–1000), `nametag` (up to 20), `stattrak`, `remove`: `true`. With `attachments`: `true`, `stickers`: five slots with a pipe between, each empty or `id;x;y;wear;scale;rotation`, and `charm`: empty or `id;x;y;z;seed`. Or `skins`: a JSON array of objects with those fields, all strings (up to 300), and optional `replace`: `t` / `ct` / `both` | Saves it in WeaponPaints' database, then runs `wp_refresh` if they're on. **Both commands act on `adminSteamId` only**: no argument names a player. Offered while `data` has `weaponpaints` with `available` (WeaponPaints is loaded, its database was really reached and `Panel.SkinPicker` isn't off; else `reason` says why). A `skins` list is saved in one transaction and reloads once; `replace` first puts those teams back to the player's own look. Skins the server doesn't have are left out, and `output` is how many. Its `database` is a hash of the database's own name for itself, so the panel can tell when servers use different ones; needs no admin flag. The panel sends `skin_set` once per `database` (through the server the player is on, else the next that answers) and to each server that sends none, one after another, so a pick is for all servers; databases in parallel, within 25 seconds in all; only skins in WeaponPaints' own item files |
| `store` | — | The signed-in player's cs2-store as `data`. The first row is theirs: `credits`, `here` (`yes` while they're on this server), `vip` (may buy VIP-only items: VIPs and staff; `yes` / `no`, empty when they're away and it can't be told). How they earn credits, when the agent sends it (newer GameModeManager): `earn.every` (seconds between payments), `earn.active` and `earn.idle` (each payment, playing or idle), `earn.kill`, from the first of cs2-store's `[Credits."..."]` rules in `config.toml` they match; `earn.vip` (each payment for VIPs, only when that's more and they aren't one); `earn.missions` (GameModeManager's credits per K4-System mission: `50-500`, or one amount). Then a row per item: `id`, `name`, `category`, `type`, `price`, `team` (`T` / `CT` or empty), `lasts` (seconds), `viponly`, `value` (a color, `random`, or a tag's text; a chat tag's color comes first, `{Red}Queen`), `image` (an agent's (`playerskin`) picture, from WeaponPaints' agent list by its model; GameModeManager 2.7.0 or newer), `owned` (`yes`, `free` by an admin flag, or empty), `on`, `sell` (credits back) and `until` (Unix time). Weapon models and gameplay items are left out |
| `store_do` | `action`: `buy` / `equip` / `unequip` / `sell`, `item` (its `id`) | Through cs2-store's own API, for the signed-in player while they're on this server. Refused for an item they can't see, a VIP-only one for someone who isn't a VIP or staff, too few credits, or the other team's |

Text that goes into a console line (`value`, `reason`, `group`, `name`, `search`; `flags` takes only letters, digits, `@ # / _ , -` and spaces) is refused by both sides when it has quotes,
semicolons, backslashes or control characters; a SteamID64 is 17 digits starting `7656119`.

Players see the usual chat lines. GameModeManager's log adds `[Panel] <adminName> (<adminSteamId>)`.

## Console notes for the agent

CounterStrikeSharp can't read the server console's output, so the agent opens a TCP connection to the server's own RCON
(the `ip` ConVar's address, else 127.0.0.1, on `hostport`, with `rcon_password`) for each `console` command, runs it and returns the reply.
`Panel.Console` is off by default. While it's off, or RCON isn't enabled (`-usercon` and a password), `console.available`
is false with the reason. The panel finds `Panel.Console` or `-usercon` in the reason and shows its own steps to turn it on,
translated, so keep those words in it.

`-usercon` makes CS2 accept RCON on the game port over TCP from any address, not only the agent's. Owners who turn the
console on should block TCP on the game port from the internet (the agent connects from the server itself) and use a long,
random `rcon_password`.

## Who may do what

The flags below are the defaults. Panel admins can change the flag for each panel area in Site settings (Permissions,
stored as `Permissions` in `panel.json`; `src/GmmPanel/Auth/PanelPermissions.cs` lists the areas): maps, warmup, rotation,
hostname and team names, plugins, console, MatchZy, live players, kick, message a player, chat log, player history, appeals, reports and
server admins. Settings, actions and the plugins' own lists keep their own flags.

The panel's own list (`panel.json`) holds only **panel admins**, made by the setup wizard, Site settings (Panel admins) or
`gmmpanel admin add`: they can do everything, even while the servers are offline. Everyone else signs in with Steam as a
player, and on each server gets what their admin flags there allow (`whois`), the same flags GameModeManager's in-game
pages and the plugins' commands ask for:

| Panel | Needs |
| --- | --- |
| Admin: Maps, Modes, votes | `@css/changemap` |
| Admin: Settings, Actions | each row's own flag (`settings[].flag`, `valueSettings[].flag`, `actions[].flag`; a cfg's `// permission:`, else `@css/cvar`) |
| Admin: Warmup, Rotation, hostname, team names | `@css/cvar` |
| Admin: Rounds (pause, timeouts, replay, freeze) | `rounds.flag` (`Actions.RoundsPermission`, default `@css/generic`) |
| Admin: MatchZy | `@css/config` |
| Admin: Console | `@css/rcon` |
| Admin: load, unload, reload plugins | `@css/root` |
| Admin: moderation lists | each list's and action's `flag` |

A flag's domain root counts for all of it (`@css/root` covers every `@css/` flag), as in CounterStrikeSharp. Status items
`settings[].flag`, `valueSettings[].flag`, `actions[].flag` and `rounds.flag` were added with this; an older agent leaves
them out and the panel assumes `@css/cvar` (`@css/generic` for rounds).
