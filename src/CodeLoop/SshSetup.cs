using System.Diagnostics;

namespace CodeLoop;

public static class SshSetup
{
    /// <summary>
    /// Prepare SSH for the user: create ~/.ssh, generate a key if needed, write a starter
    /// config, load the key into ssh-agent, copy the public key, and optionally install
    /// it on a remote host.
    /// </summary>
    public static bool Run(Ui ui, string? remoteHost = null)
    {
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
            return false;

        EnsureConfig(ui, sshDir);
        TryAddToAgent(ui, key);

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

        ui.Info("SSH is ready. Test it with: ssh <user@host>");
        return true;
    }

    private static string? FindOrCreateKey(Ui ui, string sshDir)
    {
        foreach (var name in new[] { "id_ed25519", "id_ecdsa", "id_rsa" })
        {
            var path = Path.Combine(sshDir, name);
            if (File.Exists(path))
            {
                ui.Info($"Using existing SSH key: {path}");
                return path;
            }
        }

        var keygen = Exec.FindOnPath("ssh-keygen");
        if (keygen is null)
        {
            ui.Warn("ssh-keygen was not found. Install the OpenSSH client, then run setup again.");
            return null;
        }

        var keyPath = Path.Combine(sshDir, "id_ed25519");
        var result = Exec.Capture(keygen, new[]
        {
            "-t", "ed25519",
            "-N", "",
            "-f", keyPath,
            "-C", $"codeloop@{Environment.MachineName}",
        }, timeoutMs: 60_000);

        if (result.Code != 0 || !File.Exists(keyPath))
        {
            ui.Error($"ssh-keygen failed: {result.Stderr.Trim()}");
            return null;
        }

        SetMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        ui.Info($"Created a new SSH key: {keyPath}");
        return keyPath;
    }

    private static void EnsureConfig(Ui ui, string sshDir)
    {
        var config = Path.Combine(sshDir, "config");
        if (File.Exists(config))
        {
            ui.Info($"SSH config already exists: {config}");
            return;
        }

        var lines = new List<string> { "Host *", "    AddKeysToAgent yes" };
        if (OperatingSystem.IsMacOS())
            lines.Add("    UseKeychain yes");
        lines.Add("    ServerAliveInterval 60");
        lines.Add("    ServerAliveCountMax 3");
        File.WriteAllText(config, string.Join(Environment.NewLine, lines) + Environment.NewLine);
        SetMode(config, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        ui.Info($"Created SSH config: {config}");
    }

    private static void TryAddToAgent(Ui ui, string key)
    {
        if (OperatingSystem.IsWindows())
            RunPowerShell(ui, "Get-Service ssh-agent | Set-Service -StartupType Automatic; Start-Service ssh-agent");

        var sshAdd = Exec.FindOnPath("ssh-add");
        if (sshAdd is null)
        {
            ui.Warn("ssh-add was not found; SSH will still use your key file directly.");
            return;
        }

        if (!OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_AUTH_SOCK")))
        {
            ui.Warn("ssh-agent is not running in this terminal.");
            ui.Info($"To load the key for this shell: eval \"$(ssh-agent -s)\" && ssh-add \"{key}\"");
            return;
        }

        var code = Exec.Interactive(sshAdd, new[] { key });
        if (code == 0)
            ui.Info("SSH key loaded into ssh-agent.");
        else
            ui.Warn("Could not add the key to ssh-agent; SSH will still use the key file directly.");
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
                ui.Info($"Key installed on {host}. You can now use: ssh {host}");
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
