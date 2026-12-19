# ScriptGPT plugins

A plugin is a folder inside `~/.config/scriptgpt/plugins/` with a `plugin.json`
manifest and whatever scripts it needs.

```json
{
  "name": "hello",
  "description": "Example ScriptGPT plugin",
  "version": "1.0.0",
  "tools": [
    {
      "name": "hello_greet",
      "description": "Greet someone by name.",
      "parameters": { "name": "str = 'world'" },
      "command": ["bash", "greet.sh"],
      "commandWindows": ["powershell", "-NoProfile", "-File", "greet.ps1"],
      "dangerous": false,
      "timeoutSeconds": 30
    }
  ]
}
```

## How tools run

1. The agent calls the tool with a JSON object of arguments.
2. ScriptGPT starts the command in the plugin's folder.
3. The arguments are written as JSON to the tool's **stdin**, which is then closed.
4. **stdout** is returned to the agent as the tool result.
5. A non-zero exit code is reported as a tool error, with stderr attached.

The environment includes `SCRIPTGPT_PLUGIN=<plugin name>`.

`command` is the default. `commandLinux`, `commandMacos` and `commandWindows`
override it per platform. The first element is the executable; the rest are
arguments.

## Installing the example

```bash
mkdir -p ~/.config/scriptgpt/plugins
cp -r examples/plugins/hello ~/.config/scriptgpt/plugins/
scriptgpt plugins
scriptgpt plugins enable hello
```

Then ask the agent to greet someone, or call `hello_greet` from a plugin-aware
session.

Plugins run with your user permissions. Tools marked `"dangerous": true` (the
default) require approval before running, and enabling a plugin is a trust
decision - only install plugins you have reviewed.
