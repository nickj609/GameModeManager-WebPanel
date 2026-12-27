# Logging
The panel writes its log to the console and to `data/logs/panel-<yyyy-MM-dd>.log`, one file a day, kept 14 days (**Site settings → Retention**). The file's day and the time on each line are UTC, whatever the panel's time zone.

```
03:24:03 info GmmPanel.Agents.AgentHub: Agent Production disconnected
03:24:04 info GmmPanel.Agents.AgentHub: Agent Production connected from 203.0.113.10: GameModeManager 2.4.0, CounterStrikeSharp 1.0.380
09:40:26 info GmmPanel.Data.AuditLog: Audit: Alex (76561198000000000) sign in on -: ok panel admin, from 198.51.100.7
```

| Log | Where | What's in it |
| --- | --- | --- |
| The panel's log | `data/logs/` | Starting up, servers connecting and going offline, errors |
| The audit log | **Admin → Dashboard → Audit log** (**Overview → Audit log** with one server), `/audit` (panel admins); kept in `data/panel.db` | Every sign-in, refusal and command: who, what, which server, the result. Search it, and export what you find as CSV or JSON. |
| GameModeManager's log | `/csgo/addons/counterstrikesharp/logs/` on the game server | The agent's side: connecting, and each command the panel sent (`[Panel] ...`) |

When something goes wrong, the panel shows "Something went wrong" ("It's been logged. Try again in a minute."). Look for `erro` lines in that day's log, and include them when you [report a bug](https://github.com/nickj609/GameModeManager-WebPanel/issues/new/choose) (without tokens or IP addresses).

# Uptime alerts
The panel can't tell anyone it's down, and the panel's Discord posts stop with it. A monitor outside your network can: it opens `https://panel.example.com/healthz` every few minutes, which answers `ok` while the panel runs, and posts to Discord when it doesn't. That also catches the computer, the tunnel and Cloudflare.

1. In Discord, make a webhook for a staff channel (**Server Settings → Integrations → Webhooks**), not the one the panel posts with.
2. In an uptime service (UptimeRobot, Better Stack, or Uptime Kuma on another computer, never the panel's own), add an HTTPS monitor for that address every 5 minutes, down when it isn't `200` with `ok`.
3. Give it the webhook as a Discord alert. A service that only sends Slack alerts can use the Discord webhook with `/slack` on its end.

Cloudflare Access in front of the whole address blocks the monitor too: leave `/healthz` out of it.
