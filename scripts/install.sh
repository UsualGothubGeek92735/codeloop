#!/usr/bin/env bash
# Build and install ScriptGPT locally (launchers, desktop entry and VS Code extension).
set -euo pipefail
cd "$(dirname "$0")/.."

INSTALL_DIR="${SCRIPTGPT_INSTALL_DIR:-$HOME/.local/lib/scriptgpt}"

DOTNET="${DOTNET:-}"
if [ -z "$DOTNET" ]; then
  if command -v dotnet >/dev/null 2>&1; then
    DOTNET="$(command -v dotnet)"
  elif [ -x "$HOME/.dotnet/dotnet" ]; then
    DOTNET="$HOME/.dotnet/dotnet"
  else
    echo "dotnet was not found. Download a prebuilt release instead:" >&2
    echo "  https://github.com/UsualGothubGeek92735/scriptgpt/releases" >&2
    exit 1
  fi
fi

# Package the VS Code extension when npm is available, so it is embedded.
if command -v npm >/dev/null 2>&1 && [ -d vscode-extension ]; then
  (cd vscode-extension && npx --yes @vscode/vsce package --no-dependencies >/dev/null 2>&1 || true)
  vsix="$(ls -t vscode-extension/*.vsix 2>/dev/null | head -1 || true)"
  if [ -n "$vsix" ]; then
    mkdir -p src/ScriptGPT/Resources
    cp "$vsix" src/ScriptGPT/Resources/scriptgpt.vsix
  fi
fi

mkdir -p "$INSTALL_DIR"
echo "Publishing ScriptGPT to $INSTALL_DIR ..."
"$DOTNET" publish src/ScriptGPT/ScriptGPT.csproj -c Release -o "$INSTALL_DIR" \
  -p:DebugType=None -p:DebugSymbols=false -v quiet

exec "$INSTALL_DIR/scriptgpt" install
