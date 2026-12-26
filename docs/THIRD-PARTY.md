# Third-party files in the panel

Everything in this table ships inside the panel's executable and Docker image, and each licence allows that. So do the wear
textures from Counter-Strike 2, which are Valve's and have no such licence: see [Counter-Strike 2](#counter-strike-2).

| What | Where | Licence |
| --- | --- | --- |
| htmx 2.0.11 | `wwwroot/js/htmx-2.0.11.min.js` | BSD Zero Clause (0BSD), https://github.com/bigskysoftware/htmx |
| three.js 0.185.0, with its OrbitControls, GLTFLoader, RoomEnvironment, BufferGeometryUtils and SkeletonUtils (imports changed to local paths) | `wwwroot/js/three/*` | MIT, `wwwroot/js/three/LICENSE.txt`, https://github.com/mrdoob/three.js |
| Barlow and Barlow Condensed (Jeremy Tribby), the Latin, Latin Extended and Vietnamese subsets from Google Fonts | `wwwroot/fonts/barlow-*.woff2` | SIL Open Font License 1.1, `wwwroot/fonts/OFL.txt` |
| Fira Sans and Fira Sans Extra Condensed (Mozilla, Telefonica), the Cyrillic subset from Google Fonts | `wwwroot/fonts/fira-sans-*.woff2` | SIL Open Font License 1.1, `wwwroot/fonts/OFL-FiraSans.txt` |
| Phosphor Icons 2.1.1, fill weight; the outline ones (such as `i-link`, `i-copy`) the regular weight, drawn a little bolder | `wwwroot/img/icons.svg` | MIT, Copyright (c) 2023 Phosphor Icons, https://github.com/phosphor-icons/core |
| Simple Icons 11.0.0, Steam logo (`i-steam`) | `wwwroot/img/icons.svg` | CC0 1.0, https://simpleicons.org; the Steam logo is a trademark of Valve Corporation |
| Chicken (`i-chicken`), by Delapouite, from game-icons.net; its legs and nest left out | `wwwroot/img/icons.svg` | CC BY 3.0, https://creativecommons.org/licenses/by/3.0/, https://game-icons.net/1x1/delapouite/chicken.html |
| AspNet.Security.OpenId.Steam (aspnet-contrib) | NuGet | Apache 2.0 |
| AngleSharp | NuGet | MIT |
| Microsoft.Data.Sqlite | NuGet | MIT |
| SQLitePCLRaw (Eric Sink), with SQLite's library (`e_sqlite3`) | NuGet | Apache 2.0; SQLite is public domain, https://sqlite.org |
| World map: Natural Earth 1:110m countries, as one SVG shape per country | `wwwroot/img/world.svg` | Public domain, https://www.naturalearthdata.com |
| Country flags: flag-icons 7.2.3 (Panayiotis Lipiridis), the 4:3 flags | `wwwroot/img/flags/*.svg` | MIT, `wwwroot/img/flags/LICENSE.txt`, https://github.com/lipis/flag-icons |

Player countries come from GameModeManager, which looks them up on the game server in DB-IP's free "IP to Country Lite"
database (CC BY 4.0, https://db-ip.com); the panel shows the credit "IP geolocation by DB-IP" under the map, as that
licence asks. The panel itself carries no part of that database.

## Counter-Strike 2

The panel's executable and image carry one set of files made from Counter-Strike 2: the wear inputs of the Skins page's 3D
view, in `wwwroot/skins3d/wear`. They are 89 wear masks, one for each weapon and knife model, the shared wear and grunge
textures, and `wear.json` with each weapon's scale for them, made by `tools/wearmasks.ps1` with
[Source 2 Viewer](https://s2v.app). They are Valve's, not covered by the panel's licence.

Nothing else in it is from the game. The icons carry the names CS2-SimpleAdmin's in-game menu uses (crosshair, random, trophy,
check, timer, fast, refresh, star) so sections match, but they're Phosphor's drawings, not Valve's. The logo's crosshair is
drawn from the owner's crosshair settings, not taken from the game. The tick and cross on messages (`wwwroot/img/notify_ok.png` and
`notify_err.png`) are GameModeManager's own, drawn by its `tools/draw-notify-icons.ps1`.

CS2's map screenshots, rank emblems and mission icons can be shown, but they come from the owner's own installed game: `tools/GameArt`
copies them into the panel's data folder (not into git or a release). The tool itself uses these libraries. Only SkiaSharp is
in the panel too, which makes the small copies of map pictures with it:

| What | Where | Licence |
| --- | --- | --- |
| ValveResourceFormat 20.1 (and ValvePak, ValveKeyValue), SteamDatabase | NuGet, `tools/GameArt` | MIT, https://github.com/ValveResourceFormat/ValveResourceFormat |
| SkiaSharp (Microsoft), with Google's Skia | NuGet, the panel and `tools/GameArt` | MIT, Skia BSD-3-Clause |
| Svg.Skia (Wiesław Šoltés) | NuGet, `tools/GameArt` | MIT |

The Skins page shows pictures from [cs2-WeaponPaints](https://github.com/Nereziel/cs2-WeaponPaints) and 3D models from
[CS2-WeaponPaints-Website](https://github.com/LielXD/CS2-WeaponPaints-Website). The viewer's browser loads them from GitHub; the
panel carries only a list of which exist (`Data/skins3d.json`, made by `tools/skins3d.py`). The artwork is Valve's.
Each finish's wear range (`Data/skinfloats.json`, made by `tools/skinfloats.ps1`) comes from
[ByMykel's CSGO-API](https://github.com/ByMykel/CSGO-API) (MIT).

## Phosphor Icons licence

MIT License

Copyright (c) 2023 Phosphor Icons

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
