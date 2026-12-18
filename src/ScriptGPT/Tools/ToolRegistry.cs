using System.Text.Json;

namespace ScriptGPT;

public sealed class ToolRegistry
{
    private readonly Dictionary<string, Tool> _tools = new(StringComparer.Ordinal);

    public void Add(Tool tool) => _tools[tool.Name] = tool;

    public Tool? Get(string name) => _tools.GetValueOrDefault(name);

    public IReadOnlyList<string> Names() => _tools.Keys.OrderBy(name => name).ToList();

    public string Docs() => string.Join(
        Environment.NewLine,
        _tools.Values.Select(tool =>
        {
            var parameters = tool.Parameters.Count == 0
                ? "none"
                : string.Join(", ", tool.Parameters.Select(p => $"{p.Key} ({p.Value})"));
            return $"- {tool.Name}: {tool.Description}{Environment.NewLine}  args: {parameters}";
        }));

    public string Run(string name, JsonElement args)
    {
        if (!_tools.TryGetValue(name, out var tool))
            throw new ToolException($"Unknown tool '{name}'. Available: {string.Join(", ", Names())}");

        try
        {
            return tool.Run(new ToolArgs(args));
        }
        catch (ToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ToolException($"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
