using System.Text.Json;

namespace ScriptGPT;

public sealed class ToolException : Exception
{
    public ToolException(string message) : base(message) { }
}

public readonly struct ToolArgs
{
    private readonly JsonElement _root;

    public ToolArgs(JsonElement root) => _root = root;

    private JsonElement? Get(string name) =>
        _root.ValueKind == JsonValueKind.Object && _root.TryGetProperty(name, out var value)
            ? value
            : null;

    public string RawJson => _root.GetRawText();

    public string RequireString(string name)
    {
        var value = Get(name);
        if (value is { ValueKind: JsonValueKind.String } text && !string.IsNullOrEmpty(text.GetString()))
            return text.GetString()!;
        throw new ToolException($"missing required string argument '{name}'");
    }

    public string? GetString(string name) =>
        Get(name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    public int GetInt(string name, int fallback) =>
        Get(name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var value)
            ? value
            : fallback;

    public double GetDouble(string name, double fallback) =>
        Get(name) is { ValueKind: JsonValueKind.Number } number && number.TryGetDouble(out var value)
            ? value
            : fallback;

    public bool GetBool(string name, bool fallback) =>
        Get(name) is { ValueKind: JsonValueKind.True } ? true
        : Get(name) is { ValueKind: JsonValueKind.False } ? false
        : fallback;
}

public sealed record Tool(
    string Name,
    string Description,
    IReadOnlyDictionary<string, string> Parameters,
    Func<ToolArgs, string> Run,
    bool Dangerous = false);
