using System.Text;
using System.Text.Json;

namespace ScriptGPT;

public sealed class ChatMessageRecord
{
    public string Role { get; set; } = "";
    public string Text { get; set; } = "";
    public string Timestamp { get; set; } = "";
}

public sealed class ChatSession
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "New chat";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public List<ChatMessageRecord> Messages { get; set; } = new();
}

public static class ChatStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string ChatsDir => Path.Combine(ConfigStore.ConfigDir, "chats");

    public static ChatSession Create()
    {
        var now = DateTimeOffset.Now.ToString("o");
        return new ChatSession
        {
            Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6],
            Title = "New chat",
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public static IReadOnlyList<ChatSession> LoadAll()
    {
        if (!Directory.Exists(ChatsDir))
            return Array.Empty<ChatSession>();
        var chats = new List<ChatSession>();
        foreach (var file in Directory.GetFiles(ChatsDir, "*.json"))
        {
            try
            {
                var chat = JsonSerializer.Deserialize<ChatSession>(File.ReadAllText(file), JsonOptions);
                if (chat is not null && !string.IsNullOrEmpty(chat.Id))
                    chats.Add(chat);
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // Skip a broken chat file.
            }
        }
        return chats.OrderByDescending(chat => chat.UpdatedAt, StringComparer.Ordinal).ToList();
    }

    public static void Save(ChatSession chat)
    {
        Directory.CreateDirectory(ChatsDir);
        chat.UpdatedAt = DateTimeOffset.Now.ToString("o");
        var path = Path.Combine(ChatsDir, chat.Id + ".json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(chat, JsonOptions));
        File.Move(temporary, path, overwrite: true);
    }

    public static void Delete(string id)
    {
        try
        {
            var path = Path.Combine(ChatsDir, id + ".json");
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Ignore.
        }
    }

    public static IReadOnlyList<ChatSession> Filter(IEnumerable<ChatSession> chats, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return chats.ToList();
        var needle = query.Trim();
        return chats
            .Where(chat =>
                chat.Title.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                chat.Messages.Any(message =>
                    message.Text.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public static int EstimateTokens(IEnumerable<ChatMessageRecord> messages) =>
        (int)Math.Ceiling(messages.Sum(message => message.Text.Length) / 4.0);

    public static string ToMarkdown(ChatSession chat)    {
        var text = new StringBuilder();
        text.AppendLine($"# {chat.Title}");
        text.AppendLine();
        text.AppendLine($"Updated {chat.UpdatedAt}");
        text.AppendLine();
        foreach (var message in chat.Messages)
        {
            var heading = message.Role switch
            {
                "user" => "You",
                "assistant" => "ScriptGPT",
                "tool" => "Tool",
                "observation" => "Output",
                "thought" => "Thought",
                "review" => "Review",
                "error" => "Error",
                _ => message.Role,
            };
            text.AppendLine($"## {heading}");
            text.AppendLine();
            if (message.Role == "assistant")
            {
                text.AppendLine(message.Text);
            }
            else
            {
                text.AppendLine("```text");
                text.AppendLine(message.Text);
                text.AppendLine("```");
            }
            text.AppendLine();
        }
        return text.ToString();
    }
}
