using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScriptGPT;

public interface IAgentUi
{
    T Status<T>(string text, Func<T> action);
    void Thought(string text);
    void Stream(string chunk) { }
    void Warn(string text);
    void ToolCall(string name, JsonElement args);
    void Observation(string text);
    bool Confirm(string question);
    void ReviewIssues(int round, IReadOnlyList<string> issues);
    void ReviewClean(int round);
    void ReviewCapped(int rounds);
}

/// <summary>
/// Terminal UI styled like a modern AI chat app: compact activity lines,
/// a live spinner, and Markdown-rendered answers.
/// Falls back to plain, readable text when output is redirected or NO_COLOR is set.
/// </summary>
public sealed class Ui : IAgentUi
{
    private readonly bool _color;
    private readonly bool _interactive;
    private readonly bool _unicode;

    public bool AutoApprove { get; set; }

    public Ui(bool autoApprove = false)
    {
        AutoApprove = autoApprove;
        _interactive = !Console.IsOutputRedirected;
        _color = _interactive &&
                 Environment.GetEnvironmentVariable("NO_COLOR") is null &&
                 Environment.GetEnvironmentVariable("TERM") != "dumb";
        _unicode = Environment.GetEnvironmentVariable("SCRIPTGPT_ASCII") != "1" &&
                   (!OperatingSystem.IsWindows() ||
                    Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage);
    }

    private int Width => _interactive && Console.WindowWidth > 20
        ? Math.Clamp(Console.WindowWidth - 1, 40, 100)
        : 80;

    private string Glyph(string unicode, string ascii) => _unicode ? unicode : ascii;

    // ---------------------------------------------------------------- output

    private void Write(string text, ConsoleColor? color = null, bool error = false)
    {
        var writer = error ? Console.Error : Console.Out;
        if (!_color || color is null)
        {
            writer.Write(text);
            return;
        }
        var previous = Console.ForegroundColor;
        Console.ForegroundColor = color.Value;
        writer.Write(text);
        Console.ForegroundColor = previous;
    }

    private void WriteLine(string text = "", ConsoleColor? color = null, bool error = false)
    {
        Write(text + Environment.NewLine, color, error);
    }

    public void Info(string text) => WriteLine(text);

    public void Warn(string text) =>
        WriteLine($"  {Glyph("⚠", "!")} {text}", ConsoleColor.Yellow);

    public void Error(string text) =>
        WriteLine($"  {Glyph("✖", "x")} {text}", ConsoleColor.Red, error: true);

    public void Success(string text) =>
        WriteLine($"  {Glyph("✔", "+")} {text}", ConsoleColor.Green);

    public void Prompt()
    {
        Write("you", ConsoleColor.Cyan);
        Write(_unicode ? " ❯ " : " > ", ConsoleColor.DarkGray);
    }

    public void Help(string text) => WriteLine(text);

    // ---------------------------------------------------------------- spinner

    public T Status<T>(string text, Func<T> action)
    {
        if (!_interactive)
            return action();

        using var cancellation = new CancellationTokenSource();
        var frames = _unicode
            ? new[] { "⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏" }
            : new[] { "|", "/", "-", "\\" };
        var started = Stopwatch.StartNew();
        var spinner = Task.Run(() =>
        {
            var index = 0;
            var color = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Cyan;
            while (!cancellation.IsCancellationRequested)
            {
                var elapsed = (int)started.Elapsed.TotalSeconds;
                Console.Write(
                    $"\r{frames[index++ % frames.Length]} {text} " +
                    $"{Glyph("·", "-")} {elapsed}s   ");
                Thread.Sleep(90);
            }
            Console.ForegroundColor = color;
        });

        try
        {
            return action();
        }
        finally
        {
            cancellation.Cancel();
            try { spinner.Wait(1000); } catch (AggregateException) { /* ignore */ }
            var width = Math.Min(text.Length + 18, Width);
            Console.Write("\r" + new string(' ', width) + "\r");
        }
    }

    // ---------------------------------------------------------------- panels

    public void Panel(string title, string body) => Panel(title, body, ConsoleColor.Cyan);

    public void Panel(string title, string body, ConsoleColor accent)
    {
        var innerWidth = Math.Max(20, Width - 4);
        var wrapped = Wrap(body, innerWidth).ToList();
        if (wrapped.Count == 0)
            wrapped.Add("");

        var contentWidth = Math.Max(
            Math.Max(title.Length + 2, wrapped.Max(line => line.Length)),
            Math.Min(innerWidth, 40));
        var width = Math.Clamp(contentWidth + 4, 34, Width);

        var topLeft = Glyph("╭", "+");
        var topRight = Glyph("╮", "+");
        var bottomLeft = Glyph("╰", "+");
        var bottomRight = Glyph("╯", "+");
        var horizontal = Glyph("─", "-");
        var vertical = Glyph("│", "|");

        var dashes = Math.Max(0, width - title.Length - 5);
        WriteLine(
            $"{topLeft}{horizontal} {title} {new string(horizontal[0], dashes)}{topRight}",
            accent);
        foreach (var line in wrapped)
        {
            var padded = line.Length > width - 4 ? line[..(width - 4)] : line.PadRight(width - 4);
            WriteLine($"{vertical} {padded} {vertical}");
        }
        WriteLine($"{bottomLeft}{new string(horizontal[0], width - 2)}{bottomRight}", accent);
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        if (width <= 0)
        {
            yield return "";
            yield break;
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Replace("\t", "    ");
            if (line.Length == 0)
            {
                yield return "";
                continue;
            }

            // Hanging indent: align wrapped values under a "label: value" line.
            var indent = "";
            var colon = line.IndexOf(':');
            if (colon > 0 && colon < 40)
            {
                var valueStart = colon + 1;
                while (valueStart < line.Length && line[valueStart] == ' ')
                    valueStart++;
                if (valueStart < line.Length)
                    indent = new string(' ', valueStart);
            }
            if (indent.Length >= width)
                indent = "";

            var remaining = line;
            var prefix = "";
            while (remaining.Length > width - prefix.Length)
            {
                var available = Math.Max(1, width - prefix.Length);
                var cut = remaining.LastIndexOf(' ', Math.Min(available, remaining.Length - 1));
                if (cut <= 0)
                    cut = available;
                yield return prefix + remaining[..cut].TrimEnd();
                remaining = remaining[cut..].TrimStart();
                prefix = indent;
            }
            yield return prefix + remaining;
        }
    }

    // ---------------------------------------------------------------- agent UI

    public void Banner(string model, string workdir, string profile)
    {
        WriteLine();
        Write($"  {Glyph("◆", "*")} ", ConsoleColor.Cyan);
        Write("ScriptGPT", ConsoleColor.White);
        WriteLine($"  {Glyph("·", "-")}  local AI agent", ConsoleColor.DarkGray);
        WriteLine(
            $"    {model}  {Glyph("·", "-")}  {profile}  {Glyph("·", "-")}  {ShortPath(workdir)}",
            ConsoleColor.DarkGray);
        WriteLine($"    /help  {Glyph("·", "-")}  /exit", ConsoleColor.DarkGray);
        WriteLine();
    }

    public void Thought(string text)
    {
        var first = text.Replace("\r\n", "\n").Split('\n')[0].Trim();
        if (first.Length == 0)
            return;
        if (first.Length > 200)
            first = first[..200] + "…";
        WriteLine($"  {Glyph("∴", "~")} {first}", ConsoleColor.DarkGray);
    }

    public void ToolCall(string name, JsonElement args)
    {
        Write($"  {Glyph("◆", "*")} ", ConsoleColor.Cyan);
        Write(name, ConsoleColor.White);
        var rendered = CompactArgs(args);
        if (rendered.Length > 0)
            Write($"  {rendered}", ConsoleColor.DarkGray);
        WriteLine();
    }

    public void Observation(string text)
    {
        var isError = text.StartsWith("ERROR", StringComparison.Ordinal) ||
                      text.StartsWith("DENIED", StringComparison.Ordinal);
        var color = isError ? ConsoleColor.Red : ConsoleColor.DarkGray;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        const int maxLines = 10;
        var limit = Math.Max(20, Width - 8);

        var wrapped = new List<string>();
        foreach (var line in lines)
        {
            if (wrapped.Count >= maxLines)
                break;
            var remaining = line;
            if (remaining.Length == 0)
            {
                wrapped.Add("");
                continue;
            }
            while (remaining.Length > 0 && wrapped.Count < maxLines)
            {
                var take = Math.Min(limit, remaining.Length);
                if (take < remaining.Length)
                {
                    var space = remaining.LastIndexOf(' ', take);
                    if (space > limit / 3)
                        take = space;
                }
                wrapped.Add(remaining[..take]);
                remaining = remaining[take..].TrimStart();
            }
        }

        Write($"    {Glyph("↳", ">")} ", color);
        WriteLine(wrapped.Count > 0 ? wrapped[0] : "", color);
        foreach (var line in wrapped.Skip(1))
            WriteLine("      " + line, color);
        if (wrapped.Count >= maxLines)
            WriteLine("      … output truncated", ConsoleColor.DarkGray);
    }

    public bool Confirm(string question)
    {
        if (AutoApprove)
        {
            Warn($"auto-approved: {question}");
            return true;
        }
        WriteLine();
        Write($"  {Glyph("?", "?")} {question} ", ConsoleColor.Yellow);
        Write("[y/N] ", ConsoleColor.DarkGray);
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return answer is "y" or "yes";
    }

    public void ReviewIssues(int round, IReadOnlyList<string> issues)
    {
        WriteLine(
            $"  {Glyph("◇", "o")} self-review {round} {Glyph("·", "-")} {issues.Count} issue(s)",
            ConsoleColor.Yellow);
        foreach (var issue in issues)
            WriteLine($"      {Glyph("•", "-")} {issue}", ConsoleColor.Yellow);
    }

    public void ReviewClean(int round) =>
        WriteLine(
            $"  {Glyph("◇", "o")} self-review {round} {Glyph("·", "-")} clean",
            ConsoleColor.Green);

    public void ReviewCapped(int rounds) =>
        Warn($"Self-review reached the {rounds}-round limit; running a final cleanup.");

    public void Final(string text)
    {
        WriteLine();
        Write($"  {Glyph("◆", "*")} ", ConsoleColor.Cyan);
        WriteLine("ScriptGPT", ConsoleColor.White);
        WriteLine();
        RenderMarkdown(text);
        WriteLine();
    }

    // ---------------------------------------------------------------- markdown

    private void RenderMarkdown(string text)
    {
        var inCode = false;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCode)
                {
                    inCode = true;
                    var language = line.Trim().Trim('`').Trim();
                    WriteLine(
                        $"  {Glyph("╭", "+")}{Glyph("─", "-")}" +
                        (language.Length > 0 ? $" {language} " : ""),
                        ConsoleColor.DarkGray);
                }
                else
                {
                    inCode = false;
                    WriteLine($"  {Glyph("╰", "+")}{Glyph("─", "-")}", ConsoleColor.DarkGray);
                    WriteLine();
                }
                continue;
            }

            if (inCode)
            {
                WriteLine($"  {Glyph("│", "|")} {line}", ConsoleColor.Gray);
                continue;
            }

            if (line.Length == 0)
            {
                WriteLine();
                continue;
            }

            if (line.StartsWith('#'))
            {
                var level = line.TakeWhile(character => character == '#').Count();
                var title = line[level..].Trim();
                WriteLine();
                WriteLine(title, ConsoleColor.White);
                if (level <= 2)
                    WriteLine(
                        new string(Glyph("─", "-")[0], Math.Min(Math.Max(4, title.Length), Width - 2)),
                        ConsoleColor.DarkGray);
                continue;
            }

            RenderInline(line);
        }

        if (inCode)
            WriteLine($"  {Glyph("╰", "+")}{Glyph("─", "-")}", ConsoleColor.DarkGray);
    }

    private void RenderInline(string line)
    {
        var prefix = "";
        var content = line;
        var prefixColor = ConsoleColor.DarkGray;
        if (line.StartsWith("- ") || line.StartsWith("* "))
        {
            prefix = $"  {Glyph("•", "-")} ";
            content = line[2..];
        }
        else if (line.StartsWith("> "))
        {
            prefix = $"  {Glyph("▏", "|")} ";
            content = line[2..];
        }
        else if (line.StartsWith("    "))
        {
            WriteLine("    " + line.TrimStart(), ConsoleColor.DarkGray);
            return;
        }

        Write(prefix, prefixColor);
        var pattern = new Regex(@"(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))");
        var position = 0;
        foreach (Match match in pattern.Matches(content))
        {
            if (match.Index > position)
                Write(content[position..match.Index]);
            var token = match.Value;
            if (token.StartsWith("**", StringComparison.Ordinal))
                Write(token[2..^2], ConsoleColor.White);
            else if (token.StartsWith('`'))
                Write(token[1..^1], ConsoleColor.DarkYellow);
            else
            {
                var close = token.IndexOf(']');
                var label = token[1..close];
                var url = token[(close + 2)..^1];
                Write(label, ConsoleColor.Cyan);
                Write($" ({url})", ConsoleColor.DarkGray);
            }
            position = match.Index + match.Length;
        }
        if (position < content.Length)
            Write(content[position..]);
        WriteLine();
    }

    private static string CompactArgs(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
            return "";
        var parts = new List<string>();
        foreach (var property in args.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                if (parts.Count == 0)
                    parts.Add($"{property.Name}={property.Value.GetRawText()}");
                continue;
            }
            var value = (property.Value.GetString() ?? "")
                .Replace("\r\n", " ")
                .Replace('\n', ' ')
                .Trim();
            if (value.Length > 90)
                value = value[..90] + "…";
            parts.Add(property.Name is "command" or "url" or "query" or "host" or "path" or "local_path" or "remote_path"
                ? value
                : $"{property.Name}: {value}");
            if (parts.Count >= 2)
                break;
        }
        var text = string.Join("  ", parts);
        return text.Length > 150 ? text[..150] + "…" : text;
    }

    private string ShortPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.Ordinal)
            ? "~" + path[home.Length..]
            : path;
    }
}
