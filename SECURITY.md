# Security Policy
GameModeManager Panel security policy guidelines.

## Supported Versions
We take the security of our users very seriously. Security updates will only be provided for:

- The latest release **(Current Version)**

> [!IMPORTANT]
> New releases come out automatically when .NET ships a security fix, so keep the panel up to date. Older versions are not supported and may contain unaddressed vulnerabilities.

## Reporting a Vulnerability
We encourage responsible disclosure of security vulnerabilities. If you believe you have found a vulnerability in the GameModeManager Panel, please [submit a vulnerability report!](https://github.com/nickj609/GameModeManager-WebPanel/security/advisories/new)
> [!NOTE]
> - We will acknowledge your report within 72 hours.
> - We do not offer rewards for vulnerability reports or fixes.
> - Once a fix is available, we will publicly announce the vulnerability and the corresponding patch version.

Please don't open a public issue for a vulnerability.

We appreciate your help in keeping the GameModeManager Panel secure!

## How the panel is built to be safe
- **No open ports with a Cloudflare Tunnel.** The panel and GameModeManager both connect *out* to Cloudflare. Nothing on your home network or the game host listens to the internet for the panel. With Caddy or nginx in front instead, that server has ports 80 and 443 open. The game host opens none either way.
- **The web console is off by default.** It runs commands through the server's own RCON, and starting CS2 with `-usercon` makes it accept RCON on the game port over TCP, from anywhere. If you turn it on (`Panel.Console`), block TCP on the game port from the internet where your host allows (the console only connects from the server itself), and use a long, random `rcon_password`.
- **Steam sign-in.** No passwords are stored. Panel admins are listed in `panel.json`; everyone else gets only what their admin flags allow on each server, which the panel asks that server for.
- **The panel is trusted.** A game server checks that a command is valid, not who sent it, so anyone who takes over the panel controls every server connected to it. Keep it updated, keep panel admins few, and turn on `Panel.Console` only on servers that need the web console.
- **A fresh sign-in for the riskiest parts.** The web console (its tab and Tasks), loading and unloading plugins, changing a server's admins and groups, backups, downloading the audit log, Setup and saving Site settings need a Steam sign-in from the last hour, so a stolen or forgotten session can't use them. Only panel admins can schedule a console command, and each run checks they still are.
- **Sign-ins end.** After 12 hours unused, and after 30 days however much they're used. **My profile → Sign-ins** lists yours, and signs out the others.
- **Staff stay below their own rank.** Only panel admins give `@css/root` or `@css/rcon` (named or through a group). Staff can't give an immunity above their own, or kick, ban, change or remove an admin with a higher one.
- **The console keeps the passwords out** of a line (`rcon_password`, `sv_password`, `tv_password`, `tv_relaypassword`, `rcon`). That's a guard against slips, not a wall: anyone with the console can still change the server in other ways, so give `@css/rcon` only to people you'd trust with the server's files.
- **Signed-in pages and exports aren't cached** (`Cache-Control: no-store, private`), so a shared computer or a proxy doesn't keep them. The backgrounds (`/media`) are public on purpose: put nothing private there.
- **Connect only servers whose admins you trust.** A ban counts on every server that shares CS2-SimpleAdmin's database, so their staff can lift each other's bans. Appeals go to staff of the server that issued the ban, and staff notes to staff of the server they were written on; older ones, and appeals about bans from servers not on the panel, go to all staff. A server's token can also add players and chat to the shared player history. Run a separate panel for servers whose admins you don't trust.
- **Each game server has its own token**, stored only as a hash. For an extra lock, game servers can get their own address behind a Cloudflare Access service token that browsers can't pass.
- **A strict Content Security Policy** (no inline scripts or styles) and anti-forgery checks on every form but the language picker.
- **An audit log** of every staff sign-in, refusal and command.
- **Players' IPs stay on the game server.** Countries and linked accounts are worked out there by GameModeManager, which never sends an IP. The web console is the exception: the game's `status` command prints them, so whoever has the console can read them. For staff sign-ins the audit log keeps the address they came from.

### Additional Information
> [!CAUTION]
> Keep the panel's `data` folder private (`chmod 700` on Linux) and never put `panel-secrets.json` in git. Anyone with a server's token (and the Cloudflare service token, if you use one) can pose as that server. If one leaks, make a new token in **Site settings → Servers** (that also closes the old token's connection) and a new service token in Cloudflare.

Never run the panel in Development mode behind the tunnel: its sign-in button skips Steam. It only answers requests from the same machine addressed to `localhost` or `127.0.0.1`, and only signs in as `Panel:DevSignInAs` or a demo account.
