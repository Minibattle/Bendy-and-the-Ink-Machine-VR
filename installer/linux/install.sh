#!/usr/bin/env bash
# BendyVR installer for Linux (Steam with Proton): puts BepInEx 6 (IL2CPP) and the BendyVR mod into
# Bendy and the Ink Machine's folder. Usage: ./install.sh [game folder]   or   ./install.sh --uninstall [game folder]
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
payload="$here/files/payload"
exe="Bendy and the Ink Machine.exe"
launch='WINEDLLOVERRIDES="winhttp=n,b" %command%'

uninstall=0
game=""
for a in "$@"; do
    case "$a" in
        --uninstall|-u) uninstall=1 ;;
        *) game="$a" ;;
    esac
done

find_game() {
    local roots=(
        "$HOME/.steam/steam"
        "$HOME/.steam/root"
        "$HOME/.local/share/Steam"
        "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"
        "$HOME/snap/steam/common/.local/share/Steam"
    )
    local libs=() r vdf p d
    for r in "${roots[@]}"; do
        [ -d "$r" ] || continue
        libs+=("$r")
        vdf="$r/steamapps/libraryfolders.vdf"
        if [ -f "$vdf" ]; then
            while IFS= read -r p; do libs+=("$p"); done < <(sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$vdf")
        fi
    done
    for r in "${libs[@]}"; do
        d="$r/steamapps/common/Bendy and the Ink Machine"
        if [ -f "$d/$exe" ]; then (cd "$d" && pwd); return 0; fi
    done
    return 1
}

if [ -z "$game" ]; then game="$(find_game || true)"; fi
if [ -z "$game" ] || [ ! -f "$game/$exe" ]; then
    echo "Couldn't find Bendy and the Ink Machine through Steam."
    read -r -p "Paste the game's folder (the one with '$exe'): " game
    game="${game%\"}"; game="${game#\"}"; game="${game%\'}"; game="${game#\'}"
    if [ ! -f "$game/$exe" ]; then echo "That folder doesn't have $exe. Nothing was changed."; exit 1; fi
fi
echo "Game folder: $game"

if pgrep -f "Bendy and the Ink Machine.exe" >/dev/null 2>&1; then
    echo "The game is running. Close it and run this again."; exit 1
fi

if [ "$uninstall" = 1 ]; then
    read -r -p "Remove BendyVR and BepInEx (including the mod's settings) from this folder? Your saves are not touched. [y/N] " sure
    case "$sure" in [yY]*) ;; *) echo "Nothing was changed."; exit 0 ;; esac
    for item in winhttp.dll doorstop_config.ini .doorstop_version dotnet BepInEx; do
        if [ -e "$game/$item" ]; then rm -rf "${game:?}/$item"; echo "Removed $item"; fi
    done
    echo "BendyVR is uninstalled. You can also remove the launch option from the game's Steam properties:"
    echo "    $launch"
    exit 0
fi

# The game's own files are never replaced; the mod's settings (BepInEx/config/BendyVR) are kept on an update.
cp -rf "$payload/." "$game/"
echo ""
echo "BendyVR is installed."
echo ""
echo "One more step, once: in Steam, right-click Bendy and the Ink Machine > Properties > General, and put this"
echo "in Launch Options (it lets Proton load BepInEx):"
echo ""
echo "    $launch"
echo ""
echo "Then start SteamVR and launch the game from Steam. The first launch takes a minute or two longer while"
echo "BepInEx prepares itself."
