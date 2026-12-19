using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ScriptGPT;

public sealed class PluginToolManifest
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = new();
    public List<string> Command { get; set; } = new();
    public List<string>? CommandLinux { get; set; }
    public List<string>? CommandMacos { get; set; }
    public List<string>? CommandWindows { get; set; }
    public bool Dangerous { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 120;
}

public sealed class PluginManifest
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public List<PluginToolManifest> Tools { get; set; } = new();
}

public sealed record DiscoveredPlugin(PluginManifest Manifest, string Directory);

/// <summary>
/// Folder-based plugins in ~/.config/scriptgpt/plugins. Each plugin is a directory
/// with a plugin.json manifest and any scripts it needs. Enabled plugin tools are
/// exposed to the agent; arguments arrive as JSON on stdin and stdout is the result.
/// </summary>
public static class Plugins
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string PluginsDir => Path.Combine(ConfigStore.ConfigDir, "plugins");

    /// <summary>Creates the shared plugin folder if it does not exist.</summary>
    public static string EnsureDirectory()
    {
        Directory.CreateDirectory(PluginsDir);
        return PluginsDir;
    }

    public static IReadOnlyList<DiscoveredPlugin> Discover()
    {
        var plugins = new List<DiscoveredPlugin>();
        try
        {
            Directory.CreateDirectory(PluginsDir);
            foreach (var directory in Directory.GetDirectories(PluginsDir))
            {
                var manifestPath = Path.Combine(directory, "plugin.json");
                if (!File.Exists(manifestPath))
                    continue;
                try
                {
                    var manifest = JsonSerializer.Deserialize<PluginManifest>(
                        File.ReadAllText(manifestPath), JsonOptions);
                    if (manifest is null)
                        continue;
                    if (string.IsNullOrWhiteSpace(manifest.Name))
                        manifest.Name = Path.GetFileName(directory);
                    plugins.Add(new DiscoveredPlugin(manifest, directory));
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    // Skip a broken plugin.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No plugin directory access.
        }
        return plugins.OrderBy(plugin => plugin.Manifest.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IEnumerable<Tool> LoadEnabled()
    {
        var enabled = ConfigStore.Load().EnabledPlugins;
        if (enabled.Count == 0)
            yield break;

        foreach (var plugin in Discover())
        {
            if (!enabled.Contains(plugin.Manifest.Name, StringComparer.OrdinalIgnoreCase))
                continue;
            foreach (var tool in plugin.Manifest.Tools)
            {
                if (string.IsNullOrWhiteSpace(tool.Name) || CommandFor(tool).Count == 0)
                    continue;
                var capturedPlugin = plugin;
                var capturedTool = tool;
                yield return new Tool(
                    tool.Name,
                    $"[plugin:{plugin.Manifest.Name}] {tool.Description}",
                    tool.Parameters,
                    args => Execute(capturedPlugin, capturedTool, args),
                    Dangerous: tool.Dangerous);
            }
        }
    }

    public static bool SetEnabled(string name, bool enabled)
    {
        if (enabled && !Discover().Any(plugin =>
                plugin.Manifest.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return false;

        var config = ConfigStore.Load();
        if (enabled)
        {
            if (!config.EnabledPlugins.Contains(name, StringComparer.OrdinalIgnoreCase))
                config.EnabledPlugins.Add(name);
        }
        else
        {
            config.EnabledPlugins.RemoveAll(item =>
                item.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        ConfigStore.Save(config);
        return true;
    }

    public static string FormatList()
    {
        var plugins = Discover();
        var enabled = ConfigStore.Load().EnabledPlugins;
        if (plugins.Count == 0)
        {
            return
                $"No plugins installed.{Environment.NewLine}{Environment.NewLine}" +
                $"Plugin directory: {PluginsDir}{Environment.NewLine}" +
                "Each plugin is a folder with a plugin.json manifest and any scripts it needs.";
        }

        var text = new StringBuilder();
        text.AppendLine($"Plugin directory: {PluginsDir}");
        text.AppendLine();
        foreach (var plugin in plugins)
        {
            var on = enabled.Contains(plugin.Manifest.Name, StringComparer.OrdinalIgnoreCase);
            text.AppendLine(
                $"{(on ? "●" : "○")} {plugin.Manifest.Name} v{plugin.Manifest.Version} - " +
                $"{plugin.Manifest.Description} [{(on ? "enabled" : "disabled")}]");
            foreach (var tool in plugin.Manifest.Tools)
            {
                text.AppendLine(
                    $"    {tool.Name}: {tool.Description}" +
                    (tool.Dangerous ? " (needs approval)" : ""));
            }
        }
        text.AppendLine();
        text.AppendLine("Enable or disable with: scriptgpt plugins enable|disable <name>");
        return text.ToString().TrimEnd();
    }

    private static string Execute(DiscoveredPlugin plugin, PluginToolManifest tool, ToolArgs args)
    {
        var command = CommandFor(tool);
        var psi = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = plugin.Directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in command.Skip(1))
            psi.ArgumentList.Add(argument);
        psi.Environment["SCRIPTGPT_PLUGIN"] = plugin.Manifest.Name;

        using var process = Process.Start(psi)
            ?? throw new ToolException($"Could not start plugin {plugin.Manifest.Name}.");
        process.StandardInput.Write(args.RawJson);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        var timeout = Math.Clamp(tool.TimeoutSeconds, 1, 600);
        if (!process.WaitForExit(timeout * 1000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new ToolException(
                $"Plugin tool {tool.Name} timed out after {timeout}s.");
        }

        var output = stdout.GetAwaiter().GetResult();
        var error = stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new ToolException(
                $"Plugin {plugin.Manifest.Name}/{tool.Name} failed ({process.ExitCode}): " +
                Trim(error.Length > 0 ? error : output, 1500));
        }
        return output.Trim().Length > 0 ? output.Trim() : "(no output)";
    }

    private static IReadOnlyList<string> CommandFor(PluginToolManifest tool)
    {
        if (OperatingSystem.IsWindows() && tool.CommandWindows is { Count: > 0 })
            return tool.CommandWindows;
        if (OperatingSystem.IsMacOS() && tool.CommandMacos is { Count: > 0 })
            return tool.CommandMacos;
        if (OperatingSystem.IsLinux() && tool.CommandLinux is { Count: > 0 })
            return tool.CommandLinux;
        return tool.Command;
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}
