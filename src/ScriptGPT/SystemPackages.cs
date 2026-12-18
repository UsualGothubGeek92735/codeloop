namespace ScriptGPT;

/// <summary>Shared Linux package-manager detection and privileged installs.</summary>
public static class SystemPackages
{
    public sealed record Manager(string Name, string Executable, string Verb, string[] ExtraArgs);

    public static readonly Manager[] LinuxManagers =
    {
        new("apt", "apt-get", "install", new[] { "-y" }),
        new("dnf", "dnf", "install", new[] { "-y" }),
        new("yum", "yum", "install", new[] { "-y" }),
        new("pacman", "pacman", "-S", new[] { "--noconfirm" }),
        new("zypper", "zypper", "install", new[] { "-y" }),
        new("apk", "apk", "add", Array.Empty<string>()),
        new("xbps", "xbps-install", "-y", Array.Empty<string>()),
        new("emerge", "emerge", "--ask=n", Array.Empty<string>()),
    };

    public static Manager? FindLinuxManager() =>
        LinuxManagers.FirstOrDefault(manager => Exec.FindOnPath(manager.Executable) is not null);

    public static (int Code, string Stdout, string Stderr, string Used) Install(
        Manager manager,
        string package,
        int timeoutMs = 900_000)
    {
        if (string.IsNullOrWhiteSpace(package))
            throw new ToolException($"No package name was provided for {manager.Name}.");

        var arguments = new List<string>();
        string executable;
        if (Environment.IsPrivilegedProcess)
        {
            executable = manager.Executable;
        }
        else
        {
            if (Exec.FindOnPath("sudo") is null)
                throw new ToolException(
                    "sudo was not found. Run ScriptGPT as root or install the package manually.");
            executable = "sudo";
            if (Console.IsInputRedirected)
                arguments.Add("-n");
        }
        arguments.Add(manager.Executable);
        arguments.Add(manager.Verb);
        arguments.AddRange(manager.ExtraArgs);
        arguments.Add(package);

        var used = $"{executable} {string.Join(" ", arguments)}";
        var result = Exec.Capture(executable, arguments, timeoutMs: timeoutMs);
        return (result.Code, result.Stdout, result.Stderr, used);
    }
}
