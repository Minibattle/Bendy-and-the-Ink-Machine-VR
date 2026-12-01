#!/usr/bin/env bash
# Removes BendyVR and BepInEx from Bendy and the Ink Machine's folder. Saves are not touched.
exec "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/install.sh" --uninstall "$@"
