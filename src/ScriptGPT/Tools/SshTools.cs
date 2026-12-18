using System.Text.RegularExpressions;

namespace ScriptGPT;

public static class SshTools
{
    public static IEnumerable<Tool> Build(string workdir)
    {
        workdir = Path.GetFullPath(workdir);

        string LocalPath(string path)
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

        string SshExec(ToolArgs args)
        {
            var host = args.RequireString("host");
            var command = args.RequireString("command");
            var timeout = Math.Clamp(args.GetInt("timeout", 60), 1, 600);
            var result = RunSsh(host, command, timeout);
            var stdout = Truncate(result.Stdout, 20000);
            var stderr = Truncate(result.Stderr, 8000);
            var hint = result.Code == 255
                ? $"{Environment.NewLine}hint: the SSH connection or authentication failed. Check the host and run `scriptgpt ssh-setup user@host` if needed."
                : result.Stderr.Contains("No such file", StringComparison.OrdinalIgnoreCase)
                    ? $"{Environment.NewLine}hint: a remote path does not exist. List it with: ssh_exec host=\"...\" command=\"ls -la <dir>\"."
                    : "";
            return
                $"host: {host}{Environment.NewLine}" +
                $"exit_code: {result.Code}{Environment.NewLine}" +
                $"stdout:{Environment.NewLine}{(stdout.Length > 0 ? stdout : "(empty)")}{Environment.NewLine}" +
                $"stderr:{Environment.NewLine}{(stderr.Length > 0 ? stderr : "(empty)")}{hint}";
        }

        string SendFile(ToolArgs args)
        {
            var host = args.RequireString("host");
            var source = LocalPath(args.RequireString("local_path"));
            var remotePath = args.RequireString("remote_path").Replace('\\', '/');
            if (!File.Exists(source))
                throw new ToolException($"Local file not found: {source}");

            var parent = remotePath.Contains('/') ? remotePath[..remotePath.LastIndexOf('/')] : "";
            if (parent.Length > 0 && parent != "." && parent != "~")
            {
                var mkdir = RunSsh(host, $"mkdir -p -- {RemoteShellArg(parent)}", 60);
                if (mkdir.Code != 0)
                    throw new ToolException($"Could not create remote directory: {mkdir.Stderr.Trim()}");
            }

            var result = RunScp(host, new[] { source, $"{RemoteTarget(host)}:{remotePath}" }, download: false);
            if (result.Code != 0)
            {
                var hint = result.Stderr.Contains("No such file", StringComparison.OrdinalIgnoreCase)
                    ? " (hint: verify the local file and the remote directory with list_dir / ssh_exec `ls -la`)"
                    : "";
                throw new ToolException($"scp failed: {result.Stderr.Trim()}{hint}");
            }
            return $"Uploaded {source} -> {host}:{remotePath} ({new FileInfo(source).Length} bytes)";
        }

        string DownloadFile(ToolArgs args)
        {
            var host = args.RequireString("host");
            var remotePath = args.RequireString("remote_path");
            var destination = LocalPath(args.RequireString("local_path"));
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            var check = RunSsh(host, $"test -e {ShellQuote(remotePath)}", 30);
            if (check.Code != 0)
                throw new ToolException(
                    $"Remote file not found: {host}:{remotePath}. Use ssh_exec with `ls -la <dir>` to find the correct path.");

            var result = RunScp(host, new[] { $"{RemoteTarget(host)}:{remotePath}", destination }, download: true);
            if (result.Code != 0)
                throw new ToolException($"scp failed: {result.Stderr.Trim()}");
            return $"Downloaded {host}:{remotePath} -> {destination} ({new FileInfo(destination).Length} bytes)";
        }

        return new[]
        {
            new Tool(
                "ssh_exec",
                "Run a command on a remote computer over SSH. Host can be a ~/.ssh/config alias, user@host, or host:port.",
                new Dictionary<string, string>
                {
                    ["host"] = "str",
                    ["command"] = "str",
                    ["timeout"] = "int seconds = 60",
                    ["key_filename"] = "str | null (ignored; OpenSSH config is used)",
                },
                SshExec,
                Dangerous: false),
            new Tool(
                "ssh_send_file",
                "Copy a local file to a remote computer with SCP/SSH. Remote parent directories are created.",
                new Dictionary<string, string>
                {
                    ["host"] = "str",
                    ["local_path"] = "str",
                    ["remote_path"] = "str",
                },
                SendFile,
                Dangerous: false),
            new Tool(
                "ssh_download_file",
                "Copy a file from a remote computer to this one with SCP/SSH.",
                new Dictionary<string, string>
                {
                    ["host"] = "str",
                    ["remote_path"] = "str",
                    ["local_path"] = "str",
                },
                DownloadFile),
        };
    }

    private static (string Target, int? Port) ParseHost(string host)
    {
        var value = host.Trim();
        var colon = value.LastIndexOf(':');
        if (colon > 0 && int.TryParse(value[(colon + 1)..], out var port))
            return (value[..colon], port);
        return (value, null);
    }

    private static string RemoteTarget(string host)
    {
        var (target, port) = ParseHost(host);
        return target;
    }

    private static (int Code, string Stdout, string Stderr) RunSsh(string host, string command, int timeoutSeconds)
    {
        var ssh = Exec.FindOnPath("ssh")
            ?? throw new ToolException("OpenSSH client (ssh) was not found. Install OpenSSH and try again.");
        var (target, port) = ParseHost(host);
        var args = new List<string>
        {
            "-o", "ConnectTimeout=15",
            "-o", "ServerAliveInterval=15",
            "-o", "ServerAliveCountMax=2",
        };
        if (port is not null)
        {
            args.Add("-p");
            args.Add(port.Value.ToString());
        }
        args.Add(target);
        args.Add(command);
        return RunWithPasswordSupport(ssh, args, timeoutSeconds);
    }

    private static (int Code, string Stdout, string Stderr) RunScp(string host, string[] paths, bool download)
    {
        var scp = Exec.FindOnPath("scp")
            ?? throw new ToolException("OpenSSH client (scp) was not found. Install OpenSSH and try again.");
        var (_, port) = ParseHost(host);
        var args = new List<string> { "-o", "ConnectTimeout=15" };
        if (port is not null)
        {
            args.Add("-P");
            args.Add(port.Value.ToString());
        }
        args.AddRange(paths);
        return RunWithPasswordSupport(scp, args, 600);
    }

    private static (int Code, string Stdout, string Stderr) RunWithPasswordSupport(
        string executable,
        List<string> args,
        int timeoutSeconds)
    {
        var password = Environment.GetEnvironmentVariable("SCRIPTGPT_SSH_PASSWORD");
        if (!string.IsNullOrEmpty(password) && Exec.FindOnPath("sshpass") is { } sshpass)
        {
            args.Insert(0, "-e");
            return Exec.Capture(
                sshpass,
                args,
                timeoutMs: timeoutSeconds * 1000,
                environment: new Dictionary<string, string> { ["SSHPASS"] = password });
        }
        return Exec.Capture(executable, args, timeoutMs: timeoutSeconds * 1000);
    }

    private static string RemoteShellArg(string path)
    {
        if (path == "~")
            return "\"$HOME\"";
        if (path.StartsWith("~/"))
            return "\"$HOME\"/" + ShellQuote(path[2..]);
        return ShellQuote(path);
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
