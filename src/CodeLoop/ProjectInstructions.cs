namespace CodeLoop;

public static class ProjectInstructions
{
    public static string? Load(string workdir)
    {
        foreach (var name in new[] { "CODELOOP.md", "AGENTS.md" })
        {
            var path = Path.Combine(workdir, name);
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        return null;
    }
}
