using System.Diagnostics;

namespace CodeLoop;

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
            var psi = new ProcessStartInfo
            {
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (OperatingSystem.IsWindows())
            {
                psi.FileName = "cmd.exe";
                psi.ArgumentList.Add("/d");
                psi.ArgumentList.Add("/s");
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(command);
            }
            else
            {
                psi.FileName = "/bin/sh";
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(command);
            }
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
                $"cwd: {cwd}{Environment.NewLine}" +
                $"stdout:{Environment.NewLine}{(output.Length > 0 ? output : "(empty)")}{Environment.NewLine}" +
                $"stderr:{Environment.NewLine}{(error.Length > 0 ? error : "(empty)")}";
        }

        return new[]
        {
            new Tool(
                "run_shell",
                "Run a non-interactive shell command on this computer. Windows uses cmd.exe, others use /bin/sh.",
                new Dictionary<string, string>
                {
                    ["command"] = "str",
                    ["cwd"] = "str | null",
                    ["timeout"] = "int seconds = 120",
                },
                RunShell,
                Dangerous: false),
        };
    }
}
