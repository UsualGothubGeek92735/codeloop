using System.Text;

namespace ScriptGPT;

public static class FileTools
{
    public static IEnumerable<Tool> Build(string workdir)
    {
        workdir = Path.GetFullPath(workdir);

        string Resolve(string path)
        {
            var expanded = path.Trim();
            if (expanded == "~" || expanded.StartsWith("~/") || expanded.StartsWith("~\\"))
            {
                expanded = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    expanded.TrimStart('~').TrimStart('/', '\\'));
            }
            return Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded : Path.Combine(workdir, expanded));
        }

        string ReadFile(ToolArgs args)
        {
            var target = Resolve(args.RequireString("path"));
            if (!File.Exists(target))
                throw new ToolException($"File not found: {target}. Use list_dir on the parent folder to find the right name.");
            var start = Math.Max(1, args.GetInt("start_line", 1));
            var limit = Math.Clamp(args.GetInt("max_lines", 400), 1, 2000);
            var lines = File.ReadAllLines(target);
            var slice = lines.Skip(start - 1).Take(limit).ToArray();
            var numbered = string.Join(
                Environment.NewLine,
                slice.Select((line, index) => $"{start + index,5}: {line}"));
            var remaining = lines.Length - (start - 1 + slice.Length);
            if (remaining > 0)
                numbered += $"{Environment.NewLine}... {remaining} more line(s)";
            return numbered.Length > 0 ? numbered : "(empty file)";
        }

        string WriteFile(ToolArgs args)
        {
            var target = Resolve(args.RequireString("path"));
            var content = args.RequireString("content");
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            File.WriteAllText(target, content, new System.Text.UTF8Encoding(false));
            EditorIntegration.Open(target);
            return $"Wrote {content.Length} chars to {target}";
        }

        string EditFile(ToolArgs args)
        {
            var target = Resolve(args.RequireString("path"));
            var oldText = args.RequireString("old");
            var newText = args.RequireString("new");
            var replaceAll = args.GetBool("replace_all", false);
            if (!File.Exists(target))
                throw new ToolException($"File not found: {target}. Use list_dir on the parent folder to find the right name.");

            var text = File.ReadAllText(target);
            var count = CountOccurrences(text, oldText);
            if (count == 0)
                throw new ToolException("old text was not found in the file. Read it first with read_file and copy the exact text.");
            if (count > 1 && !replaceAll)
                throw new ToolException($"old text occurs {count} times; add context or set replace_all=true");

            var updated = replaceAll
                ? text.Replace(oldText, newText)
                : ReplaceFirst(text, oldText, newText);
            File.WriteAllText(target, updated, new System.Text.UTF8Encoding(false));
            EditorIntegration.Open(target);
            return $"Edited {target} ({(replaceAll ? count : 1)} replacement(s))";
        }

        string ListDir(ToolArgs args)
        {
            var target = Resolve(args.GetString("path") ?? ".");
            if (!Directory.Exists(target))
                throw new ToolException($"Not a directory: {target}");
            var entries = new DirectoryInfo(target)
                .EnumerateFileSystemInfos()
                .OrderBy(entry => entry is DirectoryInfo ? 0 : 1)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Take(500)
                .ToList();
            var lines = new List<string> { target + Path.DirectorySeparatorChar };
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo)
                    lines.Add($"  [dir]  {entry.Name}/");
                else if (entry is FileInfo file)
                    lines.Add($"  [file] {entry.Name}  ({file.Length} bytes)");
            }
            return string.Join(Environment.NewLine, lines);
        }

        string MakeDir(ToolArgs args)
        {
            var target = Resolve(args.RequireString("path"));
            Directory.CreateDirectory(target);
            return $"Created directory {target}";
        }

        string DeletePath(ToolArgs args)
        {
            var target = Resolve(args.RequireString("path"));
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            else if (File.Exists(target))
                File.Delete(target);
            else
                throw new ToolException($"Path not found: {target}");
            return $"Deleted {target}";
        }

        return new[]
        {
            new Tool(
                "read_file",
                "Read a text file with line numbers. Use start_line/max_lines for big files.",
                new Dictionary<string, string>
                {
                    ["path"] = "str",
                    ["start_line"] = "int = 1",
                    ["max_lines"] = "int = 400",
                },
                ReadFile),
            new Tool(
                "write_file",
                "Create or overwrite a file with text. Parent directories are created.",
                new Dictionary<string, string> { ["path"] = "str", ["content"] = "str" },
                WriteFile),
            new Tool(
                "edit_file",
                "Replace exact text in a file. old must be unique unless replace_all=true.",
                new Dictionary<string, string>
                {
                    ["path"] = "str",
                    ["old"] = "str",
                    ["new"] = "str",
                    ["replace_all"] = "bool = false",
                },
                EditFile),
            new Tool(
                "list_dir",
                "List files and directories at a path.",
                new Dictionary<string, string> { ["path"] = "str = '.'" },
                ListDir),
            new Tool(
                "make_dir",
                "Create a directory (and parents).",
                new Dictionary<string, string> { ["path"] = "str" },
                MakeDir),
            new Tool(
                "delete_path",
                "Delete a file or directory recursively. Use only when the user asked for deletion.",
                new Dictionary<string, string> { ["path"] = "str" },
                DeletePath,
                Dangerous: true),
        };
    }

    private static int CountOccurrences(string text, string needle)
    {
        if (needle.Length == 0)
            return 0;
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string ReplaceFirst(string text, string oldText, string newText)
    {
        var index = text.IndexOf(oldText, StringComparison.Ordinal);
        return index < 0 ? text : text[..index] + newText + text[(index + oldText.Length)..];
    }
}
