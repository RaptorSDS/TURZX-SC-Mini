# Downloads every Star Citizen vehicle from the Star Citizen Wiki API (api.star-citizen.wiki) and writes
# ships\ship-kinds.json: game class name -> picture kind (fighter, heavy, ...).
# SC Mini looks the current ship up there first, so every ship gets the right picture.
# Run again after a patch with new ships:  pwsh -File ships\update-ship-kinds.ps1
param([string]$Out = (Join-Path $PSScriptRoot 'ship-kinds.json'))
$ErrorActionPreference = 'Stop'

$vehicles = @()
$page = 1
do {
    $r = Invoke-RestMethod "https://api.star-citizen.wiki/api/vehicles?page[size]=100&page[number]=$page" -TimeoutSec 60
    $vehicles += $r.data
    $page++
} while ($page -le $r.meta.last_page)

function Get-Kind($v) {
    $role = "$($v.role)"; $name = "$($v.name)"; $class = "$($v.class_name)"; $size = [int]$v.size_class
    if ($v.is_gravlev) { return 'bike' }
    if ($v.is_vehicle) { if ($role -match 'Tank|Anti-Air|Anti-Vehicle') { return 'tank' } else { return 'ground' } }
    if ($name -match '\bHull [A-E]\b') { return 'hull' }
    # Xi'an makers: Aopoa (XNAA) and Gatac (GAMA).
    if ($v.manufacturer.code -in 'XNAA', 'GAMA' -or $class -match '^XIAN_') { return 'xian' }
    if ($v.manufacturer.code -eq 'VNCL' -or $name -match '\b(Glaive|Blade|Scythe)\b') { return 'vanduul' }
    if ($role -match 'Medical') { return 'medical' }
    if ($name -match 'Retaliator') { return 'bomber' }
    if ($role -match 'Mining') { return 'mining' }
    if ($role -match 'Salvage') { return 'salvage' }
    if ($role -match 'Bomber') { return 'bomber' }
    if ($role -match 'Dropship' -or ($role -match 'Gunship' -and $role -notmatch 'Freight' -and $size -le 4)) { return 'dropship' }
    if ($role -match '^Starter') { return 'starter' }
    if ($role -match 'Corvette|Frigate|Destroyer|Carrier') { return 'capital' }
    if ($role -match 'Touring|Expedition') { return 'explorer' }
    if ($size -ge 5 -or $role -match 'Corvette|Frigate|Destroyer|Carrier') { return 'large' }
    if ($role -match 'Freight') { return 'freighter' }
    if ($name -match 'Hornet' -or $role -match 'Medium Fighter|Heavy Fighter|Stealth Fighter') { return 'heavy' }
    if ($role -match 'Light Fighter|Interceptor|Racing|Snub|^Combat$' -or $size -le 1) { return 'fighter' }
    # Small combat ships with other jobs (interdiction, EMP, scouting): fighters, not freighters.
    if ($v.career -eq 'Combat') { return 'heavy' }
    if ($size -le 2) { return 'fighter' }
    return 'freighter'
}

$map = [ordered]@{}
foreach ($v in $vehicles | Sort-Object class_name) {
    if (-not $v.class_name) { continue }
    $map[$v.class_name] = Get-Kind $v
}
# Display names too, for when the game only reports the name.
$names = [ordered]@{}
foreach ($v in $vehicles | Sort-Object name) {
    if ($v.name -and -not $names.Contains($v.name)) { $names[$v.name] = Get-Kind $v }
}
[ordered]@{
    source  = 'api.star-citizen.wiki'
    version = ($vehicles | Select-Object -First 1).version
    classes = $map
    names   = $names
} | ConvertTo-Json -Depth 3 | Set-Content $Out -Encoding utf8
Write-Output "$($map.Count) classes, $($names.Count) names -> $Out"
$map.Values | Group-Object | Sort-Object Count -Descending | ForEach-Object { "{0,-10} {1}" -f $_.Name, $_.Count }
