# CodeLoop for VS Code

The companion extension for [CodeLoop](https://github.com/UsualGothubGeek92735/codeloop), the
local AI coding agent powered by Ollama.

## Features

- **CodeLoop chat panel** - ask the agent to build, fix, run or research something without
  leaving VS Code. Output streams into the panel.
- **Terminal** - open the full CodeLoop terminal app.
- **Background jobs** - start a task that keeps running after VS Code closes, and watch its
  status in the CodeLoop activity-bar view.
- **Permissions** - open the CodeLoop management/permission menu.
- **Status bar** - one click to open the chat panel.

## Requirements

- VS Code **1.49 or newer** (the extension only uses APIs available since 1.49)
- CodeLoop installed and available as `codeloop` (or set `codeloop.executable`)
- Ollama running locally with a model installed (`codeloop setup`)

## Settings

| Setting | Default | Description |
|---|---|---|
| `codeloop.executable` | `codeloop` | CodeLoop executable or full path |
| `codeloop.autoApprove` | `false` | Pass `--yes` (auto-approves risky actions) |
| `codeloop.workdir` | first workspace folder | Working directory for tasks |

## Commands

- `CodeLoop: Ask (chat panel)`
- `CodeLoop: Open Terminal`
- `CodeLoop: Run Task in Background`
- `CodeLoop: Refresh Background Jobs`
- `CodeLoop: Manage Permissions`

## Development

```bash
npm run package     # builds codeloop-<version>.vsix
code --install-extension codeloop-*.vsix
```

The extension is packaged automatically on every CodeLoop release and attached to the GitHub
release as a `.vsix` file.
