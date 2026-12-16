# Copies CS2's own wear inputs for the Skins page's 3D view (js/skins3d.js) out of the game, into
# src/GmmPanel/wwwroot/skins3d/wear: for each weapon and knife, the mask that says where paint wears first
# (R: occlusion, A: extra wear), for its older (legacy) and newer model; the shared wear and grunge textures; and
# wear.json, each weapon's scale for them. Run it again after a CS2 update that adds weapons.
#
# Needs Source 2 Viewer's command-line version (https://s2v.app, "CLI"): -Cli is its Source2Viewer-CLI.exe.
#   .\tools\wearmasks.ps1 -Cli "C:\Tools\cli-windows-x64\Source2Viewer-CLI.exe"
# The files are Valve's (docs/THIRD-PARTY.md).

param(
    [Parameter(Mandatory = $true)][string]$Cli,
    [string]$Game = "C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo",
    [string]$Out = (Join-Path $PSScriptRoot "..\src\GmmPanel\wwwroot\skins3d\wear"),
    [int]$MaskSize = 512,
    [int]$SharedSize = 1024
)

$ErrorActionPreference = "Continue"   # Source 2 Viewer reports progress on stderr, which "Stop" would treat as failing
Add-Type -AssemblyName System.Drawing
$vpk = Join-Path $Game "pak01_dir.vpk"
if (-not (Test-Path $Cli)) { throw "Source2Viewer-CLI.exe isn't at $Cli" }
if (-not (Test-Path $vpk)) { throw "CS2's pak01_dir.vpk isn't at $vpk. Pass -Game <...\game\csgo>" }
$work = Join-Path ([IO.Path]::GetTempPath()) ("wearmasks-" + [guid]::NewGuid().ToString("n"))
New-Item -ItemType Directory -Force $work, $Out | Out-Null

# A file's text from the game, decompiled
function Read-GameText([string]$path) {
    (& $Cli -i $vpk -f $path -d -o - 2>$null) -join "`n"
}
# A texture from the game, shrunk to $size square, saved as a PNG
function Save-Texture([string]$path, [string]$target, [int]$size) {
    $raw = Join-Path $work ([IO.Path]::GetFileNameWithoutExtension($path) + ".png")
    & $Cli -i $vpk -f $path -d -o $raw 2>$null | Out-Null
    if (-not (Test-Path $raw)) { Write-Warning "Couldn't export $path"; return $false }
    $image = [Drawing.Image]::FromFile($raw)
    try {
        $small = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $draw = [Drawing.Graphics]::FromImage($small)
        $draw.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $draw.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
        $draw.DrawImage($image, 0, 0, $size, $size)
        $draw.Dispose()
        $small.Save($target, [Drawing.Imaging.ImageFormat]::Png)
        $small.Dispose()
    } finally { $image.Dispose() }
    return $true
}

try {
    # Which model each weapon uses (items_game.txt: a prefab's model_player)
    & $Cli -i $vpk -f "scripts/items/items_game.txt" -o (Join-Path $work "items") 2>$null | Out-Null
    $items = Get-ChildItem (Join-Path $work "items") -Recurse -Filter items_game.txt | Select-Object -First 1
    $models = [ordered]@{}
    $prefab = $null
    foreach ($line in [IO.File]::ReadLines($items.FullName)) {
        if ($line -match '^\s*"(weapon_\w+?)_prefab"\s*$') { $prefab = $Matches[1]; continue }
        if ($prefab -and $line -match '"model_player"\s+"weapons/models/([^"]+)\.vmdl"' -and -not $models.Contains($prefab)) {
            $models[$prefab] = $Matches[1]
        }
    }
    # Knives: their items name the model without a weapon_..._prefab
    $current = $null
    foreach ($line in [IO.File]::ReadLines($items.FullName)) {
        if ($line -match '"name"\s+"(weapon_knife_\w+|weapon_bayonet)"') { $current = $Matches[1] }
        elseif ($current -and $line -match '"model_player"\s+"weapons/models/([^"]+)\.vmdl"') {
            if (-not $models.Contains($current)) { $models[$current] = $Matches[1] }
            $current = $null
        }
    }

    $inputs = @(& $Cli -i $vpk --vpk_list -f "*_composite_inputs.vmat_c" 2>$null | ForEach-Object { ($_ -split " ")[0] })
    # Older models' folders whose names don't follow the newer model's
    $legacyNames = @{ "rif_m4a4" = "rif_m4a1"; "rif_m4a1_silencer" = "rif_m4a1_s"; "pist_usp_silencer" = "pist_223"; "pist_cz75a" = "pist_cz_75"; "mach_m249" = "mach_m249para" }

    $scales = [ordered]@{}
    foreach ($weapon in $models.Keys) {
        $model = $models[$weapon]                       # ak47/weapon_rif_ak47
        $folder = Split-Path $model -Parent             # ak47
        $base = Split-Path $model -Leaf                 # weapon_rif_ak47
        $old = $base -replace '^weapon_', ''
        if ($legacyNames.ContainsKey($old)) { $old = $legacyNames[$old] }
        $bodies = [ordered]@{
            "legacy" = "materials/models/weapons/customization/$old/${old}_composite_inputs.vmat_c"
            "new"    = ("weapons/models/$folder/materials/composite_inputs/${base}_composite_inputs.vmat_c" -replace '\\', '/')
        }
        # Knives keep theirs under their own name
        if (-not ($inputs -contains $bodies["new"])) {
            $own = $inputs | Where-Object { $_ -like "weapons/models/$($folder -replace '\\','/')/materials/composite_inputs/*_composite_inputs.vmat_c" } | Select-Object -First 1
            if ($own) { $bodies["new"] = $own }
        }
        $found = [ordered]@{}
        foreach ($body in $bodies.Keys) {
            if (-not ($inputs -contains $bodies[$body])) { continue }
            $text = Read-GameText $bodies[$body]
            if ($text -notmatch '"g_flUvScale1"\s+"([\d.]+)"') { continue }
            $scale = [double]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture)
            if ($text -notmatch '"TextureAmbientOcclusion1"\s+"([^"]+?)_AmbientOcclusion1\.png"') { continue }
            if (Save-Texture ($Matches[1] + ".vtex_c") (Join-Path $Out "${weapon}_$body.png") $MaskSize) { $found[$body] = $scale }
        }
        if ($found.Count -gt 0) { $scales[$weapon] = $found; Write-Host "$weapon $(($found.Keys) -join ', ')" }
    }

    # The shared wear and grunge most finishes use
    $null = Save-Texture "materials/models/weapons/customization/shared/paint_wear_psd_a2abffd8.vtex_c" (Join-Path $Out "paint_wear.png") $SharedSize
    $null = Save-Texture "materials/models/weapons/customization/shared/gun_grunge_psd_f3419fed.vtex_c" (Join-Path $Out "gun_grunge.png") $SharedSize

    $json = $scales | ConvertTo-Json -Depth 3 -Compress
    [IO.File]::WriteAllText((Join-Path $Out "wear.json"), $json, (New-Object Text.UTF8Encoding $false))
    Write-Host "$($scales.Count) weapons written to $((Resolve-Path $Out).Path)"
} finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
