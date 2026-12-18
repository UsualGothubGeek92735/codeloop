namespace ScriptGPT;

/// <summary>
/// Expands prompt shortcuts such as /debug and /ssh-debug into detailed tasks
/// for the agent. Unknown slash commands are passed through unchanged.
/// </summary>
public static class SlashCommands
{
    public const string Help = """
/debug [focus]     find and fix bugs, potential bugs and blockers
/ssh-debug [host]  diagnose and repair SSH (local or to a host)
/test              run the tests and fix failures
/review            review current changes for bugs
/security          security review of the project
/optimize          find and fix performance problems
/explain <thing>   explain code or a concept
/install <tool>    install a development tool
/scan              scan this machine for available tools
""";

    public static string Expand(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return input;
        var trimmed = input.TrimStart();
        if (!trimmed.StartsWith('/'))
            return input;

        var space = trimmed.IndexOf(' ');
        var name = (space < 0 ? trimmed : trimmed[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : trimmed[(space + 1)..].Trim();

        return name switch
        {
            "/debug" => Debug(rest),
            "/ssh-debug" or "/sshdebug" => SshDebug(rest),
            "/test" => Test(rest),
            "/review" => Review(rest),
            "/security" => Security(rest),
            "/optimize" => Optimize(rest),
            "/explain" => Explain(rest),
            "/install" => Install(rest),
            "/scan" => Scan(),
            _ => input,
        };
    }

    private static string Debug(string focus) =>
        "Debug this project end to end. Look for (1) bugs that already break it, " +
        "(2) potential bugs and edge cases, and (3) anything that stops it from building, " +
        "running or passing tests. Read the code first, reproduce the problems, fix them, " +
        "and run the tests after each fix. Verify every claim with a tool and do not stop at " +
        "the first bug. " +
        (focus.Length > 0 ? $"Focus especially on: {focus}." : "Cover the whole project.");

    private static string SshDebug(string host) =>
        "Debug SSH " + (host.Length > 0 ? $"to {host} " : "on this machine ") + "completely. " +
        "First call ssh_status, then check the OpenSSH client, ~/.ssh permissions, the key, the config, " +
        "ssh-agent, the SSH server status and connectivity. Use run_shell for local diagnostics " +
        "(ssh -V, ssh-add -l, ssh -vvv ...) and ssh_exec for the remote host if one was given. " +
        "Repair what you safely can (permissions, missing config entries, key loading); ask before " +
        "privileged changes. Finish with: what was broken, what you fixed, and anything that still " +
        "needs the user. Target: " + (host.Length > 0 ? host : "the local machine only") + ".";

    private static string Test(string extra) =>
        "Run the full test suite for this project, diagnose every failure, fix the causes, and run it " +
        "again until it passes. Do not weaken or delete tests to make them pass. " +
        (extra.Length > 0 ? $"Extra context: {extra}." : "");

    private static string Review(string extra) =>
        "Review the current repository changes for bugs, regressions, missing validation, security " +
        "problems and style issues. Read the diff and the affected files, then fix the real problems " +
        "and re-run the tests. " +
        (extra.Length > 0 ? $"Extra context: {extra}." : "");

    private static string Security(string extra) =>
        "Do a security review of this project: secrets in the tree, injection risks, unsafe path or " +
        "process handling, permission mistakes, dangerous defaults and dependency problems. Fix what " +
        "you can and report anything that needs a decision. " +
        (extra.Length > 0 ? $"Extra context: {extra}." : "");

    private static string Optimize(string extra) =>
        "Profile and optimize this project. Find the real bottlenecks first (do not guess), fix them, " +
        "and verify with measurements or tests. Keep the code correct and readable. " +
        (extra.Length > 0 ? $"Focus: {extra}." : "");

    private static string Explain(string subject) =>
        subject.Length == 0
            ? "Explain what this project does, how it is structured, and how the pieces fit together."
            : $"Explain this clearly, with examples where useful: {subject}";

    private static string Install(string tool) =>
        tool.Length == 0
            ? "Scan the environment and tell me which development tools are missing, then offer to install them."
            : $"Install the development tool '{tool}' for this machine using install_tool, then verify it works with a version command.";

    private static string Scan() =>
        "Scan this machine for available languages, runtimes, developer tools and package managers, " +
        "summarize what is available, and point out anything important that is missing.";
}
