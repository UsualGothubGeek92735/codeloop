using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ScriptGPT;

public sealed class BackgroundJob
{
    public string Id { get; set; } = "";
    public string Task { get; set; } = "";
    public string Workdir { get; set; } = "";
    public string Model { get; set; } = "";
    public bool AssumeYes { get; set; }
    public string Status { get; set; } = "running";
    public string? FinalAnswer { get; set; }
    public string? Error { get; set; }
    public string StartedAt { get; set; } = "";
    public string? FinishedAt { get; set; }
    public int Pid { get; set; }
}

public static class BackgroundJobs
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string JobsDir => Path.Combine(ConfigStore.ConfigDir, "jobs");
    public static string JobPath(string id) => Path.Combine(JobsDir, id + ".json");
    public static string LogPath(string id) => Path.Combine(JobsDir, id + ".log");
    public static string OutputPath(string id) => Path.Combine(JobsDir, id + ".out");

    public static BackgroundJob Start(
        Config config,
        string workdir,
        string task,
        bool assumeYes,
        Ui ui)
    {
        Directory.CreateDirectory(JobsDir);
        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        var job = new BackgroundJob
        {
            Id = id,
            Task = task,
            Workdir = workdir,
            Model = config.Model,
            AssumeYes = assumeYes,
            StartedAt = DateTimeOffset.Now.ToString("o"),
        };
        Save(job);

        var (executable, prefix) = SelfCommand();
        var arguments = prefix.Concat(new[] { "worker", id }).ToList();
        var log = OutputPath(id);
        var pid = 0;

        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(
                $"\"{executable}\" {string.Join(" ", arguments.Select(a => $"\"{a}\""))} >> \"{log}\" 2>&1");
            Process.Start(psi);
        }
        else
        {
            var command =
                $"nohup {Quote(executable)} {string.Join(" ", arguments.Select(Quote))} " +
                $">> {Quote(log)} 2>&1 < /dev/null & echo $!";
            var result = Exec.Capture("/bin/sh", new[] { "-c", command }, timeoutMs: 5000);
            int.TryParse(result.Stdout.Trim(), out pid);
        }

        job.Pid = pid;
        Save(job);
        ui.Success($"Started background job {id}{(pid > 0 ? $" (pid {pid})" : "")}.");
        ui.Info($"Check it with: scriptgpt jobs {id}");
        return job;
    }

    public static BackgroundJob? Load(string id)
    {
        if (!IsValidId(id) || !File.Exists(JobPath(id)))
            return null;
        try
        {
            return JsonSerializer.Deserialize<BackgroundJob>(
                File.ReadAllText(JobPath(id)), JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }

    public static void Save(BackgroundJob job)
    {
        Directory.CreateDirectory(JobsDir);
        var temporary = JobPath(job.Id) + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(job, JsonOptions));
        File.Move(temporary, JobPath(job.Id), overwrite: true);
    }

    public static IReadOnlyList<BackgroundJob> List()
    {
        if (!Directory.Exists(JobsDir))
            return Array.Empty<BackgroundJob>();
        var jobs = new List<BackgroundJob>();
        foreach (var file in Directory.GetFiles(JobsDir, "*.json"))
        {
            var job = Load(Path.GetFileNameWithoutExtension(file));
            if (job is not null)
                jobs.Add(job);
        }
        return jobs.OrderByDescending(job => job.StartedAt, StringComparer.Ordinal).ToList();
    }

    public static string Summary()
    {
        var jobs = List();
        if (jobs.Count == 0)
            return "No background jobs.";
        var running = jobs.Count(job => job.Status == "running");
        var done = jobs.Count(job => job.Status == "done");
        var failed = jobs.Count(job => job.Status == "error");
        return $"{jobs.Count} background job(s): {running} running, {done} done, {failed} failed.";
    }

    public static string FormatList()
    {
        var jobs = List();
        if (jobs.Count == 0)
            return "No background jobs. Start one with: scriptgpt bg \"<task>\"";
        return string.Join(
            Environment.NewLine,
            jobs.Select(job =>
                $"{Symbol(job.Status)} {job.Status,-7} {job.Id}  {Truncate(job.Task, 64)}"));
    }

    public static string FormatDetail(string id)
    {
        var job = Load(id);
        if (job is null)
            return $"Job not found: {id}";

        var text = new StringBuilder();
        text.AppendLine($"task:    {job.Task}");
        text.AppendLine($"status:  {job.Status}");
        text.AppendLine($"model:   {job.Model}");
        text.AppendLine($"workdir: {job.Workdir}");
        text.AppendLine($"started: {job.StartedAt}");
        if (job.FinishedAt is not null)
            text.AppendLine($"finished:{job.FinishedAt}");
        if (job.Pid > 0)
            text.AppendLine($"pid:     {job.Pid}");
        if (job.Error is not null)
            text.AppendLine($"error:   {job.Error}");
        if (job.FinalAnswer is not null)
        {
            text.AppendLine();
            text.AppendLine("final answer:");
            text.AppendLine(job.FinalAnswer);
        }
        text.AppendLine();
        text.AppendLine("log (last 30 events):");
        text.AppendLine(FormatLog(id));
        return text.ToString().TrimEnd();
    }

    public static string FormatLog(string id, int lines = 30)
    {
        var path = LogPath(id);
        if (!File.Exists(path))
            return "(no log yet)";

        var text = new StringBuilder();
        foreach (var line in File.ReadLines(path).TakeLast(lines))
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : "";
                switch (type)
                {
                    case "thought":
                        text.AppendLine("∴ " + Truncate(Get(root, "text"), 200));
                        break;
                    case "tool":
                        text.AppendLine($"◆ {Get(root, "name")} {Truncate(Get(root, "args"), 160)}");
                        break;
                    case "observation":
                        text.AppendLine(Indent(Truncate(Get(root, "text"), 500)));
                        break;
                    case "review":
                        text.AppendLine($"↻ self-review {Get(root, "round")}: {Truncate(Get(root, "issues"), 300)}");
                        break;
                    case "review_clean":
                        text.AppendLine($"✔ self-review {Get(root, "round")}: clean");
                        break;
                    case "warn":
                        text.AppendLine("⚠ " + Get(root, "text"));
                        break;
                    case "error":
                        text.AppendLine("✖ " + Get(root, "message"));
                        break;
                    case "confirm_denied":
                        text.AppendLine("? approval needed but no user is attached: " + Get(root, "question"));
                        break;
                    case "final":
                        text.AppendLine("✔ final answer ready");
                        break;
                    default:
                        text.AppendLine(line);
                        break;
                }
            }
            catch (JsonException)
            {
                text.AppendLine(line);
            }
        }
        return text.ToString().TrimEnd();
    }

    private static string Get(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString()
            : "";

    private static string Indent(string text) =>
        string.Join(Environment.NewLine, text.Replace("\r\n", "\n").Split('\n').Select(line => "  " + line));

    private static string Symbol(string status) => status switch
    {
        "running" => "●",
        "done" => "✔",
        "error" => "✖",
        _ => "·",
    };

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";

    private static bool IsValidId(string id) =>
        id.Length > 0 && id.All(c => char.IsLetterOrDigit(c) || c == '-');

    private static (string Executable, IReadOnlyList<string> Prefix) SelfCommand()
    {
        var processPath = Environment.ProcessPath ?? "scriptgpt";
        if (Path.GetFileNameWithoutExtension(processPath)
            .Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var entry = Environment.GetCommandLineArgs().FirstOrDefault();
            if (entry is not null &&
                entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(entry))
                return (processPath, new[] { entry });
        }
        return (processPath, Array.Empty<string>());
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}

/// <summary>Agent UI for a detached background worker: records events to a JSONL log.</summary>
public sealed class FileAgentUi : IAgentUi
{
    private readonly string _logPath;
    private readonly object _lock = new();

    public FileAgentUi(string logPath)
    {
        _logPath = logPath;
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
    }

    private void Event(string type, Dictionary<string, object?>? fields = null)
    {
        fields ??= new Dictionary<string, object?>();
        fields["type"] = type;
        fields["timestamp"] = DateTimeOffset.Now.ToString("o");
        var line = JsonSerializer.Serialize(fields);
        lock (_lock)
        {
            File.AppendAllText(_logPath, line + Environment.NewLine);
        }
    }

    public T Status<T>(string text, Func<T> action) => action();

    public void Thought(string text) => Event("thought", new() { ["text"] = text });

    public void Warn(string text) => Event("warn", new() { ["text"] = text });

    public void ToolCall(string name, JsonElement args) =>
        Event("tool", new() { ["name"] = name, ["args"] = args.GetRawText() });

    public void Observation(string text) => Event("observation", new() { ["text"] = text });

    public bool Confirm(string question)
    {
        Event("confirm_denied", new() { ["question"] = question });
        return false;
    }

    public void ReviewIssues(int round, IReadOnlyList<string> issues) =>
        Event("review", new() { ["round"] = round, ["issues"] = string.Join("; ", issues) });

    public void ReviewClean(int round) => Event("review_clean", new() { ["round"] = round });

    public void ReviewCapped(int rounds) =>
        Event("warn", new() { ["text"] = $"self-review capped at {rounds} rounds" });

    public void Final(string answer) => Event("final", new() { ["text"] = answer });

    public void Error(string message) => Event("error", new() { ["message"] = message });
}
