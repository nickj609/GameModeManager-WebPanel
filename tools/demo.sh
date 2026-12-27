#!/usr/bin/env bash
# A busy-looking dev panel, to see how it looks with several servers: adds demo servers to the dev data folder (once),
# then keeps a FakeAgent connected as each, every one with its own mode, map and hostname. Run it next to the dev panel
# (dotnet run --project src/GmmPanel, on port 5085); Ctrl+C stops them all. Dev data only: src/GmmPanel/bin/Debug/net10.0/data.
# Any bash: Linux, macOS, or Git Bash on Windows.
#
#   tools/demo.sh
#   OFFLINE=Retakes tools/demo.sh      (that one stays offline; several: "Retakes Surf")
#   EMPTY=1 tools/demo.sh              (every server up with nobody on)
#   OLDER="Surf=2.5.0" tools/demo.sh   (that one plays an older GameModeManager; several: "Surf=2.5.0 Arena=2.4.0")
#   PANEL_URL=ws://127.0.0.1:5080/agent tools/demo.sh   (a dev panel on another port)
set -u
cd "$(dirname "$0")/.."
PANEL_URL="${PANEL_URL:-ws://127.0.0.1:5085/agent}"
BIN=src/GmmPanel/bin/Debug/net10.0
DATA="$BIN/data"
AGENT=tools/FakeAgent/bin/Debug/net10.0/FakeAgent.dll
[ -f "$BIN/gmmpanel.dll" ] || { echo "No dev build of the panel in $BIN: start it first (dotnet run --project src/GmmPanel)."; exit 1; }
dotnet build tools/FakeAgent/FakeAgent.csproj -c Debug -v q >/dev/null || exit 1
mkdir -p "$DATA"

# Ctrl+C, or the end of this script, stops every stand-in server
trap 'exit 130' INT TERM
trap 'kill $(jobs -p) 2>/dev/null' EXIT

# name | mode | map | hostname | max players
SERVERS=(
  "Production|Casual|de_dust2|Example | Casual|32"
  "Test|Competitive|de_golden|Example | Test|10"
  "Surf|Surf|surf_kitsune|Example | Surf & Bhop|24"
  "Arena|1v1 Arena|aim_map|Example | 1v1 Arenas|16"
  "Deathmatch|Deathmatch|de_palacio|Example | FFA Deathmatch|20"
  "Retakes|Retakes|cs_alpine|Example | Retakes|10"
)

for entry in "${SERVERS[@]}"; do
  IFS='|' read -r name mode map host1 host2 max <<< "$entry"
  case " ${OFFLINE:-} " in *" $name "*) continue ;; esac
  host="$host1|$host2"
  older=()
  for pick in ${OLDER:-}; do [ "${pick%%=*}" = "$name" ] && older=(--gmm "${pick#*=}"); done
  file="$DATA/dev-token-$name.txt"
  if [ ! -s "$file" ]; then
    dotnet "$BIN/gmmpanel.dll" token new "$name" | tr -d '\r' | grep -E '^[A-Za-z0-9_-]{40,}$' | tail -1 > "$file"
  fi
  (
    # Stopped by the trap above: its agent goes too
    trap 'kill ${agent:-} 2>/dev/null; exit' TERM
    while true; do
      dotnet "$AGENT" "$PANEL_URL" "$(tr -d '\r\n' < "$file")" "$name" "$mode" "$map" "$host" "$max" ${older[@]+"${older[@]}"} >/dev/null 2>&1 &
      agent=$!
      wait $agent
      sleep 3
    done
  ) &
done
wait
