![Copyright Nickj609](https://img.shields.io/badge/Copyright-Nickj609-red) ![GitHub License](https://img.shields.io/github/license/nickj609/GameModeManager-WebPanel) ![GitHub Release](https://img.shields.io/github/v/release/nickj609/GameModeManager-WebPanel) ![Issues](https://img.shields.io/github/issues/nickj609/GameModeManager-WebPanel) ![GitHub Downloads (all assets, all releases)](https://img.shields.io/github/downloads/nickj609/GameModeManager-WebPanel/total)

# GameModeManager Panel
A web panel for [GameModeManager](https://github.com/nickj609/GameModeManager): your Counter-Strike 2 servers, their players and your community, from any browser.

![The servers page](docs/images/dashboard.png)

## Description
Tired of joining the server just to change the map?

The GameModeManager Panel gives your community a home page and your staff the in-game admin menus in a browser:

- **Everything the in-game menus do:** change the map or mode now or next, start votes, turn settings on and off, run actions, pause, replay rounds, warmup and rotation, with the same questions and warnings as in game.
- **A home page for your community:** every server with its map, players and a Connect button, and a searchable list of all of them for big communities. Each server's player graphs, recent maps and countries, leaderboards for players and maps, a monthly hall of fame, bans, rules and each player's public profile. Under the list: the week's players and top maps, and the sections you turn on, like a banner, your game modes, a carousel, chat commands, and links to the skins, missions and store.
- **Moderation with [CS2-SimpleAdmin](https://github.com/daffyyyy/CS2-SimpleAdmin):** bans, mutes, gags and warnings, the chat log, player history and staff notes. Player reports have a reason, the reported player's chat and other reports, and a claim so two staff don't answer the same one. Lists sort, filter by server and time, and export to CSV or JSON.
- **Skins, a store, VIP and ranks, if you want them:** players pick their [WeaponPaints](https://github.com/Nereziel/cs2-WeaponPaints) skins with a 3D view and saved loadouts, and spend their [cs2-store](https://github.com/schwarper/cs2-store) credits. Staff manage [VIPCore](https://github.com/partiusfabaa/cs2-VIPCore)'s VIPs, with a public VIP page for your tiers, and [K4-System](https://github.com/karola3vax/K4-System)'s ranks and missions show on Stats, profiles and a Missions page. Each is off until you switch it on.
- **Steam sign-in and your own admin flags:** staff get exactly what their flags give them in game, on each server. Panel admins get everything.
- **No open ports and no RCON over the internet:** GameModeManager connects *out* to the panel, so it works on hosts that only give you game ports, and with a Cloudflare Tunnel your home network opens no ports either.
- **Your look:** your name, logo, colors, links and backgrounds, and each person can pick their own theme. Dark and light, desktop and phone, in 13 languages.
- **One small program:** for Windows or a Raspberry Pi, or a Docker image. No database to set up, no Node, and an audit log of everything.

## Enjoying the panel?
Please drop a ⭐ star in the repository

## Pictures
| Admin | Moderation |
| :-: | :-: |
| ![Admin overview](docs/images/manage.png) | ![Bans list](docs/images/moderate.png) |
| A server's overview: its map and mode, hostname and team names, connect address, warmup and recent events. The sidebar has maps, modes, settings, rounds, actions, rotation and MatchZy, and admins get tabs for plugins and the console. | CS2-SimpleAdmin's bans, mutes and warnings, who's on, the chat log, player history, and ban appeals and reports, sortable and exportable. |

| A player | Stats |
| :-: | :-: |
| ![Player page](docs/images/player.png) | ![Stats page](docs/images/stats.png) |
| Everything about one player for staff: their numbers, staff notes, sanctions, appeals and reports, and recent chat, with ban, mute, gag and warn in one place. | Leaderboards for everyone: most played, this week and newest players, and the maps played most. |

| Your community's home page | Game modes |
| :-: | :-: |
| ![The rest of the servers page](docs/images/home.png) | ![Game modes page](docs/images/modes.png) |
| Further down the servers page: a carousel, your game modes, chat commands and more. Each section is optional. | Every mode with a picture. Each has a page with what it is, the skills it trains, its settings and its commands. |

| A server's page | The light theme |
| :-: | :-: |
| ![Server page](docs/images/server.png) | ![The light theme](docs/images/light.png) |
| Who's on, recent maps, player graphs for the last day and week, and the players' countries. | Everyone picks dark or light for themselves. |

| Skins | Store |
| :-: | :-: |
| ![Skins page](docs/images/skins.png) | ![Store page](docs/images/store.png) |
| Skins, knives, gloves, agents, music kits and pins for every server at once, with named loadouts. | Trails, tracers, smoke and player colors, chat tags and more, for the credits players earn in game. |

| Missions | Ranks |
| :-: | :-: |
| ![Missions page](docs/images/missions.png) | ![Ranks board](docs/images/ranks.png) |
| K4-System's daily and weekly missions: each player's own, their progress and every mission there is. | K4-System's ranks and points, beside the other leaderboards. |

| VIP |
| :-: |
| ![VIP page](docs/images/perks.png) |
| Your VIP tiers, what each one gives, how to get it and the chat commands. |

![Site settings](docs/images/site-settings.png)

**Site settings** holds your look, pictures, links, features, panel admins, permissions, servers, Discord, how long records are kept, and backups.

The pictures in this README come from the panel's demo servers, so the players and numbers are made up.

## Requirements
- [GameModeManager](https://github.com/nickj609/GameModeManager) **2.4.0 or newer** on each game server, 2.7.0 for everything ([Versions](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#versions))
- A domain for its https address: [Cloudflare](https://www.cloudflare.com/)'s free plan is the easiest, but [any https setup works](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#other-ways-to-host)
- Somewhere that's always on: Windows (x64), a Raspberry Pi 4 or 5 with a 64-bit OS, or a server or Docker host
- Optional: [CS2-SimpleAdmin](https://github.com/daffyyyy/CS2-SimpleAdmin) for bans, mutes and warnings, and [MatchZy](https://github.com/shobhit-pathak/MatchZy) for match controls
- Optional, with a MySQL or MariaDB database: [WeaponPaints](https://github.com/Nereziel/cs2-WeaponPaints), [cs2-store](https://github.com/schwarper/cs2-store), [VIPCore](https://github.com/partiusfabaa/cs2-VIPCore) and [K4-System](https://github.com/karola3vax/K4-System) 8, for [Skins, Store, VIP and Ranks & missions](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#features)

# Getting Started
1. In Cloudflare, create a tunnel and give the panel an address on your domain, like `panel.example.com`.
2. Run the panel: as a task on Windows, with Docker, or as a service on Linux. Open its setup page with the code in its log.
3. Sign in through Steam, add your first server, paste the settings it gives you into `GameModeManager.json`, and restart the server.

For the full steps, see [Installation](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation). For everything else, see [Configuration](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration), [Permissions](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Permissions), [Languages](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Languages) and [Logging](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Logging).

## Credits
The panel is built with [ASP.NET Core](https://dotnet.microsoft.com/apps/aspnet) and [htmx](https://htmx.org), with the [Barlow](https://github.com/jpt/barlow) fonts ([Fira Sans](https://github.com/mozilla/Fira) for Cyrillic), [Phosphor Icons](https://phosphoricons.com), [flag-icons](https://github.com/lipis/flag-icons) and a [Natural Earth](https://www.naturalearthdata.com) world map. Player countries come from [DB-IP](https://db-ip.com)'s free country database, looked up by GameModeManager on the game server. The full list and licences are in [THIRD-PARTY.md](docs/THIRD-PARTY.md).

One thing from Counter-Strike 2 ships with the panel: the wear textures behind the Skins page's 3D view, which are Valve's. CS2's backgrounds, map pictures and rank emblems don't. They come from your own installed game, through `tools/GameArt`, which can also fetch your Workshop maps' pictures from Steam.

## Building
```bash
dotnet build GmmPanel.slnx -c Release
dotnet publish src/GmmPanel/GmmPanel.csproj -c Release -r linux-arm64 --self-contained -p:PublishSingleFile=true
```

`bash tools/demo.sh` runs six stand-in game servers against a local panel. See [Contributing](CONTRIBUTING.md) and, for how GameModeManager and the panel talk, the [Agent Protocol](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Agent-Protocol).

# Need Help?
If you have a question, check out our [FAQ](https://github.com/nickj609/GameModeManager-WebPanel/wiki/FAQ-(Frequently-Asked-Questions)) and if you still need help, [create a new issue](https://github.com/nickj609/GameModeManager-WebPanel/issues/new/choose).
