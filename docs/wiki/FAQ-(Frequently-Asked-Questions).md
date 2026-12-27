<details>
<summary>My server shows Offline. What should I check first?</summary>
<br>

Work from the game server towards the panel:

1. **GameModeManager's log** (`/csgo/addons/counterstrikesharp/logs/`): lines starting `[Panel]` say whether it's connecting and why it can't.
2. **`Panel.Enabled`** is `true`, and **`Panel.Url`** is your panel's address with `wss://` in front and `/agent` at the end, like `wss://panel.example.com/agent`.
3. **`panel-secrets.json`** is next to `GameModeManager.json`, with the server's `Token` (and, if Cloudflare Access is in front of the address, the service token's `AccessClientId` and `AccessClientSecret`).
4. **cloudflared** is running next to the panel, and the tunnel's public hostname points at the panel.
5. **The token** is still the server's: making a new one under **Site settings → Servers** replaces the old one. Each server needs its own: a copied server folder brings its `panel-secrets.json` along, and two servers with one token keep throwing each other out.
6. **The address** in `Panel.Url` is one the panel answers to. A "400" in the log means it isn't: add it to `AllowedHosts` in the panel's `appsettings.json` (`PANEL_HOSTNAME` or `AGENT_HOSTNAME` in Docker's `.env`) and restart the panel.

GameModeManager reads both files only as it loads, so after editing one, restart the server or run `css_plugins reload GameModeManager` in its console. A map change isn't enough.

If it shows Online but does nothing while it's empty, see the next question.

</details>

<details>
<summary>Why doesn't an empty server do what I ask in the panel?</summary>
<br>

CS2 puts an empty server to sleep, and GameModeManager 2.6.0 and older can't answer the panel until someone joins. Put `sv_hibernate_when_empty 0` in the server's `server.cfg`, or update GameModeManager.

</details>

<details>
<summary>How should I name my servers? I have two Deathmatch servers.</summary>
<br>

Each server has two names:

- **A display name**, what people see on its tab, card and pages, like `Deathmatch #2` or `FFA Deathmatch · EU`. Any text, up to 24 characters, and you can change it any time under **Site settings → Servers → Settings**. Two servers can share one if you want, but the panel will mention it, since people can't tell them apart.
- **An ID**, made from the display name when you add the server (`Deathmatch #2` becomes `Deathmatch-2`), or one you choose. Its token, history, graphs, links and `ServerName` in `GameModeManager.json` go by it, so it never changes and each server has its own.

So name them however reads best; the panel keeps them apart. The same **Settings** has a **Description**: up to 4 short lines on the server's page, under its header, with **bold**, *italic* and links.

</details>

<details>
<summary>I have a lot of servers. Do they all fit on the home page?</summary>
<br>

Yes. The home page lists every server with its mode, map and players, 25 a page and busiest first, with a search, a mode
filter, sorting and a Connect button. A server's name opens its own page: who's on, graphs and recent maps.

</details>

<details>
<summary>I moved the panel to a new domain. Do my servers need new tokens?</summary>
<br>

No. A token doesn't depend on the address. Set the new address under **Site settings → Servers → Agent address**, so the panel shows the right one for servers you add later. Then change only the `Url` line in each server's `GameModeManager.json`, and restart the server or run `css_plugins reload GameModeManager` in its console. Its `panel-secrets.json` stays as it is.

Don't paste the whole `Panel` block over one that works: it would put settings like `PublicAddress`, `PluginData`, `Countries` and `DatabaseTls` back to their defaults.

Put the new address in the panel's `AllowedHosts` too (`PANEL_HOSTNAME` in Docker's `.env`), and restart the panel. Until then it refuses the new name.

</details>

<details>
<summary>Why does http://127.0.0.1:5080 say "400 Bad Request"?</summary>
<br>

On purpose. Outside Development the panel only answers through its https address, so sign-in cookies are never sent without encryption. Open `https://panel.<your domain>` instead. Only `/healthz` answers on 127.0.0.1, for health checks.

If you get it through your https address too, either `AllowedHosts` has another name in it, or the panel doesn't trust the proxy in front of it: add the proxy to `Panel:TrustedProxies`, as a range like `10.0.0.5/32`. See [Other ways to host](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#other-ways-to-host).

</details>

<details>
<summary>A staff member can't see Admin in the header. Why?</summary>
<br>

The panel gives them what their admin flags give them **on the server picked at the top of the Admin sidebar**. Check that:

- They have the flag on that server (`admins.json`, `admin_groups.json` or CS2-SimpleAdmin).
- The server is online, because GameModeManager is what tells the panel their flags.
- The flag matches **Site settings → Permissions** for that part.

`@css/vip` and `@css/reservation` are perks, not staff powers. See [Permissions](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Permissions).

</details>

<details>
<summary>Why is the Connect button missing or wrong?</summary>
<br>

The panel uses the address GameModeManager reports. A hosted server is often behind an address the game can't see itself, so set `Panel.PublicAddress` to the `ip:port` players connect to. See GameModeManager's [Panel Settings](https://github.com/nickj609/GameModeManager/wiki/Configuration#panel-settings).

</details>

<details>
<summary>Why is the Console empty, or missing?</summary>
<br>

The console is off by default. To turn it on, set `Panel.Console` to `true` in GameModeManager, set a strong `rcon_password`, and start the server with `-usercon`; the Console tab says which is missing. GameModeManager sends the commands through the server's own RCON, so their output comes back to the panel. `-usercon` makes CS2 accept RCON on the game port over TCP from anywhere, so block TCP on that port from the internet if your host lets you. The Console also needs `@css/rcon` by default, and a Steam sign-in from the last hour.

</details>

<details>
<summary>Why are Bans, Mutes and Warnings empty?</summary>
<br>

They come from [CS2-SimpleAdmin](https://github.com/daffyyyy/CS2-SimpleAdmin)'s database, which GameModeManager reads. Install CS2-SimpleAdmin on the server picked at the top of the Admin sidebar and check that it's loaded. Bans and mutes go through CS2-SimpleAdmin's own commands, so its Discord posts and in-game messages work as usual.

</details>

<details>
<summary>Why can't I warn a player who's offline?</summary>
<br>

CS2-SimpleAdmin's `css_warn` only works on a player who is on the server. The panel offers **Warn** while they're on the server picked at the top of the Admin sidebar. Bans, mutes and gags work offline, by SteamID.

</details>

<details>
<summary>How do I turn on Skins, the Store, VIP or ranks?</summary>
<br>

They're off by default. For each one:

1. Install its plugin on your servers: [WeaponPaints](https://github.com/Nereziel/cs2-WeaponPaints) for Skins, [cs2-store](https://github.com/schwarper/cs2-store) for the Store, [VIPCore](https://github.com/partiusfabaa/cs2-VIPCore) for VIP, or [K4-System](https://github.com/karola3vax/K4-System) 8 for Ranks & missions.
2. Put a MySQL or MariaDB login in the plugin's own config. Use the same database on every server. The panel never sees the login.
3. Switch the feature on under **Site settings → Features**.

See [Features](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#features) for what each one needs.

</details>

<details>
<summary>I turned one on, but its page is empty or missing. Why?</summary>
<br>

Check **Admin → Plugins** for a server that has the plugin: its row says whether the plugin is loaded and whether the panel can read its database. The server also has to be online, with `PluginData` on in GameModeManager's [Panel Settings](https://github.com/nickj609/GameModeManager/wiki/Configuration#panel-settings). K4-System starts on SQLite, which the panel can't read: set its storage to MySQL. The VIP page also needs text or a payment link under **Site settings → Pages → VIP**.

</details>

<details>
<summary>Can Skins get my server banned?</summary>
<br>

It's possible. Valve can ban the login token (GSLT) of a server that shows items players don't own. That comes from WeaponPaints itself, with or without the panel, so it's your call.

</details>

<details>
<summary>Why can't a player buy, equip or sell in the Store?</summary>
<br>

They have to be on a server with cs2-store, because the purchase goes through the store's own plugin there. Items marked `"viponly": "true"` are only for VIPs and staff, and models and items that change the game stay in the in-game menu.

</details>

<details>
<summary>Does the panel take payments for VIP?</summary>
<br>

No. The VIP page links to your own payment page, on any site. Buyers include their SteamID or send it to staff; check the payment, then add them under **Admin → VIPs**. See [VIP page](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#vip-page).

</details>

<details>
<summary>Why do admins see "Not available" on the VIP page?</summary>
<br>

Their role ranks above VIP, so there's nothing for them to buy. VIPCore gives its in-game perks by its own groups only, so an admin who wants them needs adding under **Admin → VIPs** too.

</details>

<details>
<summary>Why do ranks show chevrons instead of CS2's emblems?</summary>
<br>

CS2's emblems don't come with the panel. Run `tools/GameArt` once to copy the emblems from an installed CS2 into your data folder. See [CS2's map screenshots](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#cs2s-map-screenshots).

</details>

<details>
<summary>Where do the backgrounds and map pictures come from?</summary>
<br>

CS2's backgrounds and map pictures don't come with the panel. `tools/GameArt` takes CS2's menu scenery and map screenshots from an installed game into your data folder, and with `--workshop` your Workshop maps' pictures from Steam (sharper banners with a Steam Web API key). See [Workshop maps](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#workshop-maps). You can also upload your own pictures and short videos under **Site settings → Backgrounds** and **Map pictures**. See [Backgrounds](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#backgrounds).

</details>

<details>
<summary>Why do some players have no country flag?</summary>
<br>

GameModeManager looks each player's country up on the game server when they join, with the free [DB-IP Lite](https://db-ip.com) database, and sends only the country code. A player gets a flag the first time they join after the panel is set up. A ban gets one from the IP CS2-SimpleAdmin keeps with it, so it has one even if the player never came back, and none if it was given without an IP. Players on a local network have none either. The panel never stores IP addresses for this. **Player countries** can be turned off under **Site settings → Features**.

</details>

<details>
<summary>How do I move the panel to another computer?</summary>
<br>

Download a backup under **Site settings → Backup**, set up the panel on the new computer, restore it there and restart the panel. Then run cloudflared on the new computer with the same tunnel token, and stop it on the old one. Game servers don't need any change, because their address and tokens stay the same.

Cloudflare's Free plan takes uploads of up to 100 MB, and the panel backups of up to 300 MB. For a bigger one, see [Restoring a big backup](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#restoring-a-big-backup).

</details>

<details>
<summary>Status says a file couldn't be read. What do I do?</summary>
<br>

It's an old file (from before `panel.db`, or an old backup restored) that the panel couldn't import, kept as `data/<name>.corrupt-<time>.json` (the history's in `data/history/`). To get it back, stop the panel, fix the file (or take it from an old backup zip), name it back, and start the panel: its records replace that list's in `panel.db`, so anything added since is lost. If nothing in it is needed, delete the copy. If `panel.json` can't be read, the panel doesn't start and its log says which line to fix. If that happens while it runs, it keeps the settings it had, and Status says which line to fix.

</details>

<details>
<summary>Does it work with game hosts that only give game ports?</summary>
<br>

Yes. GameModeManager connects out to the panel through Cloudflare, like a browser does, so the game host opens no port and needs no extra service.

</details>

<details>
<summary>Can players hide their profile?</summary>
<br>

Yes, on **My profile**, or only parts of it: servers and last seen, play time, country, rank and missions, or loadouts. Parts left out are gone from the profile only; the boards on Stats still list the player, though a server page's most played this week leaves out anyone hiding their play time or servers. A hidden profile only says that it's private, and the panel's public pages don't show your name: live player lists show **Hidden**. On the server itself, and in the list signed-in players pick from to report someone, your name still shows. Staff still see everything on the player's staff page. The owner can turn public profiles off for everyone under **Site settings → Features**.

</details>
