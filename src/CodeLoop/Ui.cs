namespace CodeLoop;

public interface IAgentUi
{
    T Status<T>(string text, Func<T> action);
    void Warn(string text);
    void ToolCall(string name, System.Text.Json.JsonElement args);
    void Observation(string text);
    bool Confirm(string question);
    void ReviewIssues(int round, IReadOnlyList<string> issues);
    void ReviewClean(int round);
    void ReviewCapped(int rounds);
}

public sealed class Ui : IAgentUi
{
    private readonly bool _color;
    public bool AutoApprove { get; set; }

    public Ui(bool autoApprove = false)
    {
        AutoApprove = autoApprove;
        _color = !Console.IsOutputRedirected &&
                 Environment.GetEnvironmentVariable("NO_COLOR") is null &&
                 Environment.GetEnvironmentVariable("TERM") != "dumb";
    }

    public T Status<T>(string text, Func<T> action)
    {
        if (!_color || Console.IsOutputRedirected)
            return action();

        Console.Write(text + " ...");
        try
        {
            return action();
        }
        finally
        {
            var width = text.Length + 8;
            Console.Write("\r" + new string(' ', width) + "\r");
        }
    }

    private void WriteLine(string text, ConsoleColor? color = null, bool error = false)
    {
        var writer = error ? Console.Error : Console.Out;
        if (!_color || color is null)
        {
            writer.WriteLine(text);
            return;
        }
        var previous = Console.ForegroundColor;
        Console.ForegroundColor = color.Value;
        writer.WriteLine(text);
        Console.ForegroundColor = previous;
    }

    public void Info(string text) => WriteLine(text);

    public void Warn(string text) => WriteLine("! " + text, ConsoleColor.Yellow);

    public void Error(string text) => WriteLine("x " + text, ConsoleColor.Red, error: true);

    public void Panel(string title, string body)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var width = Math.Min(
            Math.Max(title.Length, lines.Max(line => line.Length)) + 2,
            Math.Max(20, Console.WindowWidth - 4));
        var border = "+" + new string('-', width) + "+";
        WriteLine(border, ConsoleColor.Cyan);
        WriteLine("| " + title.PadRight(width - 1) + "|", ConsoleColor.Cyan);
        WriteLine("|" + new string(' ', width) + "|", ConsoleColor.Cyan);
        var inner = Math.Max(1, width - 2);
        foreach (var line in lines)
        {
            var remaining = line;
            if (remaining.Length == 0)
            {
                WriteLine("|" + new string(' ', width) + "|");
                continue;
            }
            while (remaining.Length > 0)
            {
                var take = Math.Min(inner, remaining.Length);
                if (take < remaining.Length)
                {
                    var space = remaining.LastIndexOf(' ', take);
                    if (space > inner / 3)
                        take = space;
                }
                var chunk = remaining[..take];
                WriteLine("| " + chunk.PadRight(width - 1) + "|");
                remaining = remaining[take..].TrimStart();
            }
        }
        WriteLine(border, ConsoleColor.Cyan);
    }

    public void ToolCall(string name, System.Text.Json.JsonElement args)
    {
        var rendered = args.GetRawText();
        if (rendered.Length > 500)
            rendered = rendered[..500] + "...";
        WriteLine($"-> {name} {rendered}", ConsoleColor.Cyan);
    }

    public void Observation(string text)
    {
        var preview = text.Length <= 1500 ? text : text[..1500] + "\n...";
        WriteLine("observation:", ConsoleColor.DarkGray);
        foreach (var line in preview.Replace("\r\n", "\n").Split('\n'))
            WriteLine("  " + line, ConsoleColor.DarkGray);
    }

    public bool Confirm(string question)
    {
        if (AutoApprove)
        {
            Warn($"auto-approved: {question}");
            return true;
        }
        Console.Write(question + " [y/N] ");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return answer is "y" or "yes";
    }

    public void ReviewIssues(int round, IReadOnlyList<string> issues)
    {
        WriteLine($"self-review {round}: {issues.Count} issue(s) to fix", ConsoleColor.Yellow);
        foreach (var issue in issues)
            WriteLine("  - " + issue, ConsoleColor.Yellow);
    }

    public void ReviewClean(int round) => WriteLine($"self-review {round}: clean", ConsoleColor.Green);

    public void ReviewCapped(int rounds) =>
        Warn($"Self-review reached the {rounds}-round limit; sending the best draft.");

    public void Final(string text)
    {
        Console.WriteLine();
        Console.WriteLine(text);
        Console.WriteLine();
    }

    public void Banner(string model)
    {
        Panel(
            "CodeLoop - local AI coding agent",
            $"model: {model}{Environment.NewLine}" +
            $"commands: /help, /models, /model <name>, /exit");
    }

    public void Help(string text) => Console.WriteLine(text);
}
