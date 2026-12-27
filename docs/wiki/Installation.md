> [!NOTE]
> Nothing on your home network or the game host opens a port. `cloudflared`, next to the panel, connects out to Cloudflare, and GameModeManager connects out to Cloudflare too. The web console is off by default: turning it on needs RCON (see step 4).

# Requirements
- [GameModeManager](https://github.com/nickj609/GameModeManager) **2.4.0 or newer** on each game server, 2.7.0 for everything (see [Versions](#versions)).
- A domain for the panel's https address. These steps use [Cloudflare](https://www.cloudflare.com/) (the free plan is enough), but any https setup works: see [Other ways to host](#other-ways-to-host).
- A computer that's always on: a Windows PC (x64), or a Raspberry Pi 4 or 5 with a 64-bit OS (with or without Docker). Or a server or Docker host on the internet.

The panel is one self-contained program: no .NET to install, no database to set up and no Node.

# 1. Cloudflare: a tunnel and an address
A **tunnel** lets people reach the panel on your computer without opening any ports: `cloudflared`, a small Cloudflare program next to the panel, connects out to Cloudflare, and Cloudflare passes visitors down that connection. The panel needs one address on your domain, for example `panel.example.com`. People open it in their browser, and your game servers connect to `/agent` on the same address.

In the Cloudflare dashboard:

1. **Networking > Tunnels > Create a tunnel**, and give it a name. It shows an install command with the tunnel's token in it (the long text that starts with `eyJ`). Keep the token for step 2.
2. On the tunnel's **Routes**, **Add route > Published application** (a **public hostname** in older dashboards): your address (for example `panel` on `example.com`), with the service URL:

   | Panel runs on | Service |
   | --- | --- |
   | Windows, or Linux without Docker | `http://127.0.0.1:5080` |
   | Docker | `http://panel:8080` |

3. Optional, recommended while you try it: under **Zero Trust > Access controls > Applications**, a **Self-hosted** application for the address, with an **Allow** policy for your email (one-time PIN). Steam sign-in still applies behind it. If you do this, game servers need the service token below to get through.

That's all the panel needs: each game server proves who it is with its own token (step 3).

<details>
<summary>Optional: a separate, locked address for game servers</summary>

For an extra lock, give game servers their own address that only they can reach. Cloudflare then turns away anything without your service token before it gets to your computer.

1. Add a second public hostname to the same tunnel, for example `agent` on `example.com`, with the same service as above.
2. **Zero Trust > Access controls > Service credentials > Service Tokens**, and create one. Keep the Client ID and Secret; Cloudflare shows the secret once.
3. Under **Access controls > Applications**, a **Self-hosted** application for the new address, with one policy: action **Service Auth**, include **Service Token** = the token you just made. Browsers can't reach this address at all.
4. In step 4 below, use `wss://agent.example.com/agent` as the `Url`, and put the service token's Client ID and Secret in `panel-secrets.json`.
</details>

# 2. Run the panel
Pick one. Each keeps the panel running and starts it again with the computer.

<details>
<summary>Windows</summary>

1. Unzip `gmmpanel-<version>-win-x64.zip` from [Releases](https://github.com/nickj609/GameModeManager-WebPanel/releases) to `C:\GmmPanel` (not a folder OneDrive or Dropbox syncs).
2. In its `appsettings.json`, put your address in `AllowedHosts`, so the panel answers to no other name: `"AllowedHosts": "panel.example.com"`. With a separate address for game servers, both: `"panel.example.com;agent.example.com"`.
3. Open PowerShell **as administrator** and paste this. It keeps the folder private, and adds a task that runs the panel as Windows' limited Local Service account:

   ```powershell
   icacls C:\GmmPanel /inheritance:r /grant "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "*S-1-5-19:(OI)(CI)M"
   $run = New-ScheduledTaskAction -Execute C:\GmmPanel\gmmpanel.exe -WorkingDirectory C:\GmmPanel
   $when = (New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5))
   $as = New-ScheduledTaskPrincipal -UserId LOCALSERVICE -LogonType ServiceAccount
   $how = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -MultipleInstances IgnoreNew -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
   Register-ScheduledTask GmmPanel -Action $run -Trigger $when -Principal $as -Settings $how
   Start-ScheduledTask GmmPanel
   ```

4. The setup code is in the panel's log. It changes each time the panel starts, so use the last one:

   ```powershell
   Select-String "setup code" C:\GmmPanel\data\logs\*.log
   ```

5. Install cloudflared as a service: `winget install --id Cloudflare.cloudflared`, then in a new PowerShell as administrator `cloudflared service install <tunnel token>`.

The panel now starts with Windows, whether anyone signs in or not, and again within 5 minutes if it ever stops. That goes for stopping it yourself too, so to replace `gmmpanel.exe` or restore an older `panel.db`, turn the task off first:

```powershell
Disable-ScheduledTask GmmPanel; Stop-ScheduledTask GmmPanel
```

And on again after:

```powershell
Enable-ScheduledTask GmmPanel; Start-ScheduledTask GmmPanel
```

To see it run in a window, turn the task off, then `cd C:\GmmPanel` and `.\gmmpanel`.
</details>

<details>
<summary>Raspberry Pi, or any Linux computer, with Docker (recommended for 24/7)</summary>

1. [Install Docker](https://docs.docker.com/engine/install/) if it isn't there yet.
2. Get the compose file and its settings:

   ```bash
   mkdir gmm-panel && cd gmm-panel
   files=https://raw.githubusercontent.com/nickj609/GameModeManager-WebPanel/main/deploy
   curl -fsSL $files/docker-compose.yml -o docker-compose.yml
   curl -fsSL $files/.env.example -o .env
   chmod 600 .env
   nano .env
   ```

3. In `.env`, set `TUNNEL_TOKEN` to the tunnel token and `PANEL_HOSTNAME` to your address, like `panel.example.com`. `AGENT_HOSTNAME` is the separate address for game servers: leave it empty without one.
4. Start it, and read the setup code:

   ```bash
   docker compose up -d
   docker compose logs panel | grep "setup code"
   ```

cloudflared runs beside the panel already: there's nothing else to install.

The compose file caps the panel at 1 GB of memory with a 512 MB `/tmp` (a backup waits there while it's uploaded to be restored), and cloudflared at 256 MB. `PANEL_MEMORY` and `PANEL_TMP_SIZE` in `.env` change them. If Docker warns that the kernel has no memory limit support, the caps are skipped; on Raspberry Pi OS add `cgroup_enable=memory` to `/boot/firmware/cmdline.txt` and reboot.

cloudflared runs `latest` until you pin it. Once the tunnel works, set `CLOUDFLARED_VERSION` in `.env` to the version `docker compose exec cloudflared cloudflared --version` shows, and raise it when you update: Cloudflare supports each release for a year.
</details>

<details>
<summary>Raspberry Pi, or any Linux computer, without Docker</summary>

1. Download the newest release. On a PC or most rented servers, use `linux-x64` instead of `linux-arm64`:

   ```bash
   sudo apt install unzip
   system=linux-arm64
   version=$(curl -fsSL https://api.github.com/repos/nickj609/GameModeManager-WebPanel/releases/latest | grep -oP '"tag_name": *"v\K[^"]+')
   mkdir gmmpanel-$version && cd gmmpanel-$version
   curl -fLO https://github.com/nickj609/GameModeManager-WebPanel/releases/download/v$version/gmmpanel-$version-$system.zip
   unzip gmmpanel-$version-$system.zip
   ```

2. Give it a user and a private folder, and put your address in `AllowedHosts`, so it answers to no other name: `"AllowedHosts": "panel.example.com"`. With a separate address for game servers, both: `"panel.example.com;agent.example.com"`.

   ```bash
   sudo useradd --system --user-group --home-dir /opt/gmmpanel --shell /usr/sbin/nologin gmmpanel
   sudo install -d -o gmmpanel -g gmmpanel -m 700 /opt/gmmpanel /opt/gmmpanel/data
   sudo install -m 755 gmmpanel /opt/gmmpanel/gmmpanel
   sudo install -m 644 appsettings.json /opt/gmmpanel/appsettings.json
   sudo nano /opt/gmmpanel/appsettings.json
   ```

3. Run it as a service ([gmmpanel.service](https://github.com/nickj609/GameModeManager-WebPanel/blob/main/deploy/gmmpanel.service)), and read the setup code:

   ```bash
   sudo curl -fsSL https://raw.githubusercontent.com/nickj609/GameModeManager-WebPanel/main/deploy/gmmpanel.service -o /etc/systemd/system/gmmpanel.service
   sudo systemctl daemon-reload
   sudo systemctl enable --now gmmpanel
   sudo journalctl -u gmmpanel | grep "setup code"
   ```

4. Run cloudflared as a service too (`amd64` instead of `arm64` on a PC or most rented servers):

   ```bash
   curl -fLO https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-linux-arm64.deb
   sudo apt install ./cloudflared-linux-arm64.deb
   sudo cloudflared service install <tunnel token>
   ```

To replace the program with a newer one, repeat step 1, then `sudo install -m 755 gmmpanel /opt/gmmpanel/gmmpanel` and `sudo systemctl restart gmmpanel`.
</details>

Open `https://panel.<your domain>/setup` and follow the wizard: the setup code, your name, Steam sign-in (you become the first panel admin), your first server's token and the settings to paste, and optionally your site's name, logo, color and background.

> [!TIP]
> Outside Development the panel only answers through the tunnel's https address: `http://127.0.0.1:5080` returns "400 Bad Request" on purpose. To see whether it's up, use `gmmpanel health` ([Commands](#commands)), or `docker compose ps` in Docker. Both ask `/healthz`: "ok", or 503 when the database or the `data` folder fails, with the reason in the log.

> [!CAUTION]
> Keep the `data` folder private, as the steps above do. `data/keys` holds the keys that protect sign-ins: Windows encrypts them, but on Linux they're plain files, so only the panel's own user may read them (`chmod 700`), and they don't belong in a copy you share.

## Commands
The panel can also be changed from the command line. How `gmmpanel <command>` is typed depends on where it runs:

| Panel runs on | Command |
| --- | --- |
| Windows | `C:\GmmPanel\gmmpanel <command>`, in PowerShell as administrator |
| Docker | `docker compose run --rm panel <command>`, in the compose file's folder |
| Linux without Docker | `sudo -u gmmpanel /opt/gmmpanel/gmmpanel <command>` |

`gmmpanel help` lists them. The running panel picks a change up in a few seconds.

# 3. Add each game server
Add a server under **Site settings → Servers**, or from the command line:

```bash
gmmpanel token new Production
```

(In Docker: `docker compose run --rm panel token new Production`. See [Commands](#commands).) It shows the server's token once. The panel keeps only its hash; make a new one to replace a lost or leaked token.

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

Then restart the server, or run `css_plugins reload GameModeManager` in its console: GameModeManager reads these files only as it loads, so a map change isn't enough. The panel shows the server **Online** within a minute.

> [!IMPORTANT]
> On a server that's connected already, change only the line that needs it, like `Url`. Pasting the whole block again puts `PublicAddress`, `PluginData` and `Countries` back to what's above, and settings the block doesn't have (`DatabaseTls`, `SkinPicker`, `Store`) back to their defaults.

An empty CS2 server goes to sleep, and GameModeManager 2.6.0 and older can't do what the panel asks until someone joins. Put `sv_hibernate_when_empty 0` in the server's `server.cfg` to keep it awake, or update GameModeManager.

What each `Panel` setting does is in GameModeManager's [Configuration](https://github.com/nickj609/GameModeManager/wiki/Configuration#panel-settings).

# Other Ways to Host
Cloudflare Tunnel is the easiest way to run the panel at home, but it isn't required. The panel runs anywhere that gives it:

1. **An https address**, with WebSockets passed through: game servers connect to `wss://<address>/agent`.
2. **A folder or volume that stays** for its `data` (settings, sign-in keys, records). In Docker that's `/data`.
3. **A proxy it trusts.** Whatever handles https in front of the panel has to pass on the address people typed (`Host`), that the visit was https (`X-Forwarded-Proto`) and who it's from (`X-Forwarded-For`). The panel trusts a proxy on the same machine. Add any other to `Panel:TrustedProxies` as its address, `10.0.0.5`, or a range, `10.0.0.0/8`. In `appsettings.json` that's `"TrustedProxies": ["10.0.0.5"]`, in Docker `Panel__TrustedProxies__0=10.0.0.5`. From a proxy it doesn't trust, the panel answers "400 Bad Request" on purpose, so sign-in cookies never travel unencrypted.
4. **Its own host name.** Set `AllowedHosts` in `appsettings.json` (or as an environment variable) to the addresses people and game servers use, separated by semicolons: `panel.example.com;agent.example.com`. The panel then refuses any other name, so nobody can send Steam sign-ins through theirs. The steps in this guide do this.

<details>
<summary>A server with Caddy or nginx</summary>

For a Linux server with your domain pointing at it, and ports 80 and 443 open. It needs no tunnel, so skip step 1 and cloudflared.

**1. The panel, on `127.0.0.1:5080`.** Without Docker, that's steps 1 to 3 of [Linux without Docker](#2-run-the-panel). With Docker, use this compose file instead of the one with cloudflared. It opens port 5080 to this machine only, and trusts the proxy's requests, which reach the container from its Docker network's own address:

```bash
mkdir gmm-panel && cd gmm-panel
curl -fsSL https://raw.githubusercontent.com/nickj609/GameModeManager-WebPanel/main/deploy/docker-compose.proxy.yml -o docker-compose.yml
echo "PANEL_HOSTNAME=panel.example.com" > .env
docker compose up -d
docker compose logs panel | grep "setup code"
```

**2. Caddy.** [Install it](https://caddyserver.com/docs/install), and make this the whole `/etc/caddy/Caddyfile`:

```
panel.example.com {
    reverse_proxy 127.0.0.1:5080
}
```

Then `sudo systemctl reload caddy`. It gets the https certificate by itself, and passes on WebSockets and every header the panel needs.

**Or nginx.** First the certificate:

```bash
sudo apt install nginx certbot python3-certbot-nginx
sudo certbot certonly --nginx -d panel.example.com --deploy-hook "systemctl reload nginx"
```

Then `/etc/nginx/conf.d/gmmpanel.conf`. Each header here is needed: without `Host` nobody can sign in, and without `X-Forwarded-For` everyone shares one rate limit.

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

server {
    listen 80;
    listen [::]:80;
    server_name panel.example.com;
    return 301 https://$host$request_uri;
}

server {
    listen 443 ssl;
    listen [::]:443 ssl;
    server_name panel.example.com;

    ssl_certificate     /etc/letsencrypt/live/panel.example.com/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/panel.example.com/privkey.pem;

    client_max_body_size 300m;        # Restoring a backup; nginx's own limit is 1 MB

    location / {
        proxy_pass http://127.0.0.1:5080;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $remote_addr;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Upgrade $http_upgrade;             # WebSockets, for the game servers
        proxy_set_header Connection $connection_upgrade;
        proxy_read_timeout 120s;                            # The panel says something at least every 30 seconds
    }
}
```

Check it and load it: `sudo nginx -t && sudo systemctl reload nginx`.

**3.** Open `https://panel.example.com/setup`, and go on with [step 3](#3-add-each-game-server).
</details>

<details>
<summary>A Docker host (Railway, Fly.io, Render ...)</summary>

Use the image `ghcr.io/nickj609/gmm-webpanel:1`, with:

- Port **8080**, served over https by the host, with WebSockets on (most have them on already).
- A persistent volume mounted at **`/data`**. The panel runs as user 1654 in the container. If its log says it can't write to `/data`, the host made the volume for root: run the container as root (on Railway, set `RAILWAY_RUN_UID` to `0`).
- `Panel__TrustedProxies__0` set to the host's proxy range (their docs list it), like `10.0.0.0/8`.
- `AllowedHosts` set to your address.

The setup code is in the container's log. For [commands](#commands), the image takes them as its arguments.
</details>

# Checking a download
Each release has a `SHA256SUMS.txt` with every zip's checksum. In the folder with the zip:

```bash
sha256sum --check --ignore-missing SHA256SUMS.txt   # Linux
```

```powershell
Get-FileHash .\gmmpanel-*.zip   # Windows: the same as its line in SHA256SUMS.txt
```

The zips and the Docker image are also signed with where they were built. With [GitHub's CLI](https://cli.github.com), `gh attestation verify <the zip> --repo nickj609/GameModeManager-WebPanel` checks that they came from this repository.

# Removing the panel
Download a backup first if you may come back. Then, where it runs:

- **Docker:** `docker compose down --volumes` in the `gmm-panel` folder. `--volumes` deletes the panel's data too.
- **Windows,** in PowerShell as administrator: `Disable-ScheduledTask GmmPanel; Stop-ScheduledTask GmmPanel; Unregister-ScheduledTask GmmPanel`, then delete `C:\GmmPanel`, and `cloudflared service uninstall`.
- **Linux without Docker:** `sudo systemctl disable --now gmmpanel`, delete `/etc/systemd/system/gmmpanel.service` and `/opt/gmmpanel`, then `sudo userdel gmmpanel` and `sudo cloudflared service uninstall`.

On each game server, set `Panel.Enabled` to `false` in `GameModeManager.json`, delete `panel-secrets.json` and restart it. In Cloudflare, delete the tunnel, its address and any Access application you made. In Discord, delete the webhook.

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
Update GameModeManager on your servers first, then the panel. A new panel can need a newer GameModeManager ([Versions](#versions)), and a newer GameModeManager works with the panel you have.

- **Docker:** `docker compose pull && docker compose up -d`.
- **Single file:** download the new zip and replace `gmmpanel` / `gmmpanel.exe`. The `data` folder stays.

Download a backup under **Site settings → Backup** before updating. Updating from a panel that kept its records as files (`tickets.json`, `audit.jsonl`, `history/` ...) needs nothing else: the first start moves them into `data/panel.db` and deletes the files. Backups from before `panel.db` still restore.

New releases come out automatically when .NET ships a security fix.

## Going back a version
To 1.4.1 or older, see [below](#going-back-to-141-or-older).

An older panel doesn't start on a `panel.db` that a newer one has changed. Before an update changes it, the panel keeps a copy beside it, `before-update-<time>.db` (the newest 2, for 30 days). Everything recorded since the update is lost when you go back to it, so download a backup first. Your servers, admins and Site settings are in `panel.json`, which an older panel reads too, but it drops the settings it doesn't know the next time it saves. So keep a copy.

1. Stop the panel (`docker compose stop panel`).
2. In the `data` folder (in Docker `/var/lib/docker/volumes/gmm-panel_panel-data/_data`), copy `panel.json` to `panel-new.json`, rename `panel.db` to `panel-new.db`, delete `panel.db-wal` and `panel.db-shm` if they're there, and rename the newest `before-update-<time>.db` to `panel.db`.
3. Put the older version back. In Docker, set its number in `docker-compose.yml` (`image: ghcr.io/nickj609/gmm-webpanel:1.5.0`) and run `docker compose up -d`. Without Docker, replace `gmmpanel` / `gmmpanel.exe` with the one from that release and start it.

No `before-update` copy from the day you updated means that update changed nothing in `panel.db`: in step 2, only copy `panel.json`.

To update again later, set the image back to `:1`. The panel updates the older `panel.db` as before. To have the newer settings back too, stop the panel before you update, and rename `panel-new.json` to `panel.json` in place of the one there.

### Going back to 1.4.1 or older
These kept the records as files and can't read `panel.db`, so they start with empty records. Only a backup from before you updated brings yours back. Your servers, admins and Site settings are in `panel.json`: the backup puts the old ones back, and an older panel drops the settings it doesn't know the next time it saves. So keep both files:

1. Stop the panel. In the `data` folder, rename `panel.db` to `panel-new.db`, copy `panel.json` to `panel-new.json`, and delete `panel.db-wal` and `panel.db-shm` if they're there.
2. Unzip that backup into the `data` folder, over what's there. On Linux the files have to be the panel's own user's: `sudo chown -R gmmpanel: /opt/gmmpanel/data`, or UID 1654 in Docker.
3. Put the older version back, as in step 3 above.

When you update again, the panel moves the records it finds there into a new `panel.db`. To have the newer records and settings back instead, stop the panel before you update, rename `panel-new.db` to `panel.db`, and rename `panel-new.json` to `panel.json` in place of the one there.

If `panel.db` is still there when you update, its records stay. What the older panel wrote meanwhile isn't imported: it's kept in `not-imported-<time>/` for 30 days, and **Site settings → Status** shows it.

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
| Newer than 1.4.x | 2.7.0 |
| 1.4.x | 2.6.0 |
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
for folder in backgrounds maps branding ranks icons; do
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

# Restoring a big backup
**Site settings → Backup** takes backups of up to 300 MB, and Cloudflare's Free plan uploads of up to 100 MB. A bigger one goes straight into the `data` folder, where the panel restores it as it starts:

1. Copy the backup's zip to the computer the panel runs on, and stop the panel (`docker compose stop panel`, or `sudo systemctl stop gmmpanel`).
2. Put the zip in the `data` folder, still zipped, named `restore-pending.zip`. On Linux it has to be the panel's own user's:

   ```bash
   # Docker
   sudo install -o 1654 -g 1654 -m 600 gmmpanel-backup.zip /var/lib/docker/volumes/gmm-panel_panel-data/_data/restore-pending.zip
   # Without Docker
   sudo install -o gmmpanel -g gmmpanel -m 600 gmmpanel-backup.zip /opt/gmmpanel/data/restore-pending.zip
   ```

3. Start the panel (`docker compose start panel`, or `sudo systemctl start gmmpanel`). `restore-pending.zip` is gone when it's done.

It's the same restore as in Site settings. The backup's settings, records and pictures replace the panel's. What the backup doesn't have stays, and so do the sign-in keys, the logs and the scheduled backups. What was there before is kept in the `data` folder as `before-restore-<time>.zip` (the newest 3), so leave room for both. A zip the panel can't restore changes nothing: **Site settings → Status** says why. Unpacked, a backup can be up to 4 GB.

# Trying it without a game server
From the source code, `tools/FakeAgent` stands in for a game server. With the panel started by `dotnet run --project src/GmmPanel` (Development, port 5085):

```bash
dotnet run --project tools/FakeAgent -- ws://127.0.0.1:5085/agent <token> Production
```

Add `--gmm 2.5.0` to play an older GameModeManager, or `--allow maps,settings` for a server whose `Panel.Allow` leaves out the rest. `bash tools/demo.sh` starts six of them with sample data. In Development (`ASPNETCORE_ENVIRONMENT=Development` and `Panel__DevSignInAs=<SteamID64 in the admin list>`) the sign-in page also has a button that skips Steam. It only works from the same machine at `localhost` or `127.0.0.1`, and signs in as that SteamID or one of the demo accounts (`76561198000000000` to `76561198000000005`), no other. See [Contributing](https://github.com/nickj609/GameModeManager-WebPanel/blob/main/CONTRIBUTING.md).

> [!WARNING]
> Never run Development behind the tunnel.
