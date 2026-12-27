# Contributing to the GameModeManager Panel

Thanks for helping. By taking part you agree to the [Code of Conduct](CODE_OF_CONDUCT.md). Security problems go in a private report, not an issue: see [SECURITY.md](SECURITY.md).

## Issues
Search the [issues](https://github.com/nickj609/GameModeManager-WebPanel/issues) first, then open one from a template. For a bug, give the panel's and GameModeManager's versions, the steps, and the `erro` lines from that day's log ([Logging](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Logging)), without tokens or IP addresses.

## Build and test
You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and bash for `tools/demo.sh` (Git Bash on Windows). No Node, and no database to set up.

```bash
dotnet build GmmPanel.slnx -c Release          # the panel, its tests and the tools, with no warnings
dotnet test tests/GmmPanel.Tests -c Release    # the unit tests
dotnet run --project tools/LangTool -- check   # every language has every string: 0 problems
.github/scripts/check-docs.ps1                 # in PowerShell: the docs' links, pictures and tables work
```

Pull requests run these four and the browser tests, and build the Docker image, start it and scan it with Trivy ([checks.yml](.github/workflows/checks.yml)); any warning fails the build there. GitHub's own CodeQL setup scans the code too (Settings > Code security), and Dependabot opens a pull request each week for newer actions, packages and base images.

### Browser tests
`tests/GmmPanel.BrowserTests` opens the panel in Chromium with [Playwright](https://playwright.dev/dotnet/): Home, Manage, Moderate, Missions, Leaderboards, a public profile, a server's page, Bans, VIP, Store, Report and Site settings load with no console errors, a Manage button posts through htmx, and Manage in Polish and Russian has no label wider than its box. The layout tests check the header fits in German and Russian at 1366 and 1440 px wide with its gaps on the 4px grid, and a server page's cards are 16px apart. The page weight tests hold a first visit to Home, a server page and a profile to a budget of KB and requests (each run prints what they weigh). The accessibility tests run [axe](https://github.com/dequelabs/axe-core-nuget) (WCAG 2.2 A and AA) on every main page, signed out, as a player and as the owner, in both themes on a laptop and a phone: a serious or critical violation fails, the rest is printed. They start their own panel (Development, a free local port, a temporary data folder) with two FakeAgents and use the Development sign-in. Install Chromium once after a build, then run them:

```bash
pwsh tests/GmmPanel.BrowserTests/bin/Release/net10.0/playwright.ps1 install --only-shell chromium   # Linux: add --with-deps
dotnet test tests/GmmPanel.BrowserTests -c Release
```

A failure leaves a screenshot and the panel's log in `tests/GmmPanel.BrowserTests/bin/Release/net10.0/browser-results`, and axe writes `axe/<page>.txt` there on every run; on a pull request they're the run's `browser-results` artifact.

## Try it in the browser
```bash
dotnet run --project src/GmmPanel -- admin add 76561198000000000 admin Dev   # once: you, as a panel admin in the dev data
Panel__DevSignInAs=76561198000000000 dotnet run --project src/GmmPanel       # Development, on http://localhost:5085
bash tools/demo.sh                                                           # in another terminal: six stand-in servers
```

In PowerShell, set the variable first: `$env:Panel__DevSignInAs = '76561198000000000'`. It adds a button to the sign-in page that skips Steam, only in Development and only from the same machine. The dev data (`panel.json`, `panel.db`, logs) is in `src/GmmPanel/bin/Debug/net10.0/data`.

`tools/demo.sh` keeps `tools/FakeAgent` connected as six servers with players, chat and plugin data, until Ctrl+C. `OFFLINE=Retakes` leaves one off, `EMPTY=1` empties them, `OLDER="Surf=2.5.0"` makes one an older GameModeManager (FakeAgent's `--gmm`), and `PANEL_URL` points them at another address. To see the panel as someone else, type another SteamID on the sign-in page: 76561198000000001 is a moderator, `...002` an admin, `...003` a player with a ban, `...004` a VIP and `...005` a moderator on Production only.

Changes to GameModeManager's agent need a real game server too.

## Code
* **Pages are Razor Pages with htmx.** No Node, no build step for the browser side; scripts go in `wwwroot/js/panel.js`, and in `staff.js` when only staff pages use them.
* **Comment freely in CSS and JavaScript.** A Release build leaves the comments and the indentation out of what it serves (`src/GmmPanel/Build/StripAssets.cs`). It leaves a file as it is when it can't tell a division from a regular expression, and a test fails then: put the expression in a variable.
* **The Content Security Policy is strict:** no inline `<script>`, `<style>` or `style=` attributes. Colors are CSS variables in `wwwroot/css/site.css`.
* **Every word people see is translated.** Add new strings to all 13 `lang/*.json` files with LangTool: `missing` lists them, `add rows.json` adds them.
* **Keep labels short and plain**, and match the wording of GameModeManager's in-game menus.
* **A protocol change touches both sides:** the panel, GameModeManager's agent, `docs/samples/status.json` and [the agent protocol](docs/wiki/Agent-Protocol.md).
* **Using something only a newer GameModeManager sends** needs a row in `src/GmmPanel/Agents/AgentVersion.cs`, with its feature: it's the version the Servers banner asks for, the line under that feature in Site settings, and the release notes' "Works with". Leave it out of older agents in `tools/FakeAgent/OlderAgent.cs` too; the tests check they agree.
* **Tests** (xUnit) go in `tests/GmmPanel.Tests`: add one with a bug fix when the code runs without a game server. A check that needs a browser goes in `tests/GmmPanel.BrowserTests`.
* **Spacing** follows [.editorconfig](.editorconfig).

## Pull requests
Branch from `main` (`feature/...` or `fix/...`) and open the pull request against `main` with the template: what changed (Features, Bug Fixes, Misc) and what you checked. `main` only takes pull requests, once their checks pass. When what people see or do changes, update [the wiki pages](docs/wiki) in the same pull request: they're published with the next release. When updating to it needs something done (a newer GameModeManager first, a setting to change), say so under Upgrade notes.

## Releases
Versions follow [semantic versioning](https://semver.org): a patch only fixes, a minor adds features, and a major may need something done when updating. Release ([release.yml](.github/workflows/release.yml)) is run by hand from `main` with the version, which has to be higher than the last release's and not taken. It publishes nothing unless the tests pass and the image starts, and moves the image's `:1` and `:latest` last. If it fails halfway, choose **Re-run failed jobs**. Its notes come from the merged pull requests' sections, or from `docs/release-notes-<version>.md` for a big release (start from [the template](docs/release-notes-template.md)), with "Works with" from `AgentVersion.cs`. A new version also gets a row in the table under [Versions](docs/wiki/Installation.md#versions).

GameModeManager goes first: release the version `AgentVersion.cs` asks for before the panel that asks for it, or the panel tells people to update to something they can't download.

When a new .NET 10 runtime is out, [dotnet-patch-watch.yml](.github/workflows/dotnet-patch-watch.yml) runs Release on the last release's tag: the next patch is that release on the newer .NET, and what waits on `main` isn't in it. To do that by hand, for a fix in the Docker image's base, run Release with the last release's tag under **Use workflow from** and no version.

## Security reviews
A change to sign-in, sessions, permissions, the agent's connection, uploads or anything that stores what players send is checked against [OWASP ASVS 5.0](https://owasp.org/www-project-application-security-verification-standard/) level 2, the chapters that apply to it (V6 Authentication, V7 Session Management, V8 Authorization, V5 File Handling, V1 Encoding and Sanitization ...). Say in the pull request which you went through. Vulnerabilities go in a private report: see [SECURITY.md](SECURITY.md).
