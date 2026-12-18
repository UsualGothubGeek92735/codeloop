using System.Text.Json;

namespace ScriptGPT;

public sealed record AuditEntry(
    string Timestamp,
    string Tool,
    string Decision,
    string? Reason,
    string Args,
    string Result);

public sealed class AuditLog
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private readonly object _lock = new();

    public string Path { get; }

    public AuditLog(string? path = null) =>
        Path = path ?? System.IO.Path.Combine(ConfigStore.ConfigDir, "audit.jsonl");

    public void Record(
        string tool,
        JsonElement args,
        string result,
        string decision,
        string? reason = null)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                RotateIfNeeded();
                var entry = new AuditEntry(
                    DateTimeOffset.UtcNow.ToString("o"),
                    tool,
                    decision,
                    reason,
                    Truncate(args.GetRawText(), 2000),
                    Truncate(result, 1000));
                File.AppendAllText(
                    Path,
                    JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
            catch (IOException)
            {
                // Auditing must never stop the agent.
            }
        }
    }

    public int Count() => File.Exists(Path) ? File.ReadLines(Path).Count() : 0;

    public IReadOnlyList<AuditEntry> Tail(int count)    {
        if (!File.Exists(Path))
            return Array.Empty<AuditEntry>();
        var entries = new List<AuditEntry>();
        foreach (var line in File.ReadLines(Path).TakeLast(Math.Max(1, count)))
        {
            try
            {
                var entry = JsonSerializer.Deserialize<AuditEntry>(line);
                if (entry is not null)
                    entries.Add(entry);
            }
            catch (JsonException)
            {
                // Skip malformed lines.
            }
        }
        return entries;
    }

    private void RotateIfNeeded()
    {
        var info = new FileInfo(Path);
        if (info.Exists && info.Length > MaxBytes)
            File.Move(Path, Path + ".1", overwrite: true);
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";
}
