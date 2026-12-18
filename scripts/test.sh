#!/usr/bin/env bash
# Run the ScriptGPT test suite.
set -euo pipefail
cd "$(dirname "$0")/.."

DOTNET="${DOTNET:-}"
if [ -z "$DOTNET" ]; then
  if command -v dotnet >/dev/null 2>&1; then
    DOTNET="$(command -v dotnet)"
  elif [ -x "$HOME/.dotnet/dotnet" ]; then
    DOTNET="$HOME/.dotnet/dotnet"
  else
    echo "dotnet was not found. Install the .NET 10 SDK from https://dot.net" >&2
    exit 1
  fi
fi

exec "$DOTNET" run --project tests/ScriptGPT.Tests/ScriptGPT.Tests.csproj -c Release
