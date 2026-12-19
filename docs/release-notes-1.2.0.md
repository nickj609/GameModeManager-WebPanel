Big communities, a reworked report queue, sortable and exportable lists, and a lot of polish.

## New
- **All servers** (`/servers`): every server with its mode, map picture, players and Connect, with search, a mode filter, sorting and pages. With more than 10 servers, the home page's tabs show the 8 busiest plus the one you're on, and an **All servers** tab at the end.
- **Reports:** players pick a reason, and the panel notes whether the reported player was on. Staff see the player's chat from before the report and their other reports, can claim a report ("Looking at it") so two people don't answer it, kick from the server, and close the player's other open reports in one go. Open reports on the same player are grouped.
- **Moderate:** the panel's own lists (Reports, Appeals, Who's on, Player history) sort from their headers; Chat log, Player history and Reports pick a server; the chat log picks a time range. Lists export to CSV or JSON (up to 2,000 rows, in the audit log). The panel's lists keep working while the server is offline.
- **Stats:** a Maps board with pictures: time played, times played, peak players and when last played.
- **Audit log:** every column sorts, each row says Success or Failure, times are relative.
- **Notifications:** Clear all.
- **Console:** a new console card with 24-hour times, Copy and Clear; white in light mode.
- **Copy buttons** for SteamIDs and server addresses; a skip-to-content link; a warning before leaving Site settings with unsaved changes.
- **Settings that turn on sv_cheats** are marked with a warning triangle, and settings the server can't read say "Now: mixed" or "Now: can't tell".
- **Discord:** a mode change shows the picture of the map it goes to (GameModeManager 2.4.1). Posts go out 2 seconds apart and wait when Discord rate-limits.

## Security
- Staff see reports, the chat log, who's on and player history only for servers they have flags on.
- HSTS header, and a size limit on backup restores.

## Fixes
- A server that reconnects (Cloudflare closes idle links every ~100 minutes) takes over its old link at once instead of being refused for about 2 minutes, and "Online for" keeps counting through a quick reconnect.
- Browsers no longer offer to translate panel pages.
- No flash of the default backdrop before the background picture loads; Auto backgrounds keep the last map picture you saw.
- Toasts clear after about 6 seconds even with reduced motion on; the bell list on phones opens at the toasts' height.
- New token keeps the server's display name; the settings block includes `"Countries": true`.
- The footer no longer shows the build hash, and the © line sits level with the logo.
- Faster chat log on servers with long histories.

## Look
- Big screens: the page grows up to 1,600px, with the header and footer lined up to it.
- Tables: fixed column widths, plain status text with a dot, placeholder rows while loading, empty states that say what's missing, a pager only when there's more than one page.
- On/off switches reworked; red danger buttons; Sign out in red; relative dates ("yesterday", "8 days ago").
- The home page card shows who's on; graphs, recent maps and countries are on each server's page.
- The SteamID on a player's page sits under their name, with a copy button.

Needs GameModeManager 2.4.0 or newer; 2.4.1 for mode pictures in Discord posts and the new rotation wording.
