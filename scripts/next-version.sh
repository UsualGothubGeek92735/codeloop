#!/usr/bin/env bash
# Print the next semantic release version.
# VERSION is the base; the highest existing semver tag is the floor; an
# already-used version is bumped to the next patch.
set -euo pipefail

base="$(tr -d '[:space:]' < VERSION 2>/dev/null || true)"
[ -n "$base" ] || base="0.1.0"

latest="$(
  git tag --list 'v[0-9]*.[0-9]*.[0-9]*' --sort=-v:refname 2>/dev/null \
    | head -1 | sed 's/^v//' || true
)"

greater() {
  awk -v a="$1" -v b="$2" 'BEGIN {
    n = split(a, x, "."); m = split(b, y, ".");
    for (i = 1; i <= 3; i++) {
      xv = (i <= n && x[i] ~ /^[0-9]+$/) ? x[i] + 0 : 0;
      yv = (i <= m && y[i] ~ /^[0-9]+$/) ? y[i] + 0 : 0;
      if (xv > yv) exit 0;
      if (xv < yv) exit 1;
    }
    exit 1;
  }'
}

pick="$base"
if [ -n "$latest" ] && greater "$latest" "$base"; then
  pick="$latest"
fi

while git rev-parse --quiet --verify "refs/tags/v$pick" >/dev/null 2>&1; do
  IFS=. read -r major minor patch <<< "$pick"
  patch=$((patch + 1))
  pick="$major.$minor.$patch"
done

printf '%s\n' "$pick"
