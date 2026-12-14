using System.Text;
using System.Text.Json;

namespace CodeLoop;

public interface IAgentUi
{
    T Status<T>(string text, Func<T> action);
    void Thought(string text);
    void Warn(string text);
    void ToolCall(string name, JsonElement args);
    void Observation(string text);
    bool Confirm(string question);
    void ReviewIssues(int round, IReadOnlyList<string> issues);
    void ReviewClean(int round);
    void ReviewCapped(int rounds);
}

/// <summary>
/// Terminal UI with rounded panels, colour hierarchy and a spinner.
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
        _unicode = Environment.GetEnvironmentVariable("CODELOOP_ASCII") != "1" &&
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
        WriteLine($"{Glyph("⚠", "!")} {text}", ConsoleColor.Yellow);

    public void Error(string text) =>
        WriteLine($"{Glyph("✖", "x")} {text}", ConsoleColor.Red, error: true);

    public void Success(string text) =>
        WriteLine($"{Glyph("✔", "+")} {text}", ConsoleColor.Green);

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
        var spinner = Task.Run(() =>
        {
            var index = 0;
            var color = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Cyan;
            while (!cancellation.IsCancellationRequested)
            {
                Console.Write($"\r{frames[index++ % frames.Length]} {text}   ");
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
            var width = Math.Min(text.Length + 8, Width);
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

    public void ToolCall(string name, JsonElement args)
    {
        var rendered = args.GetRawText();
        if (rendered.Length > 280)
            rendered = rendered[..280] + "...";
        Write($"  {Glyph("◆", "*")} ", ConsoleColor.Cyan);
        Write(name, ConsoleColor.Cyan);
        WriteLine($"  {rendered}", ConsoleColor.DarkGray);
    }

    public void Thought(string text)
    {
        var first = text.Replace("\r\n", "\n").Split('\n')[0].Trim();
        if (first.Length == 0)
            return;
        if (first.Length > 200)
            first = first[..200] + "...";
        WriteLine($"  {Glyph("∴", "~")} {first}", ConsoleColor.DarkGray);
    }

    public void Observation(string text)
    {
        var truncated = text.Length <= 1600 ? text : text[..1600] + "\n...";
        var accent = truncated.StartsWith("ERROR", StringComparison.Ordinal) ||
                     truncated.StartsWith("DENIED", StringComparison.Ordinal)
            ? ConsoleColor.Red
            : ConsoleColor.DarkGray;
        Panel("observation", truncated, accent);
    }

    public bool Confirm(string question)
    {
        if (AutoApprove)
        {
            Warn($"auto-approved: {question}");
            return true;
        }
        Write($"{Glyph("?", "?")} {question} ", ConsoleColor.Yellow);
        Write("[y/N] ", ConsoleColor.DarkGray);
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return answer is "y" or "yes";
    }

    public void ReviewIssues(int round, IReadOnlyList<string> issues)
    {
        var body = string.Join(
            Environment.NewLine,
            issues.Select((issue, index) => $"{index + 1}. {issue}"));
        Panel(
            $"self-review {round} {Glyph("·", "-")} {issues.Count} issue(s) to fix",
            body,
            ConsoleColor.Yellow);
    }

    public void ReviewClean(int round) =>
        Success($"self-review {round} {Glyph("·", "-")} clean");

    public void ReviewCapped(int rounds) =>
        Warn($"Self-review reached the {rounds}-round limit; sending the best draft.");

    public void Final(string text)
    {
        WriteLine();
        var dashes = Math.Max(4, Width - 11);
        Write("─ CodeLoop ", ConsoleColor.Cyan);
        WriteLine(new string('─', dashes), ConsoleColor.DarkGray);
        WriteLine();

        var inCode = false;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                WriteLine(line, ConsoleColor.DarkGray);
                continue;
            }
            if (inCode)
                WriteLine(line, ConsoleColor.Gray);
            else if (line.StartsWith('#'))
                WriteLine(line, ConsoleColor.White);
            else
                WriteLine(line);
        }
        WriteLine();
    }

    public void Banner(string model, string workdir, string profile)
    {
        var body = string.Join(
            Environment.NewLine,
            $"local AI coding agent {Glyph("·", "-")} Ollama",
            "",
            $"model    {model}",
            $"profile  {profile}",
            $"workdir  {workdir}",
            "",
            $"/help for commands {Glyph("·", "-")} /exit to quit");
        Panel("CodeLoop", body);
    }
}
