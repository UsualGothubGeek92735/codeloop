using System.Diagnostics;

namespace ScriptGPT;

public static class ShellTools
{
    public static IEnumerable<Tool> Build(string workdir)
    {
        workdir = Path.GetFullPath(workdir);

        string RunShell(ToolArgs args)
        {
            var command = args.RequireString("command");
            if (string.IsNullOrWhiteSpace(command))
                throw new ToolException("command must not be empty");

            var cwdArg = args.GetString("cwd");
            var cwd = cwdArg is null
                ? workdir
                : Path.GetFullPath(Path.IsPathRooted(cwdArg) ? cwdArg : Path.Combine(workdir, cwdArg));
            if (!Directory.Exists(cwd))
                throw new ToolException($"Working directory not found: {cwd}");

            var timeout = Math.Clamp(args.GetInt("timeout", 120), 1, 600);
            var requested = (args.GetString("shell") ?? "auto").Trim().ToLowerInvariant();
            var (fileName, shellArgs) = ResolveShell(requested);

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in shellArgs)
                psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add(command);
            psi.Environment["PAGER"] = "cat";
            psi.Environment["GIT_PAGER"] = "cat";
            psi.Environment["TERM"] = "dumb";

            using var process = Process.Start(psi)
                ?? throw new ToolException("Could not start the shell");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeout * 1000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return $"Command timed out after {timeout}s: {command}";
            }

            var output = stdout.GetAwaiter().GetResult();
            var error = stderr.GetAwaiter().GetResult();
            if (output.Length > 20000)
                output = output[^20000..];
            if (error.Length > 8000)
                error = error[^8000..];

            return
                $"exit_code: {process.ExitCode}{Environment.NewLine}" +
                $"shell: {Path.GetFileName(fileName)}{Environment.NewLine}" +
                $"cwd: {cwd}{Environment.NewLine}" +
                $"stdout:{Environment.NewLine}{(output.Length > 0 ? output : "(empty)")}{Environment.NewLine}" +
                $"stderr:{Environment.NewLine}{(error.Length > 0 ? error : "(empty)")}";
        }

        return new[]
        {
            new Tool(
                "run_shell",
                "Run a non-interactive command on this computer. shell=cmd, powershell or pwsh on Windows; sh, bash or zsh elsewhere.",
                new Dictionary<string, string>
                {
                    ["command"] = "str",
                    ["cwd"] = "str | null",
                    ["timeout"] = "int seconds = 120",
                    ["shell"] = "str = 'auto'",
                },
                RunShell,
                Dangerous: false),
        };
    }

    private static (string File, IReadOnlyList<string> Args) ResolveShell(string requested)
    {
        if (OperatingSystem.IsWindows())
        {
            if (requested is "auto" or "cmd" or "cmd.exe" or "command")
                return ("cmd.exe", new[] { "/d", "/s", "/c" });
            if (requested is "powershell" or "ps" or "powershell.exe")
            {
                var powershell = Exec.FindOnPath("powershell")
                    ?? throw new ToolException("Windows PowerShell was not found.");
                return (powershell, new[] { "-NoProfile", "-NonInteractive", "-Command" });
            }
            if (requested is "pwsh" or "pwsh.exe")
            {
                var pwsh = Exec.FindOnPath("pwsh")
                    ?? throw new ToolException("PowerShell 7 (pwsh) was not found.");
                return (pwsh, new[] { "-NoProfile", "-NonInteractive", "-Command" });
            }
        }
        else
        {
            if (requested is "auto" or "sh" or "shell")
                return ("/bin/sh", new[] { "-c" });
            if (requested == "bash")
            {
                var bash = Exec.FindOnPath("bash")
                    ?? throw new ToolException("bash was not found.");
                return (bash, new[] { "-c" });
            }
            if (requested == "zsh")
            {
                var zsh = Exec.FindOnPath("zsh")
                    ?? throw new ToolException("zsh was not found.");
                return (zsh, new[] { "-c" });
            }
        }

        throw new ToolException(
            $"Unsupported shell '{requested}' on this system. Use auto, " +
            (OperatingSystem.IsWindows() ? "cmd, powershell or pwsh." : "sh, bash or zsh."));
    }
}
