## Upgrade notes
- Update GameModeManager to 2.7.0 on each server first. Older ones still connect, but appeals then go to every server's staff.
- **Download a backup before updating**, under **Site settings → Backup**. The first start moves the panel's records into one database, `data/panel.db`, and 1.4.1 or older can't read it. See [Going back to 1.4.1 or older](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Installation#going-back-to-141-or-older).

## Features
- **Servers page:** an optional wide banner, a carousel (player of the week, leaderboard, missions), your game modes, chat commands, top and new players, and a layout of its own for a single server.
- **Game modes:** a page for each mode with what it is, the skills it trains, its settings and its commands.
- **Your own pages**, a banner or a panel background for any page, links in page descriptions, and a Footer switch for each page.
- **Staff:** an inbox for appeals and reports with claims, appeals sent to the staff of the server that banned, notes per server, punishment presets on rules, and an audit log that says what changed in words.
- **Store and Skins:** a picture for every store item, agents in the Store, bigger skin cards and clearer loadouts.
- **Stats:** K/D and HS% boards, podiums, and a hall of fame that shows the current month.
- **Player pages:** a Banned tag that opens the ban, and play time by day and map.
- **Site settings:** scheduled backups, a time zone, search engine listing, server locations and tags, and a rank badge.
- **`gmmpanel player forget`** deletes one player's data.
- Every page redesigned for phones, keyboards and screen readers, with the light theme brought level with the dark one.

## Bug Fixes
- **Security:** a fresh Steam sign-in for the console, backups, plugins and admin lists. A sign-in ends after 30 days. Staff read only about their own servers' players.
- Pages open quickly when a game server or its database hangs, and say when no server answers.
- Play time survives power cuts and dropped connections, and hours a server stood empty no longer count for maps and modes.
- Forms keep what was typed when a save is refused, and send only once.
- A failed Discord post is tried again, and Site settings says when one couldn't be sent.
- Text left in English is translated, with each language's own plurals, dates and numbers.

## Misc
- Pages are lighter, and a page's lists reload only when something changed.
- `/healthz` checks the database and the data folder.
