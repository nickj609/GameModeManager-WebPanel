> [!NOTE]
> The panel uses the same admin flags as the game, so staff get the same powers in the browser as in the in-game menus, and nothing more. Changes count within 2 minutes; no restart is needed.

# Who Can Do What
| Who | How they get it | What they see |
| --- | --- | --- |
| **Visitors** | Not signed in | The servers, who's on, the graphs, Stats, Bans, Missions, VIP, Rules, Staff and public profiles (each one only if its [feature](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#features) is on), Game modes while the Servers page shows them, [your own pages](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#your-own-pages) and Privacy. |
| **Players** | Signed in through Steam, with no admin flags | Also My profile: their bans, mutes and warnings, and their own appeals and reports. Skins and Store are theirs to use when those features are on. |
| **VIPs** | VIPCore (with the VIP feature on), or `@css/vip` (or only `@css/reservation`) | The same as players, with a VIP tag. These flags are perks, not staff powers. |
| **Staff** | Any other admin flag on a server | **Admin** in the header. Its sidebar has the server picked (its overview, game and moderation), then what covers all servers (the **Dashboard**, with their servers and tabs for **Tasks** and, for panel admins, the **Audit log**, then the players, with **Appeals & reports** last), limited to what their flags allow. On a short window the groups that don't fit fold, never the open page's. Someone with one server has no scope headings: the overview comes first, **Tasks** is the last of the game sections (under the overview if they have no game sections), and **Audit log** is a tab of the overview. Reports, the chat log, who's on and player history show only the servers they have flags on. |
| **Panel admins** | Listed under **Site settings → Panel admins** | Everything, on every server, including Site settings and the audit log. |

Anyone who can read a list in Admin can also export it (CSV or JSON, up to 2,000 rows); each export is in the audit log.

Admin flags come from each server: CounterStrikeSharp's `admins.json` and `admin_groups.json`, and CS2-SimpleAdmin's admins. GameModeManager tells the panel the flags of whoever signs in, and the panel checks them before each command. It asks the server again after 2 minutes, so staff whose flags you take away can keep them on the panel that long. As in game, staff can't kick, ban, mute or warn an admin with a higher immunity, or change or remove one. On the admin lists they can't give an immunity above their own or a group with a higher one, and only panel admins give `@css/root` or `@css/rcon` (named or through a group). They also can't lift their own punishment, or open their own appeal or a report about themselves. While a server is offline, its last answer counts for up to 12 hours.

A server's owner can limit the panel there, for everyone, panel admins too, with GameModeManager's [`Panel.Allow`](https://github.com/nickj609/GameModeManager/wiki/Configuration#panel-settings) (2.7.0+). What it leaves out is turned off on that server's pages, with the reason on hover, and **Site settings → Servers** names what it allows.

A panel admin can be limited to some servers (**Site settings → Panel admins → Servers**). They can do everything on those, but can't open Site settings or the audit log, and on other servers they see what a player sees.

Console commands, on the Console tab or in Tasks, also need a Steam sign-in from the last hour. Only panel admins of those servers can schedule one, and each run checks they still are. So do loading and unloading plugins, and changing a server's admins and groups. The console refuses lines with `rcon_password`, `sv_password`, `tv_password`, `tv_relaypassword` or `rcon`: a guard against slips, not a wall, so give `@css/rcon` only to people you trust with the server.

> [!WARNING]
> Connect only servers whose admins you trust. A ban counts on every server that shares CS2-SimpleAdmin's database, so their staff can lift each other's bans, and a server's token can add players and chat to the shared player history.

# Panel Permissions
**Site settings → Permissions** sets the flag each part of the panel needs. These are the defaults:

| Part | Default flag | Where |
| --- | --- | --- |
| Maps, modes and votes | `@css/changemap` | Admin: Maps and Modes |
| Warmup | `@css/cvar` | Admin: Overview, to start, schedule and end warmups |
| Rotation | `@css/cvar` | Admin: Rotation, for maps, modes and RTV |
| Hostname and team names | `@css/cvar` | Admin: Overview |
| Load, unload and reload plugins | `@css/root` | Admin: the buttons on Overview's Plugins tab |
| Console | `@css/rcon` | Admin: Overview's Console tab |
| MatchZy | `@css/config` | Admin: MatchZy |
| Live players | `@css/generic` | Admin: Who's on, with score and ping |
| Kick | `@css/kick` | Admin: Kick on Who's on |
| Message a player | `@css/chat` | Admin: Message on Who's on and a player's page, with CS2-SimpleAdmin |
| Chat log | `@css/chat` | Admin: Chat log |
| Player history | `@css/generic` | Admin: Player history, and each player's page, with the staff notes written on that server (and those from before 2.7.0) |
| Ban appeals | `@css/unban` | Admin: Appeals & reports, to read, accept (unban) and reject appeals about bans from that server (GameModeManager 2.7.0 or newer; older appeals, and those about bans from servers not on the panel, go to all staff with this flag) |
| Player reports | `@css/kick` | Admin: Appeals & reports, to read, claim and close reports, with the player's last chat lines before each one, and kick the reported player |
| Server admins | `@css/generic` | Admin: Server admins, CounterStrikeSharp's admins and groups, read only |

# Set by the Server
Some flags aren't in Permissions, because the server decides them, the same as in game:

- **Settings and actions:** each cfg's `// permission:` header, else `@css/cvar`. See GameModeManager's [FAQ](https://github.com/nickj609/GameModeManager/wiki/FAQ-(Frequently-Asked-Questions)).
- **Rounds:** GameModeManager's rounds flag, also for End round and Restart match after a setting change (with `@css/cvar`).
- **CS2-SimpleAdmin:** its own command flags. Ban `@css/ban`, unban `@css/unban`, mute and gag `@css/chat`, warn `@css/kick`, and admins and groups `@css/root`.
- **VIPCore:** its VIPs need `@css/root`.
