using System.Diagnostics;

namespace ScriptGPT;

public static class SshSetup
{
    /// <summary>
    /// Prepare SSH for the user: verify the OpenSSH client, create ~/.ssh, generate a key
    /// if needed, write a starter config, load the key into ssh-agent, and check/enable the
    /// SSH server. Optionally installs the public key on a remote host.
    /// </summary>
    public static bool Run(Ui ui, string? remoteHost = null, bool enableServer = false)
    {
        ui.Panel("SSH setup", "Checking the SSH client, keys, config, agent and server.");
        var ok = true;

        if (!EnsureClient(ui))
        {
            ui.Error("OpenSSH client is required. Install it and run this again.");
            return false;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sshDir = Path.Combine(home, ".ssh");
        try
        {
            Directory.CreateDirectory(sshDir);
            SetMode(sshDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception ex)
        {
            ui.Error($"Could not create {sshDir}: {ex.Message}");
            return false;
        }

        var key = FindOrCreateKey(ui, sshDir);
        if (key is null)
        {
            ok = false;
        }
        else
        {
            EnsureConfig(ui, sshDir);
            AddToAgent(ui, key);
            var publicKey = key + ".pub";
            if (File.Exists(publicKey))
            {
                var text = File.ReadAllText(publicKey).Trim();
                ui.Info($"Public key ({publicKey}):");
                ui.Info(text);
                CopyToClipboard(text, ui);
            }
            if (!string.IsNullOrWhiteSpace(remoteHost))
                InstallOnRemote(ui, remoteHost, publicKey);
        }

        if (!CheckServer(ui, enableServer))
            ok = false;

        var report = StatusReport();
        ui.Panel("SSH status", report);
        if (ok)
            ui.Success("SSH setup complete.");
        else
            ui.Warn("SSH setup finished with warnings above.");
        return ok;
    }

    /// <summary>
    /// Non-interactive SSH basics for startup: verify the client, ensure ~/.ssh, a key,
    /// a starter config and the agent key. Does not change the SSH server.
    /// </summary>
    public static bool EnsureBasics(Ui ui)
    {
        if (Exec.FindOnPath("ssh") is null)
        {
            ui.Warn("OpenSSH client not found. Run `scriptgpt ssh-setup` to install it.");
            return false;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sshDir = Path.Combine(home, ".ssh");
        try
        {
            Directory.CreateDirectory(sshDir);
            SetMode(sshDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception ex)
        {
            ui.Warn($"Could not prepare {sshDir}: {ex.Message}");
            return false;
        }

        var key = FindOrCreateKey(ui, sshDir);
        if (key is null)
            return false;
        EnsureConfig(ui, sshDir);
        AddToAgent(ui, key);
        return true;
    }

    /// <summary>Read-only SSH status used by `scriptgpt doctor`.</summary>
    public static string StatusReport()
    {
        var lines = new List<string>();
        var ssh = Exec.FindOnPath("ssh");
        lines.Add($"client:  {(ssh is null ? "NOT FOUND" : ssh)}");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sshDir = Path.Combine(home, ".ssh");
        var key = new[] { "id_ed25519", "id_ecdsa", "id_rsa" }
            .Select(name => Path.Combine(sshDir, name))
            .FirstOrDefault(File.Exists);
        lines.Add($"key:     {key ?? "missing (run `scriptgpt ssh-setup`)"}");
        var config = Path.Combine(sshDir, "config");
        lines.Add($"config:  {(File.Exists(config) ? config : "missing (optional)")}");
        lines.Add($"agent:   {(AgentActive(out var agentDetail) ? "active" : "inactive")} ({agentDetail})");
        lines.Add($"server:  {ServerSummary()}");
        return string.Join(Environment.NewLine, lines);
    }

    private static bool EnsureClient(Ui ui)
    {
        var ssh = Exec.FindOnPath("ssh");
        var keygen = Exec.FindOnPath("ssh-keygen");
        if (ssh is not null && keygen is not null)
        {
            var version = Exec.Capture(ssh, new[] { "-V" });
            var text = (version.Stderr + version.Stdout).Trim();
            ui.Success($"SSH client: {(text.Length > 0 ? text : ssh)}");
            return true;
        }

        ui.Warn("The OpenSSH client is not installed.");
        bool installed;
        if (OperatingSystem.IsWindows())
        {
            if (!ui.Confirm("Install the Windows OpenSSH client? (admin required)"))
                return false;
            installed = ElevatedPowerShell(
                ui,
                "Add-WindowsCapability -Online -Name OpenSSH.Client~~~~0.0.1.0");
        }
        else if (OperatingSystem.IsMacOS())
        {
            ui.Info("Run: xcode-select --install");
            return false;
        }
        else if (OperatingSystem.IsLinux())
        {
            if (!ui.Confirm("Install the OpenSSH client? (sudo required)"))
                return false;
            installed = InstallLinuxPackage(ui, new Dictionary<string, string>
            {
                ["apt"] = "openssh-client",
                ["dnf"] = "openssh-clients",
                ["yum"] = "openssh-clients",
                ["pacman"] = "openssh",
                ["zypper"] = "openssh-clients",
                ["apk"] = "openssh",
                ["xbps"] = "openssh",
                ["emerge"] = "net-misc/openssh",
            });
        }
        else
        {
            ui.Info("Install the OpenSSH client with your package manager.");
            return false;
        }

        if (!installed)
            return false;
        return Exec.FindOnPath("ssh") is not null && Exec.FindOnPath("ssh-keygen") is not null;
    }

    private static string? FindOrCreateKey(Ui ui, string sshDir)
    {
        foreach (var name in new[] { "id_ed25519", "id_ecdsa", "id_rsa" })
        {
            var path = Path.Combine(sshDir, name);
            if (File.Exists(path))
            {
                ui.Success($"SSH key: {path}");
                return path;
            }
        }

        var keygen = Exec.FindOnPath("ssh-keygen");
        if (keygen is null)
        {
            ui.Warn("ssh-keygen was not found, so no key could be generated.");
            return null;
        }

        var keyPath = Path.Combine(sshDir, "id_ed25519");
        var result = Exec.Capture(keygen, new[]
        {
            "-t", "ed25519",
            "-N", "",
            "-f", keyPath,
            "-C", $"scriptgpt@{Environment.MachineName}",
        }, timeoutMs: 60_000);

        if (result.Code != 0 || !File.Exists(keyPath))
        {
            ui.Error($"ssh-keygen failed: {result.Stderr.Trim()}");
            return null;
        }

        SetMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        ui.Success($"Created a new SSH key: {keyPath}");
        return keyPath;
    }

    private static void EnsureConfig(Ui ui, string sshDir)
    {
        var config = Path.Combine(sshDir, "config");
        if (File.Exists(config))
        {
            ui.Info($"SSH config: {config}");
            return;
        }

        var lines = new List<string> { "Host *", "    AddKeysToAgent yes" };
        if (OperatingSystem.IsMacOS())
            lines.Add("    UseKeychain yes");
        lines.Add("    ServerAliveInterval 60");
        lines.Add("    ServerAliveCountMax 3");
        File.WriteAllText(config, string.Join(Environment.NewLine, lines) + Environment.NewLine);
        SetMode(config, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        ui.Success($"Created SSH config: {config}");
    }

    private static void AddToAgent(Ui ui, string key)
    {
        var sshAdd = Exec.FindOnPath("ssh-add");
        if (sshAdd is null)
        {
            ui.Warn("ssh-add was not found; SSH still uses the key file directly.");
            return;
        }

        if (!AgentActive(out var detail))
        {
            ui.Warn($"ssh-agent is not active ({detail}).");
            if (OperatingSystem.IsWindows())
                RunPowerShell(ui, "Get-Service ssh-agent | Set-Service -StartupType Automatic; Start-Service ssh-agent");
            else
                ui.Info($"To enable it: eval \"$(ssh-agent -s)\" && ssh-add \"{key}\"");
            if (!AgentActive(out _))
                return;
        }

        var args = new List<string>();
        if (OperatingSystem.IsMacOS())
            args.Add("--apple-use-keychain");
        args.Add(key);
        var code = Exec.Interactive(sshAdd, args);
        if (code == 0)
            ui.Success("SSH key loaded into ssh-agent.");
        else
            ui.Warn("Could not add the key to ssh-agent; SSH still uses the key file directly.");
    }

    private static bool AgentActive(out string detail)
    {
        var sshAdd = Exec.FindOnPath("ssh-add");
        if (sshAdd is null)
        {
            detail = "ssh-add not found";
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            var status = Exec.Capture("powershell", new[]
            {
                "-NoProfile", "-Command",
                "(Get-Service ssh-agent -ErrorAction SilentlyContinue).Status",
            });
            detail = $"ssh-agent service: {(status.Stdout.Trim() is { Length: > 0 } value ? value : "not installed")}";
            return status.Stdout.Trim().Equals("Running", StringComparison.OrdinalIgnoreCase);
        }

        var socket = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK");
        if (string.IsNullOrEmpty(socket))
        {
            detail = "SSH_AUTH_SOCK is not set";
            return false;
        }

        var list = Exec.Capture(sshAdd, new[] { "-l" });
        detail = list.Code switch
        {
            0 => "running with keys",
            1 => "running, no keys loaded",
            _ => "not reachable",
        };
        return list.Code is 0 or 1;
    }

    private static bool CheckServer(Ui ui, bool enable)
    {
        if (OperatingSystem.IsWindows())
        {
            var status = Exec.Capture("powershell", new[]
            {
                "-NoProfile", "-Command",
                "$s = Get-Service sshd -ErrorAction SilentlyContinue; if ($s) { \"$($s.Status)|$($s.StartType)\" } else { 'missing' }",
            });
            var text = status.Stdout.Trim();
            if (text.StartsWith("Running", StringComparison.OrdinalIgnoreCase))
            {
                ui.Success("SSH server (sshd): running");
                return true;
            }
            ui.Warn($"SSH server (sshd): {(text.Length > 0 ? text : "not installed")}");
            if (!enable && !ui.Confirm("Enable and start the Windows OpenSSH server? (admin required)"))
                return false;
            var script =
                "Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0; " +
                "Set-Service sshd -StartupType Automatic; Start-Service sshd; " +
                "if (-not (Get-NetFirewallRule -Name sshd -ErrorAction SilentlyContinue)) { " +
                "New-NetFirewallRule -Name sshd -DisplayName 'OpenSSH Server' -Enabled True " +
                "-Direction Inbound -Protocol TCP -Action Allow -LocalPort 22 }";
            return ElevatedPowerShell(ui, script);
        }

        if (OperatingSystem.IsMacOS())
        {
            ui.Info("SSH server (Remote Login) status requires sudo to query.");
            if (!enable && !ui.Confirm("Enable Remote Login (SSH server) on this Mac? (sudo required)"))
                return false;
            var macCode = Exec.Interactive("sudo", new[] { "systemsetup", "-setremotelogin", "on" });
            if (macCode == 0)
                ui.Success("SSH server (Remote Login): enabled");
            else
                ui.Warn("Could not enable Remote Login.");
            return macCode == 0;
        }

        var service = DetectLinuxSshService();
        if (service is null)
        {
            ui.Warn("SSH server (openssh-server) is not installed.");
            if (enable || ui.Confirm("Install openssh-server now? (sudo required)"))
            {
                InstallLinuxPackage(ui, new Dictionary<string, string>
                {
                    ["apt"] = "openssh-server",
                    ["dnf"] = "openssh-server",
                    ["yum"] = "openssh-server",
                    ["pacman"] = "openssh",
                    ["zypper"] = "openssh-server",
                    ["apk"] = "openssh",
                    ["xbps"] = "openssh",
                    ["emerge"] = "net-misc/openssh",
                });
                service = DetectLinuxSshService();
            }
            if (service is null)
                return false;
        }

        if (Exec.FindOnPath("systemctl") is not null)
        {
            var active = Exec.Capture("systemctl", new[] { "is-active", service }).Stdout.Trim();
            var enabled = Exec.Capture("systemctl", new[] { "is-enabled", service }).Stdout.Trim();
            if (active == "active" && enabled == "enabled")
            {
                ui.Success($"SSH server ({service}): active and enabled");
                return true;
            }

            ui.Warn($"SSH server ({service}): {active}, {enabled}");
            if (!enable && !ui.Confirm("Enable and start the SSH server now? (sudo required)"))
                return false;

            var sudoCode = Exec.Interactive("sudo", PrivilegedArgs("systemctl", "enable", "--now", service));
            if (sudoCode != 0)
            {
                ui.Warn("Could not enable the SSH server (sudo may need a password in a terminal).");
                return false;
            }
            ui.Success($"SSH server ({service}): enabled and started");
            return true;
        }

        if (Exec.FindOnPath("rc-service") is not null)
        {
            var active = Exec.Capture("rc-service", new[] { service, "status" }).Code == 0;
            var enabled = Exec.Capture("rc-update", new[] { "show", "default" })
                .Stdout.Contains(service, StringComparison.OrdinalIgnoreCase);
            if (active && enabled)
            {
                ui.Success($"SSH server ({service}): active and enabled");
                return true;
            }
            ui.Warn($"SSH server ({service}): {(active ? "active" : "inactive")}, {(enabled ? "enabled" : "disabled")}");
            if (!enable && !ui.Confirm("Enable and start the SSH server now? (sudo required)"))
                return false;
            var start = Exec.Interactive("sudo", PrivilegedArgs("rc-service", service, "start"));
            var add = Exec.Interactive("sudo", PrivilegedArgs("rc-update", "add", service, "default"));
            return start == 0 && add == 0;
        }

        if (Exec.FindOnPath("service") is not null)
        {
            var active = Exec.Capture("service", new[] { service, "status" }).Code == 0;
            if (active)
            {
                ui.Success($"SSH server ({service}): running");
                return true;
            }
            ui.Warn($"SSH server ({service}): not running");
            if (!enable && !ui.Confirm("Start the SSH server now? (sudo required)"))
                return false;
            return Exec.Interactive("sudo", PrivilegedArgs("service", service, "start")) == 0;
        }

        ui.Warn("Could not determine how to manage the SSH service on this distribution.");
        return false;
    }

    private static string ServerSummary()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = Exec.Capture("powershell", new[]
            {
                "-NoProfile", "-Command",
                "$s = Get-Service sshd -ErrorAction SilentlyContinue; if ($s) { \"$($s.Status)\" } else { 'not installed' }",
            });
            return status.Stdout.Trim() is { Length: > 0 } text ? text : "unknown";
        }
        if (OperatingSystem.IsMacOS())
            return "unknown (requires sudo: systemsetup -getremotelogin)";
        var service = DetectLinuxSshService();
        if (service is null)
            return "not installed";
        if (Exec.FindOnPath("systemctl") is not null)
        {
            var active = Exec.Capture("systemctl", new[] { "is-active", service }).Stdout.Trim();
            var enabled = Exec.Capture("systemctl", new[] { "is-enabled", service }).Stdout.Trim();
            return $"{service}: {active}, {enabled}";
        }
        if (Exec.FindOnPath("rc-service") is not null)
        {
            var active = Exec.Capture("rc-service", new[] { service, "status" }).Code == 0;
            var enabled = Exec.Capture("rc-update", new[] { "show", "default" })
                .Stdout.Contains(service, StringComparison.OrdinalIgnoreCase);
            return $"{service}: {(active ? "active" : "inactive")}, {(enabled ? "enabled" : "disabled")}";
        }
        if (Exec.FindOnPath("service") is not null)
            return Exec.Capture("service", new[] { service, "status" }).Code == 0
                ? $"{service}: running"
                : $"{service}: not running";
        return $"{service}: unknown";
    }

    private static string? DetectLinuxSshService()
    {
        if (Exec.FindOnPath("systemctl") is not null)
        {
            foreach (var name in new[] { "ssh", "sshd" })
            {
                var result = Exec.Capture("systemctl", new[] { "list-unit-files", name + ".service" });
                if (result.Stdout.Contains(name + ".service", StringComparison.OrdinalIgnoreCase))
                    return name;
            }
        }
        if (File.Exists("/etc/init.d/sshd"))
            return "sshd";
        if (File.Exists("/etc/init.d/ssh"))
            return "ssh";
        return null;
    }

    private static bool InstallLinuxPackage(Ui ui, IReadOnlyDictionary<string, string> packages)
    {
        var manager = SystemPackages.FindLinuxManager();
        if (manager is null)
        {
            ui.Warn("No supported package manager was found.");
            return false;
        }
        if (!packages.TryGetValue(manager.Name, out var package))
        {
            ui.Warn($"No package mapping for {manager.Name}; install it manually.");
            return false;
        }
        var result = SystemPackages.Install(manager, package);
        if (result.Code != 0)
        {
            ui.Warn($"Package install failed: {result.Stderr.Trim()}");
            return false;
        }
        ui.Success($"Installed {package} with {manager.Name}.");
        return true;
    }

    private static List<string> PrivilegedArgs(params string[] args)
    {
        var list = new List<string>();
        if (Console.IsInputRedirected)
            list.Add("-n");
        list.AddRange(args);
        return list;
    }

    private static void InstallOnRemote(Ui ui, string host, string publicKey)
    {
        if (!File.Exists(publicKey))
            return;

        var sshCopyId = Exec.FindOnPath("ssh-copy-id");
        if (sshCopyId is not null && !OperatingSystem.IsWindows())
        {
            ui.Info($"Installing your public key on {host} (you may be asked for a password)...");
            var code = Exec.Interactive(sshCopyId, new[] { "-i", publicKey, host });
            if (code == 0)
                ui.Success($"Key installed on {host}. You can now use: ssh {host}");
            else
                ui.Warn("ssh-copy-id failed; copy the key manually.");
            return;
        }

        ui.Info($"On {host}, append this line to ~/.ssh/authorized_keys:");
        ui.Info(File.ReadAllText(publicKey).Trim());
    }

    private static void CopyToClipboard(string text, Ui ui)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                RunWithInput("clip", Array.Empty<string>(), text);
            else if (OperatingSystem.IsMacOS())
                RunWithInput("pbcopy", Array.Empty<string>(), text);
            else if (Exec.FindOnPath("wl-copy") is { } wl)
                RunWithInput(wl, Array.Empty<string>(), text);
            else if (Exec.FindOnPath("xclip") is { } xclip)
                RunWithInput(xclip, new[] { "-selection", "clipboard" }, text);
            else if (Exec.FindOnPath("xsel") is { } xsel)
                RunWithInput(xsel, new[] { "-b" }, text);
            else
                return;
            ui.Info("Public key copied to the clipboard.");
        }
        catch
        {
            // Clipboard is a convenience; ignore failures.
        }
    }

    private static void RunWithInput(string file, string[] args, string stdin)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi);
        if (process is null)
            return;
        process.StandardInput.Write(stdin);
        process.StandardInput.Close();
        process.WaitForExit(5000);
    }

    private static bool ElevatedPowerShell(Ui ui, string script)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell")
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "-NoProfile -Command \"" + script.Replace("\"", "\\\"") + "\"",
            };
            using var process = Process.Start(psi);
            if (process is null)
                return false;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (Exception ex)
        {
            ui.Warn($"Elevation failed or was cancelled: {ex.Message}");
            return false;
        }
    }

    private static void RunPowerShell(Ui ui, string command)
    {
        var powershell = Exec.FindOnPath("powershell");
        if (powershell is null)
            return;
        var result = Exec.Capture(powershell, new[] { "-NoProfile", "-Command", command }, timeoutMs: 30_000);
        if (result.Code != 0)
            ui.Warn("Could not start the Windows ssh-agent service (admin may be required); SSH still works with the key file.");
    }

    private static void SetMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch
        {
            // Best effort.
        }
    }
}
