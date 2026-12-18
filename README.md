# CodeLoop

A local AI agent for coding, computers, SSH and the web - powered by [Ollama](https://ollama.com), written in C#.

CodeLoop runs on your machine, talks to a local Ollama model, and can actually do things:
run commands, read and edit files, log into remote machines over SSH, copy files between
computers, search the web, drive a browser, and talk to serial hardware. Before it sends you
an answer it reviews its own draft, fixes the problems it finds, and repeats until the review
is clean.

It is a .NET app that ships as a self-contained executable for **Windows, macOS and Linux**.

## Features

- **Local models via Ollama** - no cloud API keys required.
- **Hardware-aware setup** - detects CPU, RAM, GPU/VRAM (NVIDIA, AMD, Apple Silicon) and picks
  the best Qwen2.5-Coder model that fits. Installs Ollama for you if it is missing.
- **Automatic SSH setup** - `codeloop setup` creates `~/.ssh`, generates an Ed25519 key if you
  have none, writes a starter SSH config, loads the key into ssh-agent when possible, copies
  the public key to your clipboard, and can install it on a remote host.
- **Coding tools** - read, write, edit, list and delete files; run shell commands; grep the codebase.
- **Visible reasoning** - each step shows the agent's thought before it acts.
- **Risk-based approvals** - SSH commands and file transfers are not blanket-confirmed;
  ordinary commands run directly and only risky ones (deletes, sudo, disk writes, package
  installs, service changes, ...) ask for approval.
- **Error recovery** - failed tools feed the error and a repair hint back to the agent, and
  the self-review rejects answers that claim work which was never verified.
- **Background jobs** - start a task that keeps running after the app closes, then inspect
  its log and result later (`codeloop bg`, `codeloop jobs`).
- **Editor integration** - files the AI writes open in VS Code (or another detected editor);
  setup offers to install VS Code when none is present.
- **VS Code extension** - chat panel, terminal, background-jobs view and permission commands,
  packaged as a `.vsix` in every release.
- **SSH** - run commands remotely and upload/download files with SCP. Hosts can be
  `~/.ssh/config` aliases, `user@host` or `host:port`.
- **Web** - DuckDuckGo search and readable web-page fetching.
- **Browser automation** - open pages, click, type, wait, take screenshots, using your
  installed Chrome/Edge/Chromium through the DevTools protocol (no browser download).
- **Desktop app** - `codeloop --desktop` opens a native GTK chat window on Linux (sidebar,
  transcript, composer, approval dialogs) - no browser and no terminal. The launcher checks
  Ollama and the model first, then opens the AI app.
- **AI cursor and desktop control** - a session-coloured cursor marks the AI's actions in the
  app and in the automation browser, and the agent can inspect the screen and move, click,
  type or press keys on X11 desktops (Wayland blocks global input injection).
- **Hardware** - list serial ports and talk to Arduino/ESP32/Pico-style devices.
- **Self-installing** - on first launch CodeLoop creates its launchers/desktop entry and
  installs the embedded VS Code extension when VS Code is present, with no extra commands.
- **Permission engine + companion app** - control exactly which tools may run, confirm risky
  actions, restrict folders and SSH hosts, or switch to read-only mode with the
  [CodeLoop Companion](https://github.com/UsualGothubGeek92735/codeloop-companion).
- **App management** - update from source, repair launchers/shortcuts, or uninstall CodeLoop
  from its own menu (`codeloop manage` or the desktop app's Manage panel).
- **Audit log** - every tool call is recorded with its decision and result preview.
- **Project-aware** - reads `CODELOOP.md` or `AGENTS.md` from the working directory and follows it.
- **Voice chat** - hands-free chat with a configurable wake word, using local speech-to-text
  and text-to-speech backends.
- **Self-review loop** - a strict reviewer pass checks the final answer against the task and
  the tool observations, lists concrete issues, and forces fixes before the message is shown.
- **Cross-platform** - Windows, macOS and Linux, with self-contained archives in Releases.
- **Multi-shell** - `cmd`, PowerShell and `pwsh` on Windows; `sh`, `bash` and `zsh` on macOS/Linux.
- **Many Linux distros** - apt, dnf, yum, pacman, zypper, apk, xbps and emerge are supported for
  tool installs; SSH service setup works with systemd, OpenRC and classic init scripts.

## Requirements

- [Ollama](https://ollama.com) - `codeloop setup` installs it if missing
- A model, for example `qwen2.5-coder:7b` - setup pulls the best one for your hardware
- Chrome, Edge, Brave or Chromium for the desktop app window and browser automation
- .NET 10 SDK only if you build from source

## Ollama

CodeLoop uses a **local** Ollama server at `http://localhost:11434` and never sends model
traffic to the cloud. If Ollama is installed but not running, CodeLoop starts it automatically
when the app, desktop UI or a background job connects. If the configured model is missing it
switches to an installed model.

To keep Ollama available across reboots, enable its service
(`sudo systemctl enable --now ollama` on Linux). CodeLoop cannot keep it online if Ollama is
uninstalled or crashes.

## Startup checks

Opening CodeLoop runs the safe setup steps automatically: repairs launchers and desktop
entries, keeps the embedded VS Code extension current, verifies SSH key/config/agent, starts
Ollama, and chooses an available model. Steps that need administrator rights or download
system packages still go through `codeloop setup`.

Linux tool installs support **apt, dnf, yum, pacman, zypper, apk, xbps and emerge**. SSH service
management supports **systemd, OpenRC and classic init scripts**. The shell tool offers
**cmd, PowerShell and pwsh** on Windows and **sh, bash or zsh** on macOS/Linux.

## Install

### Prebuilt executable (recommended)

Download the archive for your OS from the **Releases** section of this repository:

| Platform | Asset |
|---|---|
| Windows x86_64 | `codeloop-windows-x86_64.exe` or `codeloop-windows-x86_64.zip` |
| Linux x86_64 | `codeloop-linux-x86_64` or `codeloop-linux-x86_64.tar.gz` |
| Linux arm64 | `codeloop-linux-arm64` or `codeloop-linux-arm64.tar.gz` |
| macOS arm64 | `codeloop-macos-arm64` or `codeloop-macos-arm64.tar.gz` |
| Source code | `codeloop-source.tar.gz` |

Each archive contains a single self-contained executable, so there are no loose `.dll` files
and no .NET install is needed. On macOS/Linux use the archive (it keeps the executable bit)
or run `chmod +x` on the downloaded binary.

Extract it and run `codeloop` (`codeloop.exe` on Windows), then:

```bash
codeloop setup
```

`setup` prepares SSH, installs Ollama if necessary, starts it, checks your hardware, pulls the
best model, offers to install VS Code if needed, installs the CodeLoop VS Code extension when
VS Code is present, and saves the configuration.

### From source

```bash
git clone https://github.com/UsualGothubGeek92735/codeloop
cd codeloop
dotnet build src/CodeLoop/CodeLoop.csproj
dotnet run --project src/CodeLoop/CodeLoop.csproj -- setup
```

## Quick start

```bash
codeloop setup      # SSH + Ollama + best model for this machine
codeloop --desktop  # modern desktop window
codeloop            # terminal session
codeloop "create a C# script that renames every .jpg to .png and run it"
```

One-shot tasks can also be scripted:

```bash
codeloop --yes "run the test suite and fix any failures"
```

`--yes` auto-approves prompts and risky actions. Without it, normal shell and SSH commands
run directly; risky commands (deletes, `sudo`, package installs, disk writes, service changes,
...) ask for approval, as do hardware writes and explicit file deletions.

## Commands

| Command | What it does |
|---|---|
| `codeloop` | Interactive chat/agent session |
| `codeloop launch` | Check Ollama and the model, then open the AI app |
| `codeloop --desktop` | Open the desktop app (native window on Linux) |
| `codeloop "<task>"` | Run one task and exit |
| `codeloop setup` | Set up SSH, install/start Ollama, pull the best model, save config |
| `codeloop doctor` | Show hardware, model recommendation, Ollama/SSH/browser status |
| `codeloop models` | List installed Ollama models |
| `codeloop permissions [profile]` | Show the permission policy or apply `readonly`, `safe`, `standard`, `full` |
| `codeloop audit [count]` | Show recent tool calls from the audit log |
| `codeloop manage` | Update, repair/patch or delete the installation |
| `codeloop bg "<task>"` | Run a task in the background (survives app exit) |
| `codeloop jobs [id]` | List background jobs or show one job's log and result |
| `codeloop voice` | Voice chat (wake word starts a new conversation) |
| `codeloop voice-debug` | Show microphone and speech-tool status |
| `codeloop ssh-setup [user@host]` | Set up SSH keys/config/agent; optionally install the key on a host |
| `codeloop browser-install` | Check the browser used for automation |
| `codeloop web-debug [url]` | Test web fetching and browser control end to end |
| `codeloop install-extension` | Install the bundled CodeLoop VS Code extension |

In the interactive session: `/help`, `/models`, `/model <name>`, `/permissions`, `/audit`,
`/manage`, `/bg <task>`, `/jobs`, `/voice`, `/voice-debug`, `/clear`, `/exit`.

Desktop options: `--desktop-port <n>` picks the local port, `--no-browser` starts the UI
server without opening a window, and `--headful` shows the browser used by browser tools.

## Prompt commands

Type these as a task in the terminal, desktop app, web UI or a background job - CodeLoop
expands them into a detailed job for the agent:

| Command | What it does |
|---|---|
| `/debug [focus]` | Find real bugs, potential bugs and blockers, fix them and re-run tests |
| `/ssh-debug [host]` | Diagnose SSH client/key/config/agent/server and connectivity, then repair |
| `/test` | Run the test suite and fix every failure |
| `/review` | Review the current changes for bugs and regressions |
| `/security` | Security review of the project |
| `/optimize` | Find and fix real performance problems |
| `/explain <thing>` | Explain code, a file or a concept |
| `/install <tool>` | Install a development tool on this machine |
| `/scan` | Scan this machine for available languages, tools and package managers |

Unknown slash commands are passed to the AI unchanged.

## Desktop app

`codeloop --desktop` opens CodeLoop in its own window:

- **Linux**: a native GTK chat window with a sidebar (model, profile, permissions, audit, SSH,
  app management), a styled chat transcript with user/assistant bubbles and tool activity,
  a composer, a live status spinner and approval dialogs. No browser, no terminal.
- **Linux fallback**: a terminal window, never a browser.
- **Other platforms**: the local web app on `127.0.0.1` in a Chromium-based browser when no
  native window host exists.

The launcher checks the Ollama server and the model before opening the app. If the
configured model is installed it goes straight in; if another model is installed it uses
that one; if none are installed it offers to download the best model for your hardware.

It gives you:

- the full agent chat with tool calls, observations and self-review rounds,
- approval prompts before dangerous actions,
- permission and audit-log views (`/permissions`, `/audit`),
- a live model switcher, chat search, a stop button and Markdown export,
- keyboard shortcuts: `Ctrl+N` new chat, `Ctrl+F` search, `Ctrl+Q` quit,
- app management (`/manage`) for update, repair and delete,
- a quit button or `/exit` that stops the app, plus `--desktop-port` / `--no-browser` for the
  local-server mode.

The desktop shortcut installed on this machine launches it directly.

The UI is served by ASP.NET Core (part of the .NET shared framework) and talks to the same
agent engine as the terminal app.

## Tools the agent can use

| Tool | Purpose |
|---|---|
| `run_shell` | Run a command (shell=cmd/powershell/pwsh on Windows, sh/bash/zsh elsewhere); risky commands need approval |
| `read_file`, `write_file`, `edit_file`, `list_dir`, `make_dir`, `delete_path` | Work with files |
| `search_files` | Grep file contents with a regex |
| `scan_environment` | Detect installed languages, runtimes, developer tools and package managers |
| `install_tool` | Install a missing development tool (asks for approval) |
| `ssh_status`, `app_status` | Diagnose SSH or the CodeLoop installation from inside the agent |
| `ssh_exec` | Run a command on a remote computer (risky commands need approval) |
| `ssh_send_file`, `ssh_download_file` | Copy files between computers over SCP |
| `web_search`, `web_fetch` | Search the web and read pages |
| `browser_open`, `browser_snapshot`, `browser_click`, `browser_type`, `browser_wait`, `browser_screenshot`, `browser_close` | Drive a browser |
| `serial_list`, `serial_send` | Talk to hardware over serial |
| `screen_info`, `screen_move`, `screen_click`, `screen_type`, `screen_key` | Inspect and control the desktop pointer/keyboard (X11) |

## SSH setup

`codeloop setup` (and `codeloop ssh-setup`) will:

1. verify the OpenSSH client is installed (and offer to install it if not),
2. create `~/.ssh` with the right permissions,
3. generate `~/.ssh/id_ed25519` with `ssh-keygen` if no key exists,
4. create a starter `~/.ssh/config` if you do not have one,
5. check ssh-agent, add the key when it is active, and tell you how to start it otherwise,
6. check whether the SSH server (`sshd`/Remote Login/Windows OpenSSH Server) is installed,
   active and enabled - and offer to enable and start it (sudo/admin required; `--yes`
   answers the prompt for you),
7. print and copy your public key,
8. with `codeloop ssh-setup user@host`, install the key on that host using `ssh-copy-id`.

`codeloop doctor` shows the same SSH status without changing anything.

CodeLoop reads your normal `~/.ssh/config` for host aliases:

```
Host myserver
    HostName 192.168.1.50
    User alice
    Port 22
    IdentityFile ~/.ssh/id_ed25519
```

Then ask: *"ssh into myserver and show me the disk usage"*.

For password auth, set the password in an environment variable (it is never put in the model
context):

```bash
export CODELOOP_SSH_PASSWORD="..."
```

Hosts can also be given directly: `alice@192.168.1.50:2222`.

## Configuration

`~/.config/codeloop/config.json` (Linux/macOS) or `%APPDATA%\codeloop\config.json` (Windows):

```json
{
  "model": "qwen2.5-coder:7b",
  "ollamaUrl": "http://localhost:11434",
  "maxSteps": 40,
  "maxReviewRounds": 4,
  "temperature": 0.2,
  "autoApprove": false,
  "browserHeadless": true,
  "openEditorOnWrite": true,
  "liquidGlass": true,
  "voiceEnabled": true,
  "wakeWord": "CodeLoop",
  "voiceName": "",
  "voiceListenCommand": "",
  "voiceSpeakCommand": ""
}
```

Environment overrides: `OLLAMA_HOST`, `CODELOOP_MODEL`, `CODELOOP_CONFIG_DIR`,
`CODELOOP_SSH_PASSWORD`.

`permissions.json` in the same folder controls what the agent may do. A `CODELOOP.md` or
`AGENTS.md` file in the working directory is injected into the agent's system prompt as
project instructions.

## Permissions and the companion app

CodeLoop enforces a permission policy on every tool call, stored in `permissions.json`:

- allowed/denied tools and confirmation lists
- read-only mode
- No Admin mode, which blocks elevated commands and software installation
- offline mode, which blocks web, browser and software-install tools
- network, SSH, browser and hardware switches
- allowed/denied local paths and SSH hosts
- regex rules that block shell/SSH commands
- auto-approval for dangerous tools (off by default)

The default profile blocks access to sensitive folders (`~/.ssh`, `~/.aws`, `~/.gnupg`, ...)
and asks before dangerous actions. Available profiles: `readonly`, `safe`, `standard`, `full`.

```bash
codeloop permissions          # show the active policy
codeloop permissions safe     # apply a profile
codeloop audit 20             # show recent tool calls
```

Manage the same file with [CodeLoop Companion](https://github.com/UsualGothubGeek92735/codeloop-companion),
a small cross-platform app with an interactive menu for every permission, the audit log and
a button to launch CodeLoop.

## Audit log

Every tool call is appended to `audit.jsonl` (next to the config) with its timestamp, the
decision (`Allow`, `Confirmed`, `AutoApproved`, `Declined`, `Deny`) and a result preview.
Use `codeloop audit [count]` or the companion app to inspect it.

## Background jobs

CodeLoop can keep working after you close the app:

```bash
codeloop bg "run the tests and fix every failure"
codeloop jobs                 # list jobs
codeloop jobs 20261214-...     # log and final answer for one job
```

`bg` starts a detached worker process that survives the app exiting, and stores the job in
`~/.config/codeloop/jobs/`. The worker uses the same permission policy; because no user is
attached, actions that need approval are denied unless the job was started with `--yes`.
Inside the app you can also use `/bg <task>` and `/jobs`.

## Editor integration

When the AI writes or edits code, CodeLoop opens the file in your editor: VS Code (`code`),
VSCodium, Cursor, Sublime Text, gedit, xed or Kate, whichever it finds. `codeloop setup`
offers to install VS Code when no editor is available. Set `"openEditorOnWrite": false` in
the config (or `CODELOOP_NO_EDITOR=1`) to disable it.

## VS Code extension

The `vscode-extension/` folder contains the official extension. Every release builds a
`.vsix` and attaches it to the GitHub release:

1. download `codeloop-<version>.vsix` from Releases,
2. `code --install-extension codeloop-<version>.vsix`.

It is also embedded in the app: `codeloop install-extension` installs it, `codeloop setup`
installs it alongside editor setup, and CodeLoop checks for it automatically on launch.

It adds a CodeLoop chat panel, a terminal launcher, a background-jobs view, permission
management and a status-bar shortcut.

## Voice chat

`codeloop voice` (or `/voice` in the app) starts a hands-free conversation. Say the wake
word - `CodeLoop` by default - to start a new voice chat; replies are spoken back. `Ctrl+C`
stops listening. The wake word is editable in the companion app under **Voice → Wake word**,
or with `"wakeWord"` in `config.json`. **Voice → Voice chat** turns the whole voice feature
off or back on (`"voiceEnabled"`).

It needs:

- a microphone and a recorder (`arecord`, `pw-record` or `sox`),
- a local speech-to-text tool (`hex` from the Hex dictation app, `whisper`, `whisper-cli`,
  `vosk-transcriber`) or your own `voiceListenCommand`,
- a local text-to-speech tool (`espeak-ng`, `espeak`, macOS `say`) or your own
  `voiceSpeakCommand`.

`codeloop voice-debug` shows exactly what was detected. When [Hex](https://anoma.ly/hex) is
installed, CodeLoop uses its local `hex transcribe` CLI automatically - it runs on-device with
no account or cloud service. Pick a voice in the companion app (**Voice → Voice**), list the
available voices with `codeloop voices`, or hear one with `codeloop voice-preview [text]`.
Command templates receive `{file}`, `{dir}` and `{base}` when listening, and `{text}` and
`{voice}` when speaking.

`codeloop voice-setup` (also run by `codeloop setup`) installs the missing tools for your OS:

| OS | Recorder | Speech-to-text | Text-to-speech |
|---|---|---|---|
| Linux | `alsa-utils` (`arecord`) | Hex | `espeak-ng` |
| macOS | `sox` (Homebrew) | Hex (Homebrew cask) | built-in `say` |
| Windows | `ffmpeg` (winget) | Hex (installer) | built-in SAPI via PowerShell |

Installing software can't add a physical microphone - if none is detected, plug one in.

## How the self-review loop works

1. The model proposes a tool call or a final answer as JSON.
2. Tool results are fed back as observations until the task is done.
3. Before the final answer is shown, a reviewer prompt checks it against the original task
   and the whole transcript: unverified claims, unfinished work, broken code, wrong paths,
   contradictions, unsafe actions.
4. If the reviewer lists issues, CodeLoop fixes the draft and reviews it again.
5. The loop stops when the reviewer returns no issues (or at `maxReviewRounds`).

The review passes are visible in the terminal, so you can watch what it caught.

## Safety

CodeLoop runs with your user permissions. The permission policy restricts tools, paths, SSH
hosts and known destructive commands, but it is not a sandbox: a shell command can still do
whatever your user can do, so review what the agent does, especially on remote machines.
Dangerous tools require confirmation unless `--yes` is passed. Tighten or loosen everything
with `codeloop permissions` or the companion app. SSH commands run with the remote user's
permissions, and SSH host keys are accepted trust-on-first-use; manage `known_hosts` yourself
for strict verification.

## Development

```bash
dotnet run --project tests/CodeLoop.Tests/CodeLoop.Tests.csproj
```

Helper scripts:

| Script | Purpose |
|---|---|
| `scripts/dev.sh` | Run CodeLoop from source |
| `scripts/test.sh` | Run the test suite |
| `scripts/install.sh` | Publish, install launchers/desktop entry and the VS Code extension |
| `scripts/uninstall.sh` | Remove the installation (`--purge` also removes settings) |
| `scripts/release-notes.sh` | Generate release notes from commits |

Layout:

```
src/CodeLoop/
  Agent.cs        # step loop + self-review
  Protocol.cs     # JSON action parsing
  OllamaClient.cs # Ollama HTTP client
  Hardware.cs     # hardware detection + model recommendation
  Permissions.cs  # policy engine (tools, paths, hosts, commands)
  AuditLog.cs     # JSONL audit trail
  SshSetup.cs     # automatic SSH key/config/agent setup
  Bootstrap.cs    # Ollama install/start/pull + setup flow
  Cli.cs          # commands, REPL, doctor
  DesktopHost.cs  # local desktop UI server + streaming API
  GtkDesktopHost.cs # native GTK chat window (Linux)
  Installation.cs # update / repair / delete the local installation
  wwwroot/        # desktop UI (HTML/CSS/JS, served locally)
  SearchTools.cs  # regex code search
  Tools/          # shell, files, ssh, web, browser, serial
```

CodeLoop has no NuGet package dependencies: SSH uses the system OpenSSH client, browser
automation speaks the Chrome DevTools protocol, and the desktop UI is hosted with the
ASP.NET Core framework included in .NET.

The VS Code extension lives in `vscode-extension/` and is packaged with
`npx @vscode/vsce package --no-dependencies`.

## Versioning

Releases are tagged with semantic versions (`v1.0.0`). The `VERSION` file is the base: edit
it to bump the minor or major version (`1.1.0`, `2.0.0`); otherwise each push releases the next
unused patch (`1.0.1`, `1.0.2`, ...). The app, the VS Code extension and the release tag all
share the same version.

## Releases

`.github/workflows/release.yml` runs on every push to `main`:

1. runs the C# test suite,
2. packages the VS Code extension,
3. publishes single-file, self-contained executables for Windows x64, macOS arm64,
   Linux x64 and Linux arm64,
4. attaches the bare executables, their archives, the source archive and the `.vsix`,
5. publishes detailed release notes generated from every commit since the previous release.

## License

MIT
