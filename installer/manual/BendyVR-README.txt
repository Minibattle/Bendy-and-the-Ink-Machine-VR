BendyVR - VR mod for Bendy and the Ink Machine (Steam), manual install

Install
  1. Close the game.
  2. Find the game's folder: in Steam, right-click Bendy and the Ink Machine > Manage > Browse local files.
     It's the folder with "Bendy and the Ink Machine.exe" in it.
  3. Copy everything from this zip into that folder (BepInEx, dotnet, winhttp.dll, doorstop_config.ini and
     .doorstop_version). If asked, replace the files that are already there.
  4. Linux only (Proton): in Steam, right-click the game > Properties > General, and set Launch Options to
         WINEDLLOVERRIDES="winhttp=n,b" %command%
  5. Start SteamVR, then launch the game from Steam.
     The first launch takes a minute or two longer while BepInEx prepares itself.

Updates: the mod checks its GitHub releases when the game starts and installs a newer version by itself, used
from the next launch (turn off "Mod Auto-Updater" in the VR settings to stop it).
Uninstall: delete BepInEx, dotnet, winhttp.dll, doorstop_config.ini, .doorstop_version and this file from the game's
folder (and the launch option on Linux). Your saves are not touched.
