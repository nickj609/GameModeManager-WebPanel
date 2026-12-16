# Makes src/GmmPanel/Data/skinfloats.json: the wear each finish can have in the game (its min and max float), from ByMykel's
# CSGO-API (MIT), keyed "<item definition index>:<paint index>" like WeaponPaints. Only finishes that can't span 0 to 1 are
# listed. Run it again after a CS2 update adds skins, from the repository's root: powershell -File tools/skinfloats.ps1
$ErrorActionPreference = "Stop"
$skins = Invoke-RestMethod "https://raw.githubusercontent.com/ByMykel/CSGO-API/main/public/api/en/skins.json"
$ranges = [ordered]@{}
foreach ($skin in $skins | Sort-Object { [int]$_.weapon.weapon_id }, { [int]$_.paint_index }) {
    if ($null -eq $skin.weapon.weapon_id -or -not $skin.paint_index -or $null -eq $skin.min_float -or $null -eq $skin.max_float) { continue }
    $min = [double]$skin.min_float; $max = [double]$skin.max_float
    if ($min -le 0 -and $max -ge 1) { continue }
    $ranges["$($skin.weapon.weapon_id):$($skin.paint_index)"] = @($min, $max)
}
$json = "{`n" + (($ranges.GetEnumerator() | ForEach-Object {
    '  "{0}": [{1}, {2}]' -f $_.Key, $_.Value[0].ToString([Globalization.CultureInfo]::InvariantCulture), $_.Value[1].ToString([Globalization.CultureInfo]::InvariantCulture)
}) -join ",`n") + "`n}`n"
[IO.File]::WriteAllText((Join-Path $PSScriptRoot "..\src\GmmPanel\Data\skinfloats.json"), $json, (New-Object Text.UTF8Encoding $false))
"$($ranges.Count) finishes with a narrower range"
