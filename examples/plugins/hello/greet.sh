#!/usr/bin/env bash
set -euo pipefail
input="$(cat)"
name="$(printf '%s' "$input" | sed -n 's/.*"name"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p')"
echo "Hello, ${name:-world}! (from the hello plugin)"
