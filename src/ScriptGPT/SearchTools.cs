using System.Text.RegularExpressions;

namespace ScriptGPT;

public static class SearchTools
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "bin", "obj", "node_modules", "dist", "build", "publish",
        ".venv", "venv", "__pycache__", ".idea", ".vs", "target",
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp", ".zip", ".gz", ".tar",
        ".7z", ".rar", ".exe", ".dll", ".so", ".dylib", ".pdf", ".mp3", ".mp4", ".mov",
        ".woff", ".woff2", ".ttf", ".otf", ".db", ".sqlite", ".nupkg",
    };

    public static IEnumerable<Tool> Build(string workdir)
    {
        workdir = Path.GetFullPath(workdir);

        string Search(ToolArgs args)
        {
            var pattern = args.RequireString("pattern");
            var include = args.GetString("include") ?? "*";
            var limit = Math.Clamp(args.GetInt("max_results", 50), 1, 200);
            Regex regex;
            try
            {
                regex = new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException ex)
            {
                throw new ToolException("invalid regex: " + ex.Message);
            }

            var results = new List<string>();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(workdir, include, SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                throw new ToolException($"Could not search files: {ex.Message}");
            }

            foreach (var file in files)
            {
                if (results.Count >= limit)
                    break;
                if (IsSkipped(file) || BinaryExtensions.Contains(Path.GetExtension(file)))
                    continue;
                try
                {
                    if (new FileInfo(file).Length > 2_000_000)
                        continue;
                    var lineNumber = 0;
                    foreach (var line in File.ReadLines(file))
                    {
                        lineNumber++;
                        if (!regex.IsMatch(line))
                            continue;
                        var preview = line.Trim();
                        if (preview.Length > 300)
                            preview = preview[..300] + "...";
                        results.Add($"{Path.GetRelativePath(workdir, file)}:{lineNumber}: {preview}");
                        if (results.Count >= limit)
                            break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RegexMatchTimeoutException)
                {
                    // Skip unreadable or pathological files.
                }
            }

            if (results.Count == 0)
                return "No matches.";
            var output = string.Join(Environment.NewLine, results);
            return results.Count >= limit ? output + $"{Environment.NewLine}... limit reached" : output;
        }

        return new[]
        {
            new Tool(
                "search_files",
                "Search file contents in the working directory with a regular expression (like grep).",
                new Dictionary<string, string>
                {
                    ["pattern"] = "str regex",
                    ["include"] = "str glob = '*'",
                    ["max_results"] = "int = 50",
                },
                Search),
        };
    }

    private static bool IsSkipped(string file)
    {
        var directory = Path.GetDirectoryName(file);
        while (!string.IsNullOrEmpty(directory))
        {
            if (SkippedDirectories.Contains(Path.GetFileName(directory)))
                return true;
            directory = Path.GetDirectoryName(directory);
        }
        return false;
    }
}
