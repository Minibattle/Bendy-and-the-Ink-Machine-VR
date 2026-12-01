# BendyVR installer: puts BepInEx 6 (IL2CPP) and the BendyVR mod into Bendy and the Ink Machine's folder.
param([string]$GameDir = "", [switch]$Uninstall)
$ErrorActionPreference = "Stop"
$payload = Join-Path $PSScriptRoot "payload"
$exeName = "Bendy and the Ink Machine.exe"

function Find-Game {
    $roots = @()
    foreach ($key in "HKCU:\Software\Valve\Steam", "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam") {
        try {
            $p = (Get-ItemProperty $key -ErrorAction Stop)
            if ($p.SteamPath) { $roots += $p.SteamPath }
            if ($p.InstallPath) { $roots += $p.InstallPath }
        } catch { }
    }
    $libs = @()
    foreach ($r in ($roots | Select-Object -Unique)) {
        $libs += $r
        $vdf = Join-Path $r "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            foreach ($m in [regex]::Matches((Get-Content $vdf -Raw), '"path"\s+"([^"]+)"')) { $libs += $m.Groups[1].Value -replace '\\', '\' }
        }
    }
    foreach ($l in ($libs | Select-Object -Unique)) {
        $d = Join-Path $l "steamapps\common\Bendy and the Ink Machine"
        if (Test-Path (Join-Path $d $exeName)) { return (Resolve-Path $d).Path }
    }
    return $null
}

if (-not $GameDir) { $GameDir = Find-Game }
if (-not $GameDir -or -not (Test-Path (Join-Path $GameDir $exeName))) {
    Write-Host "Couldn't find Bendy and the Ink Machine through Steam."
    $GameDir = (Read-Host "Paste the game's folder (the one with '$exeName')").Trim('"', ' ')
    if (-not (Test-Path (Join-Path $GameDir $exeName))) { Write-Host "That folder doesn't have $exeName. Nothing was changed."; exit 1 }
}
Write-Host "Game folder: $GameDir"

if (Get-Process -Name "Bendy and the Ink Machine" -ErrorAction SilentlyContinue) {
    Write-Host "The game is running. Close it and run this again."; exit 1
}

if ($Uninstall) {
    $sure = Read-Host "Remove BendyVR and BepInEx (including the mod's settings) from this folder? Your saves are not touched. [y/N]"
    if ($sure -notmatch '^[yY]') { Write-Host "Nothing was changed."; exit 0 }
    foreach ($item in "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "dotnet", "BepInEx") {
        $p = Join-Path $GameDir $item
        if (Test-Path $p) { Remove-Item $p -Recurse -Force; Write-Host "Removed $item" }
    }
    Write-Host "BendyVR is uninstalled."
    exit 0
}

if (Test-Path (Join-Path $GameDir "MelonLoader")) {
    Write-Host "Note: an old MelonLoader install is in this folder (MelonLoader\, version.dll). BendyVR now uses BepInEx;"
    Write-Host "      if the game misbehaves, remove MelonLoader (or verify the game's files in Steam) and install again."
}

# The game's own files are never replaced; the mod's settings (BepInEx\config\BendyVR.cfg) are kept on an update.
Copy-Item (Join-Path $payload "*") $GameDir -Recurse -Force
Write-Host ""
Write-Host "BendyVR is installed."
Write-Host "Start SteamVR, then launch the game from Steam. The first launch takes a minute or two longer while BepInEx prepares itself."
