using System.Text.Json;

namespace CodeLoop;

public sealed record AgentAction(string Thought, string? Tool, JsonElement Args, string? Final);

public static class Protocol
{
    private static readonly JsonElement EmptyObject = ParseEmpty();

    private static JsonElement ParseEmpty()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }

    /// <summary>Find the first decodable JSON object in a model reply.</summary>
    public static JsonElement? ExtractJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        for (var start = 0; start < text.Length; start++)
        {
            if (text[start] != '{')
                continue;
            var end = FindObjectEnd(text, start);
            if (end < 0)
                continue;
            var candidate = text[start..(end + 1)];
            try
            {
                using var doc = JsonDocument.Parse(candidate);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // Try the next opening brace.
            }
        }
        return null;
    }

    private static int FindObjectEnd(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == '"')
                    inString = false;
                continue;
            }
            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    if (depth == 0)
                        return i;
                    break;
            }
        }
        return -1;
    }

    public static AgentAction? ParseAction(string? text)
    {
        var data = ExtractJson(text);
        if (data is not { ValueKind: JsonValueKind.Object })
            return null;
        var root = data.Value;

        var thought = Prop(root, "thought") is { ValueKind: JsonValueKind.String } t
            ? t.GetString() ?? ""
            : "";

        if (Prop(root, "final") is { ValueKind: JsonValueKind.String } final &&
            !string.IsNullOrWhiteSpace(final.GetString()))
            return new AgentAction(thought, null, EmptyObject, final.GetString());

        var toolElement = Prop(root, "tool", "action", "name");
        var args = Prop(root, "args", "arguments", "input") ?? EmptyObject;

        if (toolElement is { ValueKind: JsonValueKind.Object } toolObject)
        {
            args = Prop(toolObject, "args", "arguments") ?? args;
            toolElement = Prop(toolObject, "name", "tool");
        }

        if (toolElement is { ValueKind: JsonValueKind.String } toolString &&
            !string.IsNullOrWhiteSpace(toolString.GetString()))
        {
            var toolName = toolString.GetString()!.Trim();
            if (toolName is "final" or "finish" or "answer" &&
                Prop(args, "message", "final", "answer", "text") is { ValueKind: JsonValueKind.String } finalText &&
                !string.IsNullOrWhiteSpace(finalText.GetString()))
                return new AgentAction(thought, null, EmptyObject, finalText.GetString());

            if (args.ValueKind != JsonValueKind.Object)
                args = EmptyObject;
            return new AgentAction(thought, toolName, args, null);
        }

        return null;
    }

    private static JsonElement? Prop(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value))
                return value;
        }
        return null;
    }
}
