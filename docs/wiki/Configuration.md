> [!NOTE]
> Almost everything is set in the panel itself, under **Site settings** (panel admins only). It's saved in `data/panel.json`; you don't need to edit that file. GameModeManager's own side of the panel is its `Panel` settings: see [GameModeManager's Configuration](https://github.com/nickj609/GameModeManager/wiki/Configuration#panel-settings).

# Site Settings
Site settings has one section at a time, picked in the menu on the left. A link like `/site#discord` opens that section.

| Group | Section | What it sets |
| --- | --- | --- |
| Site | **Appearance** | The site's name, a logo (PNG, JPEG, WebP or SVG, up to 512 KB; see [SVG logos](#svg-logos)), an optional smaller logo for the footer, a favicon (the browser tab's icon: PNG, ICO or SVG; the default is a white crosshair; a square PNG of 192 px or more is also the icon when someone adds the panel to a phone's home screen, with the site's name and accent), the line under it, the footer text, the theme people start with, the corner rounding, the default language, the [time zone](#time-zone), and the [colors and background](#colors-and-background). |
| Site | **Pages** | Each page's name, address, title and description, and whether it's linked in the header, the footer, both or neither, and whether those links open a new tab. Call Store "Shop" and it moves to `/shop`, unless you type another address; the built-in address keeps working and leads to yours. The title matches the name unless you write one. The description can have links and bold, like `[Report a player](/report)`. What you type is the same in every language. Bans (bans and mutes from CS2-SimpleAdmin) is linked in the header until you move it. Rules, Report, Appeal and Staff are in the footer until you take them out, as [help links](#staff-page-and-help-links). Rules, VIP and Privacy have their text here too: see [Rules](#rules), [VIP page](#vip-page) and [Privacy](#privacy). |
| Site | **Menu** | Up to 6 links of your own in the header, to other sites or a panel address. One or two show beside the pages; three or more, or a narrower window, go in one menu you name ("Community" by default). Each can open in a new tab and has an icon for the phone menu. A link to a page that's off, or already in the header, is left out. |
| Site | **Social** | Icons in the footer and at the top of the phone menu (Discord, YouTube, Twitch ...). They open in a new tab and use the accent color unless you give one its own. |
| Site | **Features** | Switch off parts of the panel you don't want. See [Features](#features). |
| Pictures | **Backgrounds** | Upload pictures or short WebM/MP4 videos (up to 25 MB), and give each a display name. They're public: anyone can open them, visitors included. |
| Pictures | **Map pictures** | The map squares on server pages, recent maps and the Admin overview: one picture per map (up to 2 MB), named after the map. |
| People | **Panel admins** | Who has full access. |
| People | **Permissions** | The admin flag each part of the panel needs. See [Permissions](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Permissions). |
| Connections | **Servers** | Add and remove game servers, make a new token for one, copy its card for your website, see the `Panel` settings for its `GameModeManager.json`, and change the address game servers connect to. |
| Connections | **Discord** | A channel's webhook, and what to post there. See [Discord](#discord). |
| Data | **Status** | The panel's version and whether a newer one is out, whether it runs in Development, whether others can read its data folder (Linux), a restore waiting for a restart (or how the last one went), old data files it couldn't read, the database's size, and each server's GameModeManager and CounterStrikeSharp versions and console. |
| Data | **Retention** | How long records are kept. See [What the panel keeps](#what-the-panel-keeps). |
| Data | **Backup** | Download the settings and records as one zip (`panel.json` and `panel.db`), and restore it on a new machine. A restore goes in when the panel next starts: restart it to finish, or **Cancel restore** before then. Restore only backups from your own panel: a `panel.db` with triggers or views the panel doesn't make is refused. What was there is kept as `data/before-restore-<time>.zip`; if the restore fails, nothing changes and the zip is kept as `data/restore-failed-<time>.zip` (the newest 3 of each are kept). Sign-ins are never in a backup, and a restore keeps the ones there. Backups from before `panel.db` still restore. **Scheduled backups** make the same zip every day or week, kept in `data/backups` or a folder you mount. See [Scheduled backups](#scheduled-backups). |

## SVG Logos
An SVG logo is drawn inside the page instead of as a picture, so it follows the theme, in the header and the footer:

- `fill="currentColor"` (or `stroke="currentColor"`) is the text color: white in the dark theme, black in the light one.
- `class="accent"` fills a shape with the accent color, and `class="accent-stroke"` outlines it with it.
- Any other color stays as it is.

```svg
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 26">
  <text x="0" y="22" font-family="Barlow Condensed" font-weight="700" font-size="26" fill="currentColor">EXAMPLE</text>
  <text x="92" y="22" font-family="Barlow Condensed" font-weight="700" font-size="26" class="accent">.gg</text>
</svg>
```

The panel keeps only the shapes and text: scripts, event handlers, styles, embedded pictures and links to other files are removed when you upload it. Text can use the panel's own fonts, Barlow and Barlow Condensed.

# Colors and Background
**Site settings → Appearance** sets these for everyone:

| Part | Setting | What it does |
| --- | --- | --- |
| Servers page | Banner at the top, Tagline | A wide banner across the top of the Servers page: the logo with the tagline under it, over a glow in the accent color, dark in both themes. Off by default. An empty tagline says "Counter-Strike 2 community" in each reader's language. An SVG logo stays sharp at that size. |
| Servers page | Banner picture | Your own picture in place of the drawn banner: PNG, JPEG, WebP or SVG, up to 2 MB. Best at 1920 × 240 pixels, or 3840 × 480 to stay sharp on high-resolution screens. Phones show about the middle 500 of the 1920, and windows wider than 1920 trim the top and bottom a little, so keep the logo in the middle. An SVG can use the site's colors: `currentColor` is the banner's light text color, `class="accent"` fills with the accent and `class="accent-stroke"` draws with it. |
| Servers page | Top players this week, New this week | Who has played the most since Monday, and who played for the first time. The carousel can show the same, so turn these off if you'd rather not have both. On by default. |
| Servers page | Game modes | Every game mode your servers have, whether or not one is playing it, each with a picture of one of its maps, or of another map when none of its own has one. The ones being played come first, then the most played. With more than 12, it shows 8. Each opens a page about that mode, with the skills it trains, its settings and its commands, and so does the mode on a server's own page. **All modes** (`/modes`) has them all. Shown when there are two or more. Off by default. |
| Servers page | Chat commands | What players can type, in groups you write yourself, like one for each kind of game mode. `## Surf, Bhop \| Timers and records` starts a group with a line about it, then a command per line (`!r Back to the start`). A line without a command is only words. Markdown works in the text. Commands copied from MOTDManager's pages work too. A group is for the modes it names (`Surf, Bhop`), and one called `Every mode` is for all of them. The page shows three groups: the ones for every mode in full, then those of your most played modes, with up to 6 lines each. A mode's own page has all of its commands. Off by default, and nothing shows while the box is empty. |
| Servers page | Mode descriptions | What a mode is, the skills it trains and its settings, one mode per line, like `Battle Ball \| Get the ball into the other goal \| Teamwork, Movement \| Fall damage off`. The usual modes (Competitive, Retakes, Surf and about 20 more) have a description already, in every language. The settings on a mode's page (rounds, friendly fire, team collision, weapons ...) come from its cfg files, from GameModeManager 2.7.0; ones you write yourself take their place. Write a line to change a mode, to add one of your own, or with nothing after the first `\|` to show no description. |
| Servers page | Explore | A card for each feature that's on (skins, ranks, missions, the store, VIP) and for your Discord link. Ranks says who's first, Missions and Store what the player has done today and their credits, and VIP your tiers. Off by default. |
| Servers page | Carousel, Behind the carousel | A band across the page, as tall as the banner. **Player of the week** is whoever has played most and isn't banned, with a Join button when you have a Discord link. **Leaderboard** is the top 3 by points, and **Missions** is a signed-in player's own for today, or what each level gives. Those two need K4-System. Two or more take turns every 8 seconds, but not while someone points at them or with **Background motion** off. The arrows or a swipe go through them, and stop the turns. What's behind it stays in place while the page scrolls past, with the slow motion of the other backgrounds (**Background motion** turns that off): the site's own background by default, or one of your background pictures. Off by default. For anyone whose device asks for less motion, it scrolls along. |
| Theme | Theme | System, Dark or Light. Each person can pick their own with the switch in the header. |
| Theme | Accent | Buttons, links, icons and the panel's side bars. Text on it turns black or white, whichever is easier to read. |
| Theme | Notifications | Heads-up states: reports, notes, pauses. |
| Theme | Surface | The page, in the dark theme: solid pages and the panel over a background alike (menus and pop-ups follow it, toned down). The light theme keeps its pale grays with a faint tint of its hue. |
| Theme | Title font | Barlow Condensed (the default), Barlow, the device's own font (titles and text) or a rounded one where the device has it. |
| Theme | Corner rounding | 0 (square) to 16 px. |
| Theme | Pattern, Pattern strength | Lines, dots, grid or none, on panels and on banners without a picture (profiles and server pages; pages with a banner have none below it). Players can pick one of the same patterns for their own banner. Not shown on phones. A new site starts with lines at 4%. One set up with 1.4.1 or older keeps the pattern it had. |
| Theme | Profile banner | Default (the server pages' gradient with the pattern) or one of the background pictures, for profiles that haven't picked their own. Each player can pick another. |
| Header and footer | Dark theme, Light theme | The header and footer in each theme. The light one must be pale, as its text is dark. |
| Header and footer | Logo size | The header logo's height, 24 to 48 px (31 by default). |
| Header and footer | Opacity | 100% is solid. Down to 70% lets the page show through, blurred, as it scrolls under the header. Pages with a background stay solid. |
| Pages with a background | Background, Darken | The scene behind all these pages, and how dark it is. Default is a room lit in the accent color; Smoke and Plain are calmer, drawn ones; the rest are your background pictures and videos. Each person can pick another. |
| Pages with a background | Behind the picture | What shows before the scene loads. |
| Pages with a background | Panel opacity | 100% is solid. Lower lets the background show faintly through the panel, blurred. 90% by default. |
| Pages with a background | Background motion, Server pages show their map | Whether scenes move; and on (the default), a server's page shows its map, off, the same background as the rest. |

The light theme follows the accent, but keeps its own grays (tinted by the surface): the other colors are for the dark theme. A color that would make text hard to read isn't saved.

**Theme file:** Export theme saves the look as a `.json` file (colors, font, logo size, rounding, opacity, pattern, darken and motion; not the site's name, texts, logos, backgrounds or language), to keep a copy or share it. Import loads one, checked like the form. **Reset** puts the colors, pattern and background back to the panel's own and keeps the name and logos. A site set up before 2026-12 keeps its panel or page color as the surface.

# Time zone
**Appearance → Time zone** is the panel's own clock: scheduled tasks and [scheduled backups](#scheduled-backups) run by it (a daily task at 04:00 is 04:00 there, through clock changes), and the dates the panel writes, the Tasks page and the home page's peak hours use it. The Tasks page shows it beside each daily or one-off task and under the time fields.

**Server default** is the host's zone: `TZ` in Docker (UTC without it), the machine's zone elsewhere. To set it in Docker instead, add `TZ: Europe/London` (an [IANA id](https://en.wikipedia.org/wiki/List_of_tz_database_time_zones)) under the panel's `environment` in `docker-compose.yml`. The release image carries the zone data; a test build on the Pi (`tools/update-pi.ps1`) reads the Pi's own, mounted read-only. A clock change that skips a task's time runs it when the gap ends (02:30 runs at 03:00); a time that happens twice runs once, the first time.

Times are kept in UTC, so changing the zone moves nothing that's saved: a one-off task keeps its moment, and each daily task's next run moves to its time in the new zone. The panel's log files are named and stamped in UTC whatever the zone (see [Logging](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Logging)).

# Theme and Motion
Each person picks these for themselves, and their browser remembers them:

| Setting | |
| --- | --- |
| Theme | The sun / moon button in the header. Until they use it, it's the site's theme, which follows their system unless Appearance says dark or light. |
| Motion | Whether backgrounds move: in the background button's menu (bottom-right corner), or the menu on phones. It starts on, unless Appearance turns it off or the person's system asks for less motion (on Windows: Settings → Accessibility → Visual effects → Animation effects). |

The button in the bottom-right corner of Stats, Bans and the other pages with a background picks their own background for these pages. Players choose the background of their public profile on **My profile**.

# Features
Turning a feature off hides its page, links, buttons and notifications. What's saved, like old reports or the rules, is kept. A feature that needs a newer GameModeManager than some servers run names them under it, with the version.

| Feature | What it is |
| --- | --- |
| Public profiles | Each player's page (`/u/...`), linked from names everywhere. Players can still hide theirs. A player with an active ban has a red **Banned** tag there, which opens that ban on Bans and shows when it ends on hover. |
| Player reports | Signed-in players report others, with an optional evidence link (a clip, demo or screenshot, `https://` or `http://`) shown to staff and in the Discord post; staff answer them under **Admin → Appeals & reports**. |
| Ban appeals | Banned players appeal on My profile (Bans links to it, and their own active ban there has an **Appeal** button); staff answer them under **Admin → Appeals & reports**. Accepting an appeal unbans through CS2-SimpleAdmin. |
| Rules page | The rules from **Pages → Rules**, linked in the footer and on the report form. Each rule has its own address (`/rules#rule-4`), which its link icon copies. |
| Play-time leaderboards | Play time on Stats (all time, this week, newest players), and the maps played. |
| Player countries | A world map and the top countries on each server's page and on Stats. GameModeManager sends each player's country, never their IP. |
| Linked accounts | For staff with `@css/ban`: other accounts that shared a player's IP. Needs GameModeManager 2.6.0. See [Linked accounts](#linked-accounts). |
| Status widget | The embeddable server card and `/status.json`. |
| Hall of fame | **On when Ranks & missions is**, unless you switch it yourself. A tab on Stats with each month's top players. See [Hall of fame](#hall-of-fame). |
| Rank badge | **Off by default.** A signed-in player's K4-System rank in their account menu, with Ranks & missions on. |
| Search engines | **Off by default.** Lets search engines list the public pages, once **Public address** under the switches is set. See [Search engines](#search-engines). |
| Staff page | **Off by default.** A public `/staff` page with the panel admins and moderators who chose to be listed. See [Staff page and help links](#staff-page-and-help-links). |
| Skins | **Off by default.** Needs GameModeManager 2.5.0. Players pick their own WeaponPaints skins. See [Skins](#skins). |
| Store | **Off by default.** Needs GameModeManager 2.5.0. Players buy, equip and sell their cs2-store items. See [Store](#store). |
| VIP | **Off by default.** Needs GameModeManager 2.5.0. VIPCore's VIPs for all servers, under **Admin → VIPs**. See [VIP](#vip). |
| Ranks & missions | **Off by default.** Needs GameModeManager 2.5.0. K4-System's ranks, stats, missions and achievements. See [Ranks and missions](#ranks-and-missions). |

## Linked accounts
Two places show them:

- A **Linked accounts** tab on each player's page: other accounts that used one of their IPs, with a warning when one is banned.
- **Linked accounts** under Moderation: players with no ban who used a banned player's IP after the ban, in the last 30 days.

It needs CS2-SimpleAdmin with `CheckMultiAccountsByIp` on, which is its default. GameModeManager compares the IPs on the game server and sends only which accounts match, never an IP. People in one home or on one LAN share an IP too, so check before banning.

## Hall of fame
At the end of each month, in the panel's time zone, the panel keeps the top 10 of K4-System's Ranks board and of that month's play time. They're kept for good. Change the number with **Players kept from each board every month** under **Stats**, below the switches.

- The current month leads the tab: the top 3 on each board if it ended now, and a signed-in player's own place under them.
- A player who placed gets a badge on their public profile for each month. Players who hide their profile aren't shown.
- If the panel is off when a month ends, that month is kept when the panel starts again, with the boards as they are then.

## Skins
Signed-in players pick their own [WeaponPaints](https://github.com/Nereziel/cs2-WeaponPaints) skins, knife, gloves, stickers, charms, agents, music kits and pins, for all servers at once. Most of them have a 3D view. Players can keep up to 10 named loadouts and put one on in one click. Saved loadouts show on their public profile, unless they hide them.

Every server with WeaponPaints loaded takes part, using the database login in its own `WeaponPaints.json`. The panel never sees that login. Use one database for all of them. WeaponPaints' row under **Admin → Plugins** shows whether its database answers and whether it's the same one as on the other servers. Load or unload the plugin there.

Valve can ban the login tokens (GSLT) of servers that show items players don't own.

## Store
Signed-in players see their [cs2-store](https://github.com/schwarper/cs2-store) credits and items. While they're on a server, they can buy, equip and sell.

- **What it offers:** trails, bullet tracers, smoke and player colors, accessories, wings, agents, chat colors and tags. Agents need GameModeManager 2.7.0, and show their picture when WeaponPaints is installed.
- **What stays in the in-game menu:** weapon models, and items that change the game (weapons, health, speed ...).
- **How to earn credits:** the page shows the player's rates from cs2-store's `config.toml`, the VIP rate beside them when it's higher, and GameModeManager's mission credits.
- **Items for some players:** an item with a `flag` shows only to players with that flag, for free, as in game. Add `"viponly": "true"` to an item to sell it to VIPs and staff only.

Finished K4-System missions can give credits too: see `Store` in [GameModeManager's Configuration](https://github.com/nickj609/GameModeManager/wiki/Configuration).

## VIP
For servers with [VIPCore](https://github.com/partiusfabaa/cs2-VIPCore) and its MySQL or MariaDB database. **Admin → VIPs** lists the VIPs of all servers. Adding, changing or removing one does it on every server with VIPCore, also while the player is offline. It needs `@css/root`, as VIPCore's own commands do.

- **Length** is a number and a unit (minutes to years), or Permanent. For a VIP with time left, **Add** adds the new length to it, and **Replace** starts it from now.
- **Change tier** lists the tiers in the VIP page's order, with their prices. Each is marked **Upgrade**, **Downgrade** or **Current**.
- Players see their group and when it ends on My profile, with a VIP tag.

What a group gives is each server's own. Use the same group names in every `vip.json`, with different perks where you like. Use one database and the same `ServerId` in every `vip_core.json`, so a server that's offline doesn't miss a change.

## Ranks and missions
For servers with [K4-System](https://github.com/karola3vax/K4-System) 8 and its MySQL or MariaDB storage. Its default storage, SQLite, can't be read. The panel only reads: it changes nothing in K4-System.

| Where | What it adds | GameModeManager |
| --- | --- | --- |
| Stats | Ranks and Missions (who finished the most) boards | 2.5.0 |
| Stats | A Kills board, while K4's stats module is on | 2.6.0 |
| Stats | K/D and HS% boards, for players with enough kills: 100, or as set in **Kills before a player is ranked** under **Stats**, below the switches | 2.7.0 |
| Missions | What a day and a week of missions pay, the player's own missions, and every mission K4 can hand out | 2.5.0 |
| Missions | An **Achievements** tab with the player's progress and how rare each one is among ranked players, while K4's achievements module is on | 2.6.0 |
| Public profile | Rank, points and completed missions (K4 keeps two weeks) | 2.5.0 |
| Public profile | K/D, HS%, rounds won and unlocked achievements | 2.6.0 |
| My profile | Today's missions | 2.5.0 |

**Several servers.** Servers with the same K4 database and `table-prefix` share one set of ranks and missions, which suits most. Set each server's points preset in K4 so no mode earns faster, and use the same missions time zone, `ranks.jsonc` and `missions.jsonc` on all of them. A server with its own database or `table-prefix` has its own boards, and Stats then has a server list beside the search. Profiles, missions and achievements read the first set. K4 doesn't keep the mode a kill was in, so there's no mode filter.

**Pictures.** For CS2's rank emblems and mission icons, run [tools/GameArt](#cs2s-map-screenshots). Without it, ranks get chevrons and missions the panel's own icons.

K4-System's row under **Admin → Plugins** shows whether its ranks can be read.

# Search engines
Every page tells search engines not to list it (`noindex`) until you turn on **Search engines** in **Site settings → Features** and type the panel's **Public address** under the switches: its `https://` address alone, like `https://panel.example.gg`. Then:

- The public pages may be listed, each under its address on the public address (its canonical address): the server list, each server's page, Rules, VIP, Missions, Game modes, the Stats boards and [your own pages](#your-own-pages) that are linked in the header or the footer. They're listed only as a signed-out visitor sees them.
- `/sitemap.xml` lists those pages that are there (a page that's off, Rules without rules, VIP without tiers are left out), and each server's page.
- `robots.txt` names the sitemap and keeps crawlers out of sign-in, Site settings, the staff pages, My profile, Report, Skins and Store.

Profiles (`/u/...`), Bans, the Staff page, Privacy, sign-in, a page of yours that's linked in neither and every page seen signed in stay `noindex`. With the switch off or no public address, `robots.txt` asks every crawler to stay away and `/sitemap.xml` isn't there. A search engine can take weeks to list the pages, and to drop them after you turn this off.

# Server list
Each server's **Settings** in **Site settings → Servers** also has its **Location** (a region, like Europe, or a country) and up to 5 **Tags** of your own, split by commas (`Competitive, 128 tick`). The server list shows them as chips under the server's name. A tag chip shows only the servers with that tag; once servers are in two or more places, a **Location** list in the search does the same, and so does a location chip. With six or more servers playing two or more modes, the modes are tabs above the list. With one server, none of it shows.

# Staff page and help links
Turn on **Staff page** in **Site settings → Features** for a public `/staff` page (rename it under **Pages**). It lists the panel admins and the server admins and moderators who chose to be on it: each switches **Staff page** on under Privacy on My profile (off until they do). Each shows with their Steam picture and name and their highest role on any server. Someone who's no longer staff drops off by themselves.

The footer starts with the same help links on every page, in the same order: Rules (when there are rules), Report (with Player reports on), Appeal (with Ban appeals on; it opens My profile), and Staff (with the Staff page on). Discord is the footer's **Social** icon beside them. Each has a **Footer** box under **Pages**, where you can rename it too. The order stays the same, so people find them in the same place.

# Rules
**Site settings → Pages → Rules**: one rule per line, `## ` starts a section. Start a line with an icon, like `[ban] No cheats`, or click one under the box. A line starting with `! ` is a red warning under the section's rules, and a second one is a smaller line below it. Numbers you type (`1. `) are left out, as the page counts the rules itself, so you can paste the rules from MOTDManager's `rules.md`. Empty hides the page.

## Punishments for a rule
End a rule with `|` and what staff do for it, one step per offence; the last step is for every offence after it:

```
[ban] No cheats, scripts or exploits. | ban 1w, 30d, permanent
No mic spam. | warn, mute 1h, 1d
```

The actions are `ban`, `mute`, `gag`, `silence` (mute and gag), `warn` and `kick`; a step with only a length keeps the action before it. Lengths are `30m`, `2h`, `1d`, `1w` or `permanent`. Site settings won't save a rule with a mistyped punishment (`bann 1d`, `ban 1 day`), and says which rule and why. Other words after a `|` stay in the rule. The Rules page doesn't show the punishments.

Staff who act on a player in the panel pick the rule: **Act** on a player's page, the ban, mute and warn forms on **Moderation** (after the SteamID is typed), or **Ban** on **Who's on**. The panel fills the action, the length for that player's next offence for the rule and the reason, which names the rule (`Rule 4 · No cheats, scripts or exploits.`, in the site's default language), and staff can change any of it before confirming. When the step is one the server or their flags don't offer there, the panel says so and fills nothing. The panel counts only punishments given from the panel with a rule picked, by the rule's words, so moving a rule keeps its count and rewording it starts again.

This is the panel's only: GameModeManager and CS2-SimpleAdmin don't know the presets, and in-game commands take whatever staff type. On the public Bans list, a reason that names a rule (`Rule 4`, `rule #4`, or the same in any of the panel's languages) links to it on the Rules page.

# Your own pages
**Site settings → Pages → Add page** makes a page of your own, like one for your plugins, your team or donations. It has a name and an address, and it's linked in the header, the footer or neither, like the panel's pages. Up to 10, and an empty one is hidden.

```
We make plugins for Counter-Strike 2.
## [star] Our plugin | What it does in a few words
A line or two about it.
- Something it does well
[Download](https://example.gg/plugin) [Read more](https://example.gg/docs)
```

`## ` starts a card, with a line about it after a `|` and an icon in front if you like. `- ` is a point, Markdown works in the text, and a line with only links shows them as buttons. With **Accent buttons** on, as it starts, the first button in each card has the accent color. For donations, link to the site that takes them: the panel takes no payments.

# Page banners
Every page under **Site settings → Pages** can have a banner across the top: the Servers page's, one of your background pictures, or one you upload for that page (PNG, JPEG, WebP or SVG, up to 2 MB, best at 1920 × 240 pixels). The Servers page's own is under **Appearance**. **Background** makes Rules, Staff or a page of your own a panel over the site's background, like Stats and Bans, with or without a banner. Off by default.

# Privacy
The Privacy page says what the panel keeps, from your own settings. **Site settings → Pages → Privacy** adds your own text above it.

# VIP page
**Site settings → Pages → VIP** writes the public **VIP** page: a card per tier, and a link to your own payment page, on any site. `## Name | price | description` starts a tier, followed by one perk per line, with an explanation after a `|` if it needs one (`Reserved slot | Join when the server is full`). Perks get an icon from their (English) words; start the line with one, like `[heart]`, to pick it yourself (Site settings lists them). The cards have the site's pattern; a line with only an `https://` address is that tier's own payment link. List the tiers from lowest to highest and name them as your VIPCore groups (Site settings warns about a tier no server's VIPCore has): VIPs see which is theirs, and **Upgrade** or **Downgrade** on the others. For admins and moderators, who rank above VIP, the buttons say **Not available**. **Terms** is an optional line under the tiers for refunds and a link to your terms (Markdown links work). The first step under the tiers shows a signed-in player's SteamID with a copy button, for the payment's note. Under the tiers, the **Chat commands** tab lists what players can type in chat (`!vip`, and the store's with Store on). It's in the header once VIP is on in Features and the page has text or a link.

The panel takes no payments and isn't told about them. The page asks buyers to include their SteamID or send it to staff; check the payment, then add them under **Admin → VIPs**.

# Backgrounds
Some pages have a scene behind the panel, like CS2's main menu:

| Page | Background |
| --- | --- |
| A server's details | The map that server is on, or the site background with **Server pages show their map** off |
| My profile and public profiles | The player's own pick, else the site background |
| Stats, Bans, reports, sign in, setup | The site background |
| Rules, Staff and your own pages | None, or the site background with **Background** on for that page ([Page banners](#page-banners)) |
| Every other page | None |

The site background is the one set in **Appearance**: dust unless you choose a picture or video. Each person can pick another for themselves.

**Default**: dust drifts through a dark room lit in the accent color, in both themes. A map with no picture shows the site background. Name a file after a map (`de_dust2.webm`) to show it while the server is on that map. Everyone sees the backgrounds, visitors included. Keep videos short and loop-friendly: every viewer's browser downloads them through the tunnel.

## CS2's map screenshots
CS2's backgrounds, map pictures, emblems and icons don't come with the panel. `tools/GameArt` takes them from an installed CS2 (your PC, or the game server's own install) and writes it into the data folder:

- CS2's menu scenery (Ancient, Dust II, Mirage ...) as backgrounds, from each scene's full-HD map screenshot (`backgrounds/<map>.jpg`).
- Every official map's screenshot as its map picture: cropped square for the server cards (`maps/<map>.jpg`), and up to 1280×720 for the banners on server pages and profiles (`maps/<map>.wide.jpg`).
- A small copy of every map picture in the folder, yours too, for the server list and the recent and top maps (`maps/<map>.thumb.webp`, 88×60), so the home page doesn't load full pictures for its small ones. A picture without one shows in full. Made again when its picture is newer.
- The competitive rank emblems, for Ranks & missions (`ranks/<number>.png`, 0 to 18 from the lowest). Your own `.png`, `.svg` or `.webp` there works too.
- The killfeed and interface icons K4-System's missions use (`icons/<name>.png`).

```bash
dotnet run --project tools/GameArt -- "C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive" <data folder>
```

Options: `--only backgrounds,maps,thumbs,ranks,icons`, and `--replace` to overwrite. Pictures already there are kept. Run it again after a CS2 update that adds maps.

A list shows a small copy of a map's picture (`<map>.thumb.webp`). The panel makes a missing one itself the first time a list shows that map, so there's nothing to do after you upload a picture or add one to the folder. To make them all at once, no game is needed:

```bash
dotnet run --project tools/GameArt -- <data folder> --only thumbs
```

Map pictures' addresses change with the file, so browsers keep them for good and still see a new one at once.

With Docker the data folder is the `panel-data` volume. Write the art into an empty folder, then copy it into the panel's container from the Docker host (copy the folder there first if GameArt ran on another PC). The panel runs as user 1654, so the copy has to be that user's, or the panel can't open it. Nothing needs a restart:

```bash
mkdir art
dotnet run --project tools/GameArt -- "<CS2 folder>" art
tar -C art --owner=1654 --group=1654 --mode=u=rwX,go=rX -cf - . | docker cp -a - <panel container>:/data/
```

### Workshop maps
Workshop maps aren't in the game, so GameArt asks Steam for them. Give it the server's `gamemodes_server.txt` (it reads the `workshop/<ID>/<map>` entries), or a text file with one `<map> <Workshop ID>` per line:

```bash
dotnet run --project tools/GameArt -- <data folder> --workshop gamemodes_server.txt
```

Each map gets the same two pictures as an official one, from its Workshop preview. The preview is small (about 640 wide), so banners look soft. For sharp banners, create a [Steam Web API key](https://steamcommunity.com/dev/apikey) and set it before running; the banner then comes from the map's first Workshop screenshot at least 1280 wide:

```powershell
$env:STEAM_WEB_API_KEY = "<your key>"   # PowerShell; on Linux: export STEAM_WEB_API_KEY=<your key>
```

The key goes only to Steam: GameArt doesn't save or print it. Run it again after adding maps; maps that already have their pictures are skipped, and with a key, banners made from a small preview are replaced by the big screenshot. The previews belong to their authors, so credit them as the Workshop page asks. A map Steam has no preview for is listed at the end; upload its picture under **Site settings → Map pictures**.

Add the CS2 folder too (`<CS2 folder> <data folder> --workshop <file>`) to make the official and Workshop pictures in one run.

# Discord
Paste a channel's webhook address (channel settings, Integrations, Webhooks) and choose what to post:

- Servers going offline (after 2 minutes) and back online.
- New ban appeals and player reports (a report's evidence link as a button), and players' replies to them.
- Optionally, everything staff do through the panel.

Posts use your site name, accent color and logo (PNG, JPEG or WebP; Discord can't show an SVG). A map change shows the
map's picture, a mode change the picture of the map it goes to (GameModeManager 2.4.1 or newer), and a server's posts have
**Connect** and **View server** buttons. Posts go out 2 seconds apart, and wait when Discord asks the panel to slow down.
One that fails is tried again for half a minute. **Site settings → Discord** says when the last one couldn't be sent, or when
the webhook was deleted in Discord.
CS2-SimpleAdmin posts its own bans and mutes with its own webhook settings. Posts are in English, whatever language the
panel is in.

> [!NOTE]
> Pictures, the logo and the buttons need the panel's public address. The panel learns it when a panel admin opens it
> from that address (like `https://panel.example.gg`), and follows a new domain the same way. Discord fetches pictures
> itself, so a panel only ever opened from `localhost` or a private address posts without them.

> [!CAUTION]
> A webhook address is a secret: anyone with it can post to your channel.

# What the panel keeps
Everything is in the `data` folder next to the program. Keep it private (`chmod 700` on Linux) and on a local disk (SQLite can't share a database over a network folder), and back it up under **Site settings → Backup**.

| File or folder | What's in it | Kept (Retention) |
| --- | --- | --- |
| `panel.json` | Panel admins, server token hashes, Permissions, Site settings | Always |
| `panel.db` | The records below, in SQLite. While the panel runs, `panel.db-wal` and `panel.db-shm` beside it are part of it. | See below |
| `discord.json` | The Discord webhook and what to post | Always |
| `keys/` | Sign-in cookie keys. Losing them only means signing in again. | Always |
| `logs/` | The panel's own log, one file a day | 14 days |
| `backgrounds/`, `maps/`, `branding/`, `ranks/`, `icons/` | Your backgrounds, map pictures, logo, rank pictures and mission icons | Always |
| `backups/` | Scheduled backups, when no other folder is set. Never in a backup itself. | The newest 7, or as set |
| `before-update-<time>.db` | `panel.db` as it was before an update or an old backup changed it, for [going back a version](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#going-back-a-version) | The newest 2, for 30 days |
| `not-imported-<time>/` | Records an older panel wrote while `panel.db` had its own, after [going back to 1.4.1 or older](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#going-back-to-141-or-older) | 30 days |

| In `panel.db` | What's in it | Kept (Retention) |
| --- | --- | --- |
| Audit log | Every sign-in, refusal and command | 365 days |
| Player counts | Every 5 minutes per server, for the graphs | 400 days |
| Chat log | The game chat, for reports | 30 days |
| Players | Everyone seen: names, country, first and last seen, play time (also by day, server and map) | Forever, or forgotten after a set time |
| Appeals and reports | Ban appeals and player reports, with staff's comments | 365 days after they're answered |
| People's settings | Their Discord username, a hidden profile, a profile background, whether they're on the Staff page | Always |
| Rule offences | Punishments given from the panel for a rule: who, which rule, what and how long, by whom, on which server, when | As long as players |
| Loadouts | The loadouts players saved on Skins | Until they delete them |
| Staff notes, tasks, the bell, sign-ins | Notes on players, scheduled tasks, each person's notices, each device signed in | Until removed or ended; notices until a year without using the panel |

Each change to the records is one SQLite transaction and `panel.json` is saved whole, so a crash or power cut mid-save never leaves half of either. Play time is saved every 2 minutes, so a power cut loses 2 minutes of it at most. Don't copy `panel.db` while the panel runs (its newest changes may still be in `panel.db-wal`): download a backup, or stop the panel first. If `panel.json` can't be read, the panel doesn't start until it's fixed, as starting without it would drop every admin and server. A mistake made in it while the panel runs changes nothing: the panel keeps the settings it had, says which line to fix under **Site settings → Status** and in its log, and reads the file again once it's saved. Until then every backup fails, as one with that file couldn't be restored.

Panels before `panel.db` kept the records as files (`audit.jsonl`, `tickets.json`, `history/` ...). The first start reads each one into `panel.db` and deletes it; so does the start after restoring an old backup. A file it can't read isn't imported: it's kept as `<name>.corrupt-<time>.json` (in `history/` for the history), and **Site settings → Status** shows it.

Visitors see the graphs, who's on now, each server's most played this week, Stats, Bans and, while that feature is on, public profiles. These show names, and each page also has the SteamID64 behind a name, on hover or in its link. A player who hides their profile is named on Bans only, and one who hides their play time or servers isn't among a server's most played. The **Privacy** page, linked in the footer, tells players what's kept about them, using your Retention settings.

## Delete a player's data
When a player asks for their data to be removed, stop the panel, run `player forget` with their SteamID64, and start it again. In Docker:

```bash
docker compose stop panel
docker compose run --rm panel player forget 76561198000000000
docker compose up -d
```

Without Docker, stop the panel and run `gmmpanel player forget 76561198000000000`. It shows what the panel keeps about them and asks before it deletes anything (`--yes` doesn't ask). It refuses while the panel runs, as a running panel has players in memory and would write them back. A minute without the panel ends nobody's visit: play time goes on once the servers connect again.

| | What happens |
| --- | --- |
| Player history, chat, play time, hall of fame, notices, settings, Discord name, loadouts, sign-ins, staff notes on them, rule offences, their appeals | Deleted |
| Reports about them | The writer still sees how it was answered. Who it was about, the text and the comments are gone, and an open one is closed. |
| Reports they wrote | Stay for the player they're about, without who wrote them and their evidence link. Answer open ones first if you need the link. |
| What they did as staff: answers, comments, staff notes on others, punishments | Stays, without their name |
| Audit log | Stays as long as Retention says, with "deleted player" in place of their name and SteamID, and without the IP addresses of their sign-ins. What staff typed in a line, such as a ban's reason or a name they searched for, stays as it is. |

A panel admin has to be removed first (`gmmpanel admin remove`), and so do scheduled tasks they made. The audit log notes that a player's data was deleted, not whose.

Not changed: backups and other copies of `panel.db`, files kept as `.corrupt-` or in `not-imported-`, the log files (14 days), what other players wrote about them in chat, what staff typed about them in a reason or a note on someone else, posts in your Discord, and bans, ranks and skins, which belong to the servers' plugins. Restoring an older backup brings their data back. If they play again, the panel starts a new record of them. To forget everyone not seen for a while instead, set **Player history** under **Site settings → Retention**.

## Scheduled backups
**Site settings → Backup → Scheduled backups** makes the **Download backup** zip by itself, every day or on one day a week, at a time in the panel's [time zone](#time-zone). Pick what goes in with the same three ticks; the Discord webhook stays out unless you tick it.

| Setting | Default | What it does |
| --- | --- | --- |
| When | Off | Off, Every day, or Every week (then **Day** too) |
| Time | 04:00 | In the panel's time zone, shown beside it |
| Backups kept | 7 | The newest this many stay (1 to 90). Only zips it made are deleted (`gmmpanel-backup-<date>-<time>.zip`), never other files there. |
| Folder | Empty: `data/backups` | A full path to keep them somewhere else, such as a USB drive or a network share mounted on the machine. It must already be there: an unmounted share isn't made in its place, so it can't fill the panel's own disk. A folder in `data` (other than under `data/backups`) is refused, as it would go in every backup. |

Saving checks that the panel can write to the folder and refuses it otherwise. The section shows the last backup (when, the file and its size, or why it failed), the next one, and whether the folder was writable when last tried. **Back up now** makes one at once into the same folder.

- A backup due while the panel was off runs as soon as it's back, once. Changing the schedule or the time zone works the next one out again from then.
- Only one runs at a time; a second asked for meanwhile is refused. Each zip is written as `.zip.tmp` and renamed once whole, so a folder never holds half of one; a failed run deletes nothing.
- Each run is in the panel's log (see [Logging](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Logging)). The panel keeps the last 30 results on this machine: they're never in a backup, and a restore keeps the ones here.
- The zips hold every player's history. Keep the folder private, and copy it off the machine (see [Installation](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#backups-off-the-pi)).
