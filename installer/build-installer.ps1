# Builds the release files in installer\ (X.Y is VRUpdater.Version):
#   Bendy VR Windows X.Y - Automated Installer.zip   full install for Windows (Install.cmd)
#   Bendy VR Linux X.Y - Automated Installer.zip     full install for Linux, Steam with Proton (install.sh)
#   Bendy VR X.Y - Manual Install.zip                the files alone, to drop into the game folder by hand
#   Update-Files.zip                                 what the mod's auto-updater downloads from a GitHub release and
#                                                    unpacks into the game folder: the mod's plugin folder only
# Each installer holds BepInEx 6 (IL2CPP) as installed in the game folder, plus the mod as last built and deployed
# there (BepInEx\plugins\BendyVR: BendyVR.dll, openvr_api.dll). Run after `dotnet build -c Release`.
# Machine-specific folders (interop, cache, logs, settings) are left out.
param([string]$GameDir = "E:\SteamLibrary\steamapps\common\Bendy and the Ink Machine")
$ErrorActionPreference = "Stop"
$version = [regex]::Match((Get-Content (Join-Path $PSScriptRoot "..\src\VRUpdater.cs") -Raw), 'Version = "([^"]+)"').Groups[1].Value
if (-not $version) { throw "No version found in src\VRUpdater.cs." }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$here = $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ("BendyVR-installer-" + [Guid]::NewGuid().ToString("N"))
$payload = Join-Path $stage "payload"
New-Item -ItemType Directory -Force (Join-Path $payload "BepInEx\config"), (Join-Path $payload "BepInEx\plugins"), (Join-Path $payload "BepInEx\patchers") | Out-Null

foreach ($f in "winhttp.dll", "doorstop_config.ini", ".doorstop_version") { Copy-Item -LiteralPath (Join-Path $GameDir $f) $payload }
Copy-Item -Recurse (Join-Path $GameDir "dotnet") $payload
Copy-Item -Recurse (Join-Path $GameDir "BepInEx\core"), (Join-Path $GameDir "BepInEx\unity-libs") (Join-Path $payload "BepInEx")
Copy-Item -Recurse (Join-Path $GameDir "BepInEx\plugins\BendyVR") (Join-Path $payload "BepInEx\plugins")
Copy-Item (Join-Path $GameDir "BepInEx\config\BepInEx.cfg") (Join-Path $payload "BepInEx\config")

$need = "BendyVR.dll", "openvr_api.dll"
foreach ($n in $need) { if (-not (Test-Path (Join-Path $payload "BepInEx\plugins\BendyVR\$n"))) { throw "$n is missing from the game's plugin folder: build the mod first." } }

# A zip with forward slashes in its paths (Linux tools need them), optionally marking some files runnable.
function New-Zip([string]$zip, [object[]]$entries, [string[]]$runnable = @()) {
    if (Test-Path $zip) { Remove-Item $zip }
    $fs = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
    $za = New-Object IO.Compression.ZipArchive($fs, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($e in $entries) {
            $src = $e[0]; $dst = $e[1]
            $files = if (Test-Path $src -PathType Container) { Get-ChildItem $src -Recurse -File -Force } else { @(Get-Item -LiteralPath $src -Force) }
            foreach ($f in $files) {
                $rel = if (Test-Path $src -PathType Container) { $dst + "/" + $f.FullName.Substring((Resolve-Path $src).Path.Length).TrimStart('\').Replace('\', '/') } else { $dst }
                $ze = $za.CreateEntry($rel, [IO.Compression.CompressionLevel]::Optimal)
                $mode = if ($runnable -contains $rel) { 0x81ED } else { 0x81A4 } # rwxr-xr-x / rw-r--r--
                $ze.ExternalAttributes = $mode -shl 16
                $ze.LastWriteTime = $f.LastWriteTime
                $out = $ze.Open(); $in = [IO.File]::OpenRead($f.FullName)
                try { $in.CopyTo($out) } finally { $in.Dispose(); $out.Dispose() }
            }
        }
    }
    finally { $za.Dispose(); $fs.Dispose() }
    "{0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB)
}

New-Zip (Join-Path $here "Bendy VR Windows $version - Automated Installer.zip") @(
    @((Join-Path $here "Install.cmd"), "BendyVR/Install.cmd"),
    @((Join-Path $here "Uninstall.cmd"), "BendyVR/Uninstall.cmd"),
    @((Join-Path $here "README.txt"), "BendyVR/README.txt"),
    @((Join-Path $here "install.ps1"), "BendyVR/files/install.ps1"),
    @($payload, "BendyVR/files/payload"))

$linux = Join-Path $here "linux"
New-Zip (Join-Path $here "Bendy VR Linux $version - Automated Installer.zip") @(
    @((Join-Path $linux "install.sh"), "BendyVR/install.sh"),
    @((Join-Path $linux "uninstall.sh"), "BendyVR/uninstall.sh"),
    @((Join-Path $linux "README.txt"), "BendyVR/README.txt"),
    @($payload, "BendyVR/files/payload")) @("BendyVR/install.sh", "BendyVR/uninstall.sh")

# The manual install: the files as they go in the game folder, at the top of the zip.
$manual = @(, @((Join-Path $here "manual\BendyVR-README.txt"), "BendyVR-README.txt"))
foreach ($item in Get-ChildItem -Force $payload) { $manual += , @($item.FullName, $item.Name) }
New-Zip (Join-Path $here "Bendy VR $version - Manual Install.zip") $manual

# Update-Files.zip: paths from the game folder, so the updater puts each file where it belongs. No settings.
New-Zip (Join-Path $here "Update-Files.zip") @(, @((Join-Path $payload "BepInEx\plugins\BendyVR"), "BepInEx/plugins/BendyVR"))
Remove-Item -Recurse -Force $stage
