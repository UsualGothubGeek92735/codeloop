#!/usr/bin/env bash
# Remove the local ScriptGPT installation. Use --purge to delete settings too.
set -euo pipefail

INSTALL_DIR="${SCRIPTGPT_INSTALL_DIR:-$HOME/.local/lib/scriptgpt}"

if [ -x "$INSTALL_DIR/scriptgpt" ]; then
  exec "$INSTALL_DIR/scriptgpt" uninstall "$@"
fi

rm -f \
  "$HOME/.local/bin/scriptgpt" \
  "$HOME/.local/bin/scriptgpt-desktop" \
  "$HOME/.local/share/applications/scriptgpt.desktop" \
  "$HOME/Desktop/scriptgpt.desktop" \
  "$HOME/.local/share/icons/hicolor/scalable/apps/scriptgpt.svg"
rm -rf "$INSTALL_DIR"

if [ "${1:-}" = "purge" ] || [ "${1:-}" = "--purge" ]; then
  rm -rf "$HOME/.config/scriptgpt"
  echo "Removed ScriptGPT and its settings."
else
  echo "Removed ScriptGPT. Settings in ~/.config/scriptgpt were kept."
fi
