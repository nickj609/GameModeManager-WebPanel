> [!NOTE]
> Nothing on your home network or the game host opens a port. `cloudflared`, next to the panel, connects out to Cloudflare, and GameModeManager connects out to Cloudflare too. The web console is off by default: turning it on needs RCON (see step 4).

# Requirements
- [GameModeManager](https://github.com/nickj609/GameModeManager) **2.4.0 or newer** on each game server, 2.7.0 for everything (see [Versions](#versions)).
- A domain for the panel's https address. These steps use [Cloudflare](https://www.cloudflare.com/) (the free plan is enough), but any https setup works: see [Other ways to host](#other-ways-to-host).
- A computer that's always on: a Windows PC (x64), or a Raspberry Pi 4 or 5 with a 64-bit OS (with or without Docker). Or a server or Docker host on the internet.

The panel is one self-contained program: no .NET to install, no database and no Node.

# 1. Cloudflare: a tunnel and an address
A **tunnel** lets people reach the panel on your computer without opening any ports: `cloudflared`, a small Cloudflare program next to the panel, connects out to Cloudflare, and Cloudflare passes visitors down that connection. The panel needs one address on your domain, for example `panel.example.com`. People open it in their browser, and your game servers connect to `/agent` on the same address.

In the Cloudflare dashboard, under **Zero Trust**:

1. **Networks > Tunnels > Create a tunnel** (cloudflared) and give it a name. Keep the tunnel token for step 2.
2. Add a **public hostname** to it: your address (for example `panel` on `example.com`), with the service:

   | Panel runs on | Service |
   | --- | --- |
   | Windows, or a Pi without Docker | `http://127.0.0.1:5080` |
   | Docker | `http://panel:8080` |

3. Optional, recommended while you try it: an **Access > Applications > Add > Self-hosted** application for the address, with an **Allow** policy for your email (one-time PIN). Steam sign-in still applies behind it. If you do this, game servers need the service token below to get through.

That's all the panel needs: each game server proves who it is with its own token (step 3).

<details>
<summary>Optional: a separate, locked address for game servers</summary>

For an extra lock, give game servers their own address that only they can reach. Cloudflare then turns away anything without your service token before it gets to your computer.

1. Add a second public hostname to the same tunnel, for example `agent` on `example.com`, with the same service as above.
2. **Access > Service auth > Service tokens > Create**. Keep the Client ID and Secret; Cloudflare shows the secret once.
3. **Access > Applications > Add > Self-hosted** for the new address, with one policy: action **Service Auth**, include **Service Token** = the token you just made. Browsers can't reach this address at all.
4. In step 4 below, use `wss://agent.example.com/agent` as the `Url`, and put the service token's Client ID and Secret in `panel-secrets.json`.
</details>

# 2. Run the panel
<details>
<summary>Windows</summary>

Unzip `gmmpanel-<version>-win-x64.zip` to a folder outside OneDrive or Dropbox (for example `C:\GmmPanel`), then run:

```bat
gmmpanel
```

Run cloudflared as a service with the tunnel token: `cloudflared service install <token>`.
</details>

<details>
<summary>Raspberry Pi with Docker (recommended for 24/7)</summary>

Copy `deploy/docker-compose.yml` and `deploy/.env.example` (as `.env`, with your tunnel token and hostnames) to a folder, then:

```bash
docker compose up -d
docker compose logs panel   # the setup code
```

The compose file caps the panel at 1 GB of memory with a 512 MB `/tmp` (backups and restores pass through it), and cloudflared at 256 MB. With a backup of pictures and videos bigger than 512 MB, raise `PANEL_TMP_SIZE` and `PANEL_MEMORY` in `.env` together (for example `1g` and `2g`). If Docker warns that the kernel has no memory limit support, the caps are skipped; on Raspberry Pi OS add `cgroup_enable=memory` to `/boot/firmware/cmdline.txt` and reboot.

cloudflared runs `latest` until you pin it. Once the tunnel works, set `CLOUDFLARED_VERSION` in `.env` to the version `docker compose exec cloudflared cloudflared --version` shows, and raise it when you update: Cloudflare supports each release for a year.
</details>

<details>
<summary>Raspberry Pi without Docker</summary>

Unzip `gmmpanel-<version>-linux-arm64.zip` and install `deploy/gmmpanel.service` as a systemd unit. Run cloudflared as a service with the tunnel token.
</details>

The panel prints a **setup code**. Open `https://panel.<your domain>/setup` and follow the wizard: the code, your name, Steam sign-in (you become the first panel admin), your first server's token and the settings to paste, and optionally your site's name, logo, colour and background.

> [!TIP]
> Outside Development the panel only answers through the tunnel's https address: `http://127.0.0.1:5080` returns "400 Bad Request" on purpose (only `/healthz` answers there: "ok", or 503 when the database or the `data` folder fails, with the reason in the log).

# 3. Add each game server
Add a server under **Site settings → Servers**, or from the command line:

```bash
gmmpanel token new Production
```

It shows the server's token once. The panel keeps only its hash; make a new one to replace a lost or leaked token.

# 4. Turn it on in GameModeManager
In `addons/counterstrikesharp/configs/plugins/GameModeManager/GameModeManager.json`:

```json
"Panel": {
  "Enabled": true,
  "Url": "wss://panel.<your domain>/agent",
  "ServerName": "Production",
  "SecretsFile": "panel-secrets.json",
  "Console": false,
  "PublicAddress": "",
  "PluginData": true,
  "Countries": true
}
```

Next to it, `panel-secrets.json`:

```json
{
  "Token": "<the server's token>"
}
```

With Cloudflare Access in front of the address (step 1), add the service token too: `"AccessClientId"` and `"AccessClientSecret"`.

> [!CAUTION]
> **Never put `panel-secrets.json` in git.** Upload it once per server through your host's file manager.

The web console (Overview's **Console** tab) stays off. To turn it on, set `"Console": true`, a strong `rcon_password`, and start the server with `-usercon`. That makes CS2 accept RCON on the game port over TCP from anywhere, so block TCP on that port from the internet if your host lets you: the console only connects from the server itself.

Change map or restart the server: the panel shows it **Online** within a minute. What each `Panel` setting does is in GameModeManager's [Configuration](https://github.com/nickj609/GameModeManager/wiki/Configuration#panel-settings).

# Other Ways to Host
Cloudflare Tunnel is the easiest way to run the panel at home, but it isn't required. The panel runs anywhere that gives it:

1. **An https address**, with WebSockets passed through: game servers connect to `wss://<address>/agent`.
2. **A folder or volume that stays** for its `data` (settings, sign-in keys, records). In Docker that's `/data`.
3. **A proxy it trusts.** Whatever handles https in front of the panel has to tell it the visit was https (the usual `X-Forwarded-Proto` header). The panel trusts a proxy on the same machine; for any other, add its address or range to `Panel:TrustedProxies` (in Docker, `Panel__TrustedProxies__0=10.0.0.0/8`). Without this, the panel answers "400 Bad Request" on purpose, so sign-in cookies never travel unencrypted.
4. **Its own host name.** Set `AllowedHosts` in `appsettings.json` (or as an environment variable) to the addresses people and game servers use, separated by semicolons: `panel.example.com;agent.example.com`. The panel then refuses any other name, so nobody can send Steam sign-ins through theirs. The Docker Compose setup above does this already.

<details>
<summary>A server with Caddy</summary>

On any Linux server with your domain pointing at it, [Caddy](https://caddyserver.com) gets the https certificate by itself. Run the panel (the `linux-x64` or `linux-arm64` zip, or Docker on port 8080), then in the `Caddyfile`:

```
panel.example.com {
    reverse_proxy 127.0.0.1:5080
}
```

Caddy passes WebSockets through and sends `X-Forwarded-Proto` on its own, and a proxy on the same machine is trusted already. With nginx, add the `Upgrade` and `Connection` headers for WebSockets and `proxy_set_header X-Forwarded-Proto $scheme;`.
</details>

<details>
<summary>A Docker host (Railway, Fly.io, Render ...)</summary>

Use the image `ghcr.io/nickj609/gmm-webpanel`, with:

- Port **8080**, served over https by the host, with WebSockets on (most have them on already).
- A persistent volume mounted at **`/data`**.
- `Panel__TrustedProxies__0` set to the host's proxy range (their docs list it).

The setup code is in the container's log.
</details>

# Security Contact
Set `Panel:SecurityContact` in `appsettings.json` (or `Panel__SecurityContact` as an environment variable) to a `mailto:` or `https:` address, and the panel answers `/.well-known/security.txt` with it, so whoever finds a problem knows where to report it. Left empty, that address isn't served.

# Admins
Panel admins (everything, including Site settings and the audit log) are added under **Site settings → Panel admins**, or from the command line:

```bash
gmmpanel admin add 76561198000000000 admin Alex
gmmpanel admin remove 76561198000000000
gmmpanel admin list
```

Everyone else signs in with Steam and gets what their admin flags give them on each server. See [Permissions](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Permissions).

Your SteamID64 is the 17-digit number in your Steam profile's address, or at [steamid.io](https://steamid.io).

# Updating
- **Docker:** `docker compose pull && docker compose up -d`.
- **Single file:** download the new zip and replace `gmmpanel` / `gmmpanel.exe`. The `data` folder stays.

Download a backup under **Site settings → Backup** before updating. Updating from a panel that kept its records as files (`tickets.json`, `audit.jsonl`, `history/` ...) needs nothing else: the first start moves them into `data/panel.db` and deletes the files. Backups from before `panel.db` still restore.

New releases come out automatically when .NET ships a security fix.

## Going back a version
An older panel doesn't start on a `panel.db` that a newer one has changed. Before an update changes it, the panel keeps a copy beside it, `before-update-<time>.db` (the newest 2, for 30 days). Everything recorded since the update is lost when you go back to it, so download a backup first.

1. Stop the panel (`docker compose stop panel`).
2. In the `data` folder (in Docker `/var/lib/docker/volumes/gmm-panel_panel-data/_data`), rename `panel.db` to `panel-new.db`, delete `panel.db-wal` and `panel.db-shm` if they're there, and rename the newest `before-update-<time>.db` to `panel.db`.
3. Put the older version back. In Docker, set its number in `docker-compose.yml` (`image: ghcr.io/nickj609/gmm-webpanel:1.4.1`) and run `docker compose up -d`. Without Docker, replace `gmmpanel` / `gmmpanel.exe` with the one from that release and start it.

No `before-update` copy from the day you updated means that update changed nothing in `panel.db`: skip step 2.

To update again later, set the image back to `:1`. The panel updates the older `panel.db` as before.

## When panel.db is damaged
The panel doesn't start, and its log says `database disk image is malformed` or `file is not a database`. That's a failing disk or SD card more often than not, so check it too.

1. Stop the panel, and rename `panel.db` to `panel-damaged.db`. Delete `panel.db-wal` and `panel.db-shm` if they're there.
2. Start the panel. Panel admins, servers and Site settings are in `panel.json`, so they're all there, with empty records.
3. Restore your newest backup under **Site settings → Backup** and restart the panel.

Without a backup, SQLite can often save most of it. With the panel stopped, run `sqlite3 panel-damaged.db .recover | sqlite3 panel.db` (from the `sqlite3` package), and start the panel. In Docker, first give the new file to the container's user: `sudo chown 1654:1654 panel.db`.

# Versions
Releases follow [semantic versioning](https://semver.org): a patch (1.4.1) only fixes, a minor (1.5.0) adds features, and a major (2.0.0) may need you to do something when updating. Each release's notes say which GameModeManager it needs, and start with **Upgrade notes** when there's something to do.

Every panel connects to GameModeManager 2.4.0 or newer. On an older one than its release needs, the parts that need more are missing there, and **Site settings → Servers** and **Features** name the servers to update.

| Panel | GameModeManager for everything |
| --- | --- |
| Newer than 1.4.1 | 2.7.0 |
| 1.4.0 – 1.4.1 | 2.6.0 |
| 1.3.0 – 1.3.1 | 2.5.0 |
| 1.2.0 | 2.4.1 |
| 1.0.0 – 1.1.1 | 2.4.0 |

# Backups off the Pi
An SD card can fail without warning, and the backups on it go with it. Copy the data somewhere else every night, and try a restore now and then.

**Scheduled backups.** The panel can make its own zips every day or week (**Site settings → Backup → Scheduled backups**, see [Configuration](https://github.com/nickj609/GameModeManager-WebPanel/wiki/Configuration#scheduled-backups)). In Docker they go to `/data/backups` in the container, which is `/var/lib/docker/volumes/gmm-panel_panel-data/_data/backups` on the Pi: still on the SD card. To keep them on a USB drive or a mounted share instead, give the panel that folder, writable by the container's user (UID 1654), and set **Folder** to `/backups`:

```yaml
services:
  panel:
    volumes:
      - panel-data:/data
      - /mnt/usb/gmmpanel:/backups   # sudo mkdir -p /mnt/usb/gmmpanel && sudo chown 1654:1654 /mnt/usb/gmmpanel
```

Then `docker compose up -d`. If the drive isn't mounted when Docker starts, Docker makes an empty folder in its place that the panel can't write to, so **Site settings → Backup** shows **Not writable** and no backup fills the SD card. Without a drive or share, the nightly copy below takes the data off the Pi.

**Every night.** Install the tools once: `sudo apt install sqlite3 rclone`, then `sudo rclone config` for where the copies go (Google Drive, OneDrive, Backblaze B2, or SFTP to another computer), named `panel-backup`. Save this as `/usr/local/bin/gmmpanel-backup` and make it executable (`sudo chmod 700`):

```bash
#!/bin/sh
# A safe copy of the panel's data, then off the Pi. Docker's data volume; for the single file: /opt/gmmpanel/data
set -e
DATA=/var/lib/docker/volumes/gmm-panel_panel-data/_data
COPY=/root/gmmpanel-backup
mkdir -p "$COPY"
sqlite3 "$DATA/panel.db" ".backup '$COPY/panel.db'"   # Whole even while the panel writes
cp "$DATA/panel.json" "$COPY/"
for folder in backgrounds maps branding ranks; do
  if [ -d "$DATA/$folder" ]; then cp -r "$DATA/$folder" "$COPY/"; fi
done
rclone sync "$COPY" "panel-backup:gmmpanel/$(date +%a)"   # One copy per weekday: a week to go back
```

Then `sudo crontab -e` and add `30 4 * * * /usr/local/bin/gmmpanel-backup`. It leaves out `discord.json` (the webhook is a secret: set it again after a restore), `keys/` (everyone signs in again) and `logs/`. Keep the copies private: they hold every player's history.

**A restore drill, every few months.** On another computer, unzip the panel, put one night's copy in its `data` folder, and check it starts and has your data:

```bash
sqlite3 data/panel.db "PRAGMA integrity_check"      # ok
./gmmpanel server list                              # your servers
ASPNETCORE_ENVIRONMENT=Development ./gmmpanel       # http://127.0.0.1:5080: the server list, Stats and the history
```

Then delete that copy. To move the panel for good, restore a **Site settings → Backup** download instead (see the [FAQ](https://github.com/nickj609/GameModeManager-WebPanel/wiki/FAQ-(Frequently-Asked-Questions))).

# Trying it without a game server
From the source code, `tools/FakeAgent` stands in for a game server. With the panel started by `dotnet run --project src/GmmPanel` (Development, port 5085):

```bash
dotnet run --project tools/FakeAgent -- ws://127.0.0.1:5085/agent <token> Production
```

Add `--gmm 2.5.0` to play an older GameModeManager, or `--allow maps,settings` for a server whose `Panel.Allow` leaves out the rest. `bash tools/demo.sh` starts six of them with sample data. In Development (`ASPNETCORE_ENVIRONMENT=Development` and `Panel__DevSignInAs=<SteamID64 in the admin list>`) the sign-in page also has a button that skips Steam. It only works from the same machine at `localhost` or `127.0.0.1`, and signs in as that SteamID or one of the demo accounts (`76561198000000000` to `76561198000000005`), no other. See [Contributing](https://github.com/nickj609/GameModeManager-WebPanel/blob/main/CONTRIBUTING.md).

> [!WARNING]
> Never run Development behind the tunnel.
