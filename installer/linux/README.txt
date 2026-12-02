BendyVR - VR mod for Bendy and the Ink Machine (Steam), Linux version

Needs: the Steam (Windows) version of the game running through Proton, SteamVR for Linux, and a PC VR headset.

Install
  1. Close the game.
  2. Open a terminal in this folder and run:   ./install.sh
     (or: bash install.sh). It finds the game in your Steam library; if it can't, it asks for the game's folder.
  3. Once only: in Steam, right-click Bendy and the Ink Machine > Properties > General, and set Launch Options to
         WINEDLLOVERRIDES="winhttp=n,b" %command%
     Without it, Proton doesn't load BepInEx and the game starts without the mod.
  4. Start SteamVR, then launch the game from Steam.
     The first launch takes a minute or two longer while BepInEx prepares itself.

Updates: the mod checks its GitHub releases when the game starts and installs a newer version by itself, used
from the next launch (turn off "Mod Auto-Updater" in the VR settings to stop it). Or run install.sh from a newer
installer. Your VR settings are kept either way.
Uninstall: run ./uninstall.sh, and remove the launch option. Your saves are not touched.
