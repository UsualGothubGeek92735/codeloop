using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScriptGPT;

/// <summary>
/// Lets the agent "watch" YouTube videos by reading their metadata and English
/// transcript through yt-dlp. The video can then be shown with browser_open.
/// </summary>
public static class MediaTools
{
    public static IEnumerable<Tool> Build() => new[]
    {
        new Tool(
            "youtube_watch",
            "Fetch a YouTube video's title, channel, duration, description and English transcript from a URL or search query. Use browser_open with the returned URL to show it.",
            new Dictionary<string, string>
            {
                ["url_or_query"] = "str",
                ["transcript_chars"] = "int = 6000",
            },
            Watch),
    };

    public static string? FindYtDlp()
    {
        if (Exec.FindOnPath("yt-dlp") is { } found)
            return found;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Path.Combine(
            home, ".local", "share", "scriptgpt", "tools", "yt-dlp", "bin",
            OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        return File.Exists(local) ? local : null;
    }

    private static string Watch(ToolArgs args) =>
        WatchVideo(
            args.RequireString("url_or_query"),
            args.GetInt("transcript_chars", 6000));

    public static string WatchVideo(string query, int transcriptChars = 6000)
    {
        var ytDlp = FindYtDlp()
            ?? throw new ToolException(
                "yt-dlp is not installed. Install it with pip, or place it in ~/.local/share/scriptgpt/tools/yt-dlp.");
        query = query.Trim();
        var limit = Math.Clamp(transcriptChars, 500, 30000);
        var target = query.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? query
            : "ytsearch1:" + query;

        var metadata = Exec.Capture(
            ytDlp,
            new[] { "--dump-json", "--no-warnings", "--skip-download", target },
            timeoutMs: 180_000);
        if (metadata.Code != 0)
            throw new ToolException("yt-dlp could not read the video: " + Trim(metadata.Stderr, 800));

        var line = metadata.Stdout
            .Split('\n')
            .FirstOrDefault(item => item.TrimStart().StartsWith('{'))
            ?? throw new ToolException("yt-dlp returned no video information.");
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        string Read(string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        var title = Read("title");
        var channel = Read("uploader");
        var url = Read("webpage_url");
        var description = Read("description");
        var duration = root.TryGetProperty("duration", out var durationElement) &&
                       durationElement.ValueKind == JsonValueKind.Number
            ? durationElement.GetDouble()
            : 0;

        var transcript = FetchTranscript(ytDlp, url);
        var text = new StringBuilder();
        text.AppendLine($"Title: {title}");
        text.AppendLine($"Channel: {channel}");
        text.AppendLine($"Duration: {TimeSpan.FromSeconds(duration).ToString(@"mm\:ss")}");
        text.AppendLine($"URL: {url}");
        if (description.Length > 0)
            text.AppendLine($"Description: {Trim(description.Replace("\r\n", "\n"), 1200)}");
        text.AppendLine();
        if (transcript.Length > 0)
        {
            text.AppendLine("Transcript:");
            text.AppendLine(transcript.Length > limit ? transcript[..limit] + "…" : transcript);
        }
        else
        {
            text.AppendLine("Transcript: not available (no English subtitles). Use browser_open to show the video.");
        }
        return text.ToString().TrimEnd();
    }

    private static string FetchTranscript(string ytDlp, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "";
        var directory = Path.Combine(
            Path.GetTempPath(),
            "scriptgpt-youtube-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Exec.Capture(
                ytDlp,
                new[]
                {
                    "--skip-download", "--write-subs", "--write-auto-subs",
                    "--sub-langs", "en.*,en", "--sub-format", "vtt",
                    "--no-warnings", "-o", Path.Combine(directory, "%(id)s.%(ext)s"), url,
                },
                timeoutMs: 180_000);
            var vtt = Directory.GetFiles(directory, "*.vtt")
                .OrderBy(file => file.Contains(".en-en.", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .FirstOrDefault();
            return vtt is null ? "" : VttToText(File.ReadAllText(vtt));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* ignore */ }
        }
    }

    public static string VttToText(string vtt)
    {
        var lines = new List<string>();
        foreach (var raw in vtt.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 ||
                line.StartsWith("WEBVTT", StringComparison.Ordinal) ||
                line.StartsWith("NOTE", StringComparison.Ordinal) ||
                line.StartsWith("Kind:", StringComparison.Ordinal) ||
                line.StartsWith("Language:", StringComparison.Ordinal) ||
                line.Contains("-->"))
                continue;
            line = Regex.Replace(line, "<[^>]+>", "");
            line = WebUtility.HtmlDecode(line).Trim();
            if (line.Length == 0)
                continue;
            if (lines.Count > 0 && lines[^1] == line)
                continue;
            lines.Add(line);
        }
        return Regex.Replace(string.Join(" ", lines), @"\s{2,}", " ").Trim();
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}
