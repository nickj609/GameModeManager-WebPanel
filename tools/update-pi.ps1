<#
  Updates the live panel on a Raspberry Pi (or any Docker host) over SSH. Run it from the repository root:

    powershell -NoProfile -ExecutionPolicy Bypass -File tools\update-pi.ps1              # this working tree, uncommitted files too
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\update-pi.ps1 -Release     # the latest published release
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\update-pi.ps1 -Rollback    # the build (or image) before the last update

  Working tree: compiles the panel on this PC for the Pi (linux-arm64) and copies the finished files into ./app beside the
  Pi's compose file. The panel runs them on .NET's own runtime image (deploy\docker-compose.local.yml, used with the compose
  file), so no image is built on the Pi: under a minute. The files they replaced are kept in ./app.prev for -Rollback.
  -Release pulls the published image and runs it again from the compose file alone, which also ends a test build.

  The panel's data (the Docker volume) is never touched, -Rollback included: after an update that changed panel.db, the
  build before it won't start on it. "Going back a version" in docs\wiki\Installation.md says what to do then.

  Needs SSH key sign-in to the Pi, once, from this PC:

    ssh-keygen -t ed25519
    type $env:USERPROFILE\.ssh\id_ed25519.pub | ssh <user>@<pi> "mkdir -p ~/.ssh && cat >> ~/.ssh/authorized_keys && chmod 700 ~/.ssh && chmod 600 ~/.ssh/authorized_keys"

  and the Pi's user in the docker group (sudo usermod -aG docker <user>, then sign in again).

  Where your Pi and panel are: -Pi user@host and -Url https://your.site, or once in tools\update-pi.local.json (git
  ignores it), like { "Pi": "pi@raspberrypi.local", "Url": "https://panel.example.gg" }.
#>
param(
    [string]$Pi = '',
    [string]$Url = '',
    [string]$Runtime = 'linux-arm64',   # The Pi's: 64-bit Raspberry Pi OS
    [switch]$Release,
    [switch]$Rollback
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path 'src\GmmPanel\GmmPanel.csproj')) { throw 'Run this from the repository root.' }

$local = 'tools\update-pi.local.json'
if (Test-Path $local) {
    $saved = Get-Content $local -Raw | ConvertFrom-Json
    if (-not $Pi -and $saved.Pi) { $Pi = $saved.Pi }
    if (-not $Url -and $saved.Url) { $Url = $saved.Url }
}
if (-not $Pi -or -not $Url) { throw "Say where the Pi and panel are: -Pi user@host -Url https://your.site, or put them in $local." }

# How long each step takes, printed as it ends (to see what to speed up)
$clock = [Diagnostics.Stopwatch]::StartNew()
$total = [Diagnostics.Stopwatch]::StartNew()
function Write-Lap([string]$what) { Write-Host ("  {0}: {1:N1} s" -f $what, $clock.Elapsed.TotalSeconds); $clock.Restart() }

# Key sign-in only: a password prompt would hang the script
ssh -o BatchMode=yes -o ConnectTimeout=10 $Pi true
if ($LASTEXITCODE -ne 0) { throw "Can't sign in to $Pi with an SSH key. Set one up first: see the top of this script." }
Write-Lap 'Signing in'

$mode = if ($Rollback) { 'rollback' } elseif ($Release) { 'release' } else { 'build' }
# The last release's tag (v1.4.0 gives 1.4.0): the project file's version is never raised, as the release run sets its own. The
# highest one, as a .NET patch has its tag on the same commit as the release it patches
$version = (git tag --merged HEAD --list 'v*' --sort=-version:refname 2>$null | Select-Object -First 1) -replace '^v', ''
if (-not $version) { $version = ([xml](Get-Content 'src\GmmPanel\GmmPanel.csproj')).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
$stamp = Get-Date -Format 'yyyyMMdd-HHmm'

# Runs on the Pi. It finds the panel's container, its compose folder and the image name it runs, so nothing is assumed
# about where the compose file lives. It fails when the panel it leaves running doesn't answer or isn't the version it should
# be, and ends with that version for the message below.
$remote = @'
set -e
mode="$1"; want="$2"   # The version that should run in the end; -Release and -Rollback find out here
t=$(date +%s.%N)
lap() { n=$(date +%s.%N); echo "  $1: $(awk "BEGIN { printf \"%.1f\", $n - $t }") s"; t=$n; }
panel() { docker ps -a --filter "label=com.docker.compose.service=panel" --format '{{.ID}}' | head -n1; }
# The whole version, like 1.4.1-local.20261225-0905, from the list .NET keeps beside the files: the panel's log only says
# 1.4.1.0. The image has no shell, so the list is copied out of the container
read_version() { grep -o '"gmmpanel/[^"]*"' | head -n1 | sed 's|.*/||; s|"||'; }
container_version() { docker cp "$1:/app/gmmpanel.deps.json" - | tar -xOf - | read_version; }
image_version() { c=$(docker create "$1") && container_version "$c" && docker rm -v "$c" >/dev/null; }
# Up when it answers its own health check. Images up to 1.4.1 have none, and "health" would start a second panel there: for
# those it's the site itself, which is asked after this
answers() {
  [ "$(docker inspect -f '{{.State.Status}}' "$id")" = running ] || return 1
  [ "$(docker inspect -f '{{if .Config.Healthcheck}}yes{{end}}' "$id")" = yes ] || return 0
  docker exec "$id" dotnet gmmpanel.dll health >/dev/null 2>&1
}
id=$(panel)
[ -n "$id" ] || { echo "No panel container found (a compose service named panel)."; exit 1; }
dir=$(docker inspect -f '{{index .Config.Labels "com.docker.compose.project.working_dir"}}' "$id")
image=$(docker inspect -f '{{.Config.Image}}' "$id")
runtime=mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
cd "$dir"
both="-f docker-compose.yml -f docker-compose.local.yml"
if [ "$image" = "$runtime" ]; then echo "Panel: test build from $dir/app"; else echo "Panel: $image in $dir"; fi
case "$mode" in
  release)
    # From a test build there's no image to go back to, and one kept from before it would be much older
    if [ "$image" = "$runtime" ]; then docker image rm gmm-webpanel:previous >/dev/null 2>&1 || true
    else docker tag "$image" gmm-webpanel:previous; fi
    docker compose -f docker-compose.yml pull -q panel
    docker compose -f docker-compose.yml up -d panel
    want=$(image_version "$(docker inspect -f '{{.Config.Image}}' "$(panel)")")
    lap 'Pi: release image'
    docker image prune -f >/dev/null ;;
  rollback)
    if [ "$image" = "$runtime" ]; then
      [ -d app.prev ] || { echo "No earlier build kept."; exit 1; }
      want=$(read_version < app.prev/gmmpanel.deps.json)
      rm -rf app.next && mv app app.next && mv app.prev app && mv app.next app.prev
      docker compose $both restart panel
    else
      docker image inspect gmm-webpanel:previous >/dev/null 2>&1 || { echo "No previous image kept. If a test build ran before this release, update again without -Release."; exit 1; }
      want=$(image_version gmm-webpanel:previous)
      docker tag gmm-webpanel:previous "$image"
      docker compose -f docker-compose.yml up -d panel
    fi ;;
  build)
    docker image inspect "$runtime" >/dev/null 2>&1 || docker pull -q "$runtime" >/dev/null
    mv /tmp/gmmpanel-local.yml docker-compose.local.yml
    rm -rf app.new && mkdir app.new
    tar -xzf /tmp/gmmpanel-app.tgz -C app.new
    rm -f /tmp/gmmpanel-app.tgz
    rm -rf app.prev; [ -d app ] && mv app app.prev; mv app.new app
    chmod -R a+rX app
    lap 'Pi: unpacking'
    # Made again from both compose files, so the new files and any change to docker-compose.local.yml (the time zones'
    # mount) both count; the first time, this switches over from the release image
    docker compose $both up -d --force-recreate panel
    lap 'Pi: restarting the panel'
    # The image builds of the old way, once
    docker image rm gmm-webpanel:next >/dev/null 2>&1 || true
    docker builder prune -af >/dev/null 2>&1 || true ;;
esac
# Compose is content once the container has started, also when the panel stops at once and Docker starts it over and over
id=$(panel)
up=
for try in $(seq 30); do
  if answers; then up=yes; break; fi
  sleep 2
done
if [ -z "$up" ]; then
  echo "The panel doesn't answer ($(docker inspect -f '{{.State.Status}}, started again {{.RestartCount}} times' "$id")). Its last lines:"
  docker logs --tail 20 "$id" 2>&1
  exit 1
fi
now=$(container_version "$id")
if [ -z "$now" ] || [ "$now" != "$want" ]; then echo "The panel runs ${now:-an unknown version}, not ${want:-the one it should}."; exit 1; fi
lap 'Pi: waiting for the panel'
df -h / | tail -n1 | awk '{print "SD card: " $4 " free"}'
echo "version=$now"
'@

$temp = Join-Path $env:TEMP 'gmmpanel-pi'
New-Item -ItemType Directory -Force $temp | Out-Null
$script = Join-Path $temp 'update.sh'
[IO.File]::WriteAllText($script, $remote.Replace("`r`n", "`n"))   # bash needs LF line endings

if ($mode -eq 'build') {
    Write-Host "Compiling for the Pi ($Runtime)..."
    $stage = Join-Path $temp 'stage'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -Confirm:$false }
    dotnet publish src/GmmPanel/GmmPanel.csproj -c Release -r $Runtime --self-contained false -p:Version="$version-local.$stamp" `
        -p:DebugType=none -o (Join-Path $stage 'app') | Select-Object -Last 1
    if ($LASTEXITCODE -ne 0) { throw 'The compile failed: nothing was changed.' }
    Write-Lap 'Compiling'
    $archive = Join-Path $temp 'gmmpanel-app.tgz'
    tar -czf $archive -C (Join-Path $stage 'app') .
    if ($LASTEXITCODE -ne 0) { throw 'Packing failed: nothing was changed.' }
    Write-Lap ("Packing ({0:N1} MB)" -f ((Get-Item $archive).Length / 1MB))
    Write-Host 'Copying to the Pi...'
    scp -q -o BatchMode=yes $archive "${Pi}:/tmp/gmmpanel-app.tgz"
    if ($LASTEXITCODE -eq 0) { scp -q -o BatchMode=yes 'deploy\docker-compose.local.yml' "${Pi}:/tmp/gmmpanel-local.yml" }
    if ($LASTEXITCODE -ne 0) { throw 'Copying to the Pi failed: nothing was changed.' }
    Write-Lap 'Copying to the Pi'
}
scp -q -o BatchMode=yes $script "${Pi}:/tmp/gmmpanel-update.sh"
if ($LASTEXITCODE -ne 0) { throw 'Copying to the Pi failed: nothing was changed.' }
Write-Host "Updating the Pi ($mode)..."
# The exit code is the update's own, not that of removing its file
$running = ''
ssh -o BatchMode=yes $Pi "bash /tmp/gmmpanel-update.sh $mode $version-local.$stamp; code=`$?; rm -f /tmp/gmmpanel-update.sh; exit `$code" |
    ForEach-Object { if ($_ -match '^version=(.+)$') { $running = $Matches[1] } else { Write-Host $_ } }
$back = 'If its lines above say panel.db is newer than this panel knows, see "Going back a version" in docs\wiki\Installation.md. Another -Rollback puts the newer build back.'
if ($LASTEXITCODE -ne 0) {
    if ($Rollback) { throw "The rollback failed on the Pi. $back" }
    throw 'The update failed on the Pi. The running panel is unchanged unless the restart was reached; -Rollback puts the previous build back.'
}
Write-Lap 'Updating the Pi (all of it)'

# It answers within a few seconds of starting
for ($i = 0; $i -lt 15; $i++) {
    Start-Sleep -Seconds 2
    try {
        $code = (Invoke-WebRequest -UseBasicParsing "$Url/" -TimeoutSec 10).StatusCode
        Write-Lap 'Waiting for the live site'
        Write-Host ("Live panel is up on ${running}: $Url answered $code. Took {0:N0} s in all." -f $total.Elapsed.TotalSeconds)
        exit 0
    } catch { }
}
if ($Rollback) { throw "The panel didn't answer at $Url. $back" }
throw "The panel didn't answer at $Url. Roll back: tools\update-pi.ps1 -Rollback"
