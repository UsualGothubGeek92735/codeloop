#!/usr/bin/env bash
# Remove the local CodeLoop installation. Use --purge to delete settings too.
set -euo pipefail

INSTALL_DIR="${CODELOOP_INSTALL_DIR:-$HOME/.local/lib/codeloop}"

if [ -x "$INSTALL_DIR/codeloop" ]; then
  exec "$INSTALL_DIR/codeloop" uninstall "$@"
fi

rm -f \
  "$HOME/.local/bin/codeloop" \
  "$HOME/.local/bin/codeloop-desktop" \
  "$HOME/.local/share/applications/codeloop.desktop" \
  "$HOME/Desktop/codeloop.desktop" \
  "$HOME/.local/share/icons/hicolor/scalable/apps/codeloop.svg"
rm -rf "$INSTALL_DIR"

if [ "${1:-}" = "purge" ] || [ "${1:-}" = "--purge" ]; then
  rm -rf "$HOME/.config/codeloop"
  echo "Removed CodeLoop and its settings."
else
  echo "Removed CodeLoop. Settings in ~/.config/codeloop were kept."
fi
