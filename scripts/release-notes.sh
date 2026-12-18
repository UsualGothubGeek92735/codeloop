#!/usr/bin/env bash
# Generate detailed release notes from the commits since the previous release tag.
set -euo pipefail

run_number="${1:-0.1.0}"
tag="v${run_number}"
repo_url="https://github.com/UsualGothubGeek92735/scriptgpt"

previous_tag="$(git describe --tags --abbrev=0 2>/dev/null || true)"
if [ -n "${previous_tag}" ]; then
  range="${previous_tag}..HEAD"
  compare="${repo_url}/compare/${previous_tag}...${tag}"
else
  range="HEAD"
  compare=""
fi

notes="$(
  git log "${range}" --no-merges --pretty=format:'- **%s**%n%b' \
    | awk 'NF { if ($0 ~ /^- /) print; else print "  " $0 }'
)"
if [ -z "${notes}" ]; then
  notes="- Maintenance release."
fi

cat <<EOF
## ScriptGPT ${tag}

Local AI coding agent powered by Ollama.

### What's new

${notes}

### Downloads

| Platform | Executable | Archive |
|---|---|---|
| Linux x86_64 | \`scriptgpt-linux-x86_64\` | \`scriptgpt-linux-x86_64.tar.gz\` |
| Linux arm64 | \`scriptgpt-linux-arm64\` | \`scriptgpt-linux-arm64.tar.gz\` |
| macOS arm64 | \`scriptgpt-macos-arm64\` | \`scriptgpt-macos-arm64.tar.gz\` |
| Windows x86_64 | \`scriptgpt-windows-x86_64.exe\` | \`scriptgpt-windows-x86_64.zip\` |
| Source code | | \`scriptgpt-source.tar.gz\` |

Each archive contains a single self-contained executable - no separate \`.dll\` files and no
.NET install required. On macOS/Linux prefer the archive (it preserves the executable bit)
or run \`chmod +x\` on the bare executable after downloading.

### VS Code extension

The ScriptGPT extension is attached as a \`.vsix\` asset:

\`\`\`bash
code --install-extension scriptgpt-<version>.vsix
\`\`\`

It is also embedded in the app: \`scriptgpt install-extension\` (or \`scriptgpt setup\`) installs it
automatically when VS Code is present.

### Upgrade

\`\`\`bash
scriptgpt manage    # Update, Repair/patch or Delete
\`\`\`

${compare:+Full diff: ${compare}}
EOF
