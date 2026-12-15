using System.Runtime.InteropServices;
using System.Text;

namespace CodeLoop;

/// <summary>
/// Lets the agent inspect the machine and install missing development tools
/// before writing code.
/// </summary>
public static class EnvironmentTools
{
    private sealed record Probe(string Name, string Command, string[] VersionArgs);

    private sealed record PackageInfo(string Executable, string? Apt, string? Brew, string? Winget);

    private static readonly Probe[] Probes =
    {
        new("dotnet", "dotnet", new[] { "--version" }),
        new("python3", "python3", new[] { "--version" }),
        new("pip3", "pip3", new[] { "--version" }),
        new("node", "node", new[] { "--version" }),
        new("npm", "npm", new[] { "--version" }),
        new("git", "git", new[] { "--version" }),
        new("gcc", "gcc", new[] { "--version" }),
        new("g++", "g++", new[] { "--version" }),
        new("make", "make", new[] { "--version" }),
        new("cmake", "cmake", new[] { "--version" }),
        new("java", "java", new[] { "-version" }),
        new("go", "go", new[] { "version" }),
        new("rustc", "rustc", new[] { "--version" }),
        new("cargo", "cargo", new[] { "--version" }),
        new("docker", "docker", new[] { "--version" }),
        new("sqlite3", "sqlite3", new[] { "--version" }),
        new("jq", "jq", new[] { "--version" }),
        new("ffmpeg", "ffmpeg", new[] { "-version" }),
        new("imagemagick", "convert", new[] { "-version" }),
        new("curl", "curl", new[] { "--version" }),
        new("ssh", "ssh", new[] { "-V" }),
        new("vscode", "code", new[] { "--version" }),
    };

    private static readonly Dictionary<string, PackageInfo> Packages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["python"] = new("python3", "python3", "python", "Python.Python.3.12"),
        ["python3"] = new("python3", "python3", "python", "Python.Python.3.12"),
        ["pip"] = new("pip3", "python3-pip", "python", "Python.Python.3.12"),
        ["node"] = new("node", "nodejs", "node", "OpenJS.NodeJS"),
        ["npm"] = new("npm", "npm", "node", "OpenJS.NodeJS"),
        ["git"] = new("git", "git", "git", "Git.Git"),
        ["gcc"] = new("gcc", "build-essential", "gcc", "Microsoft.VisualStudio.2022.BuildTools"),
        ["g++"] = new("g++", "build-essential", "gcc", "Microsoft.VisualStudio.2022.BuildTools"),
        ["make"] = new("make", "make", "make", null),
        ["cmake"] = new("cmake", "cmake", "cmake", "Kitware.CMake"),
        ["java"] = new("java", "default-jdk", "openjdk", "Microsoft.OpenJDK.17"),
        ["go"] = new("go", "golang", "go", "GoLang.Go"),
        ["rust"] = new("rustc", "rustc", "rustup-init", "Rustlang.Rustup"),
        ["cargo"] = new("cargo", "cargo", "rustup-init", "Rustlang.Rustup"),
        ["docker"] = new("docker", "docker.io", "docker", "Docker.DockerDesktop"),
        ["sqlite3"] = new("sqlite3", "sqlite3", "sqlite", "SQLite.SQLite"),
        ["jq"] = new("jq", "jq", "jq", "jqlang.jq"),
        ["ffmpeg"] = new("ffmpeg", "ffmpeg", "ffmpeg", "Gyan.FFmpeg"),
        ["imagemagick"] = new("convert", "imagemagick", "imagemagick", "ImageMagick.ImageMagick"),
        ["curl"] = new("curl", "curl", "curl", "cURL.cURL"),
    };

    public static IEnumerable<Tool> Build(string workdir)
    {
        workdir = Path.GetFullPath(workdir);

        string Scan(ToolArgs args)
        {
            var text = new StringBuilder();
            text.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
            text.AppendLine($"CPU cores: {Environment.ProcessorCount}");
            text.AppendLine($"Working directory: {workdir}");
            text.AppendLine($"Shell: {Environment.GetEnvironmentVariable("SHELL") ?? Environment.GetEnvironmentVariable("COMSPEC") ?? "unknown"}");
            text.AppendLine();
            text.AppendLine("Development tools:");

            foreach (var probe in Probes)
            {
                var path = Exec.FindOnPath(probe.Command);
                if (path is null)
                {
                    text.AppendLine($"  {probe.Name}: NOT FOUND");
                    continue;
                }
                var result = Exec.Capture(path, probe.VersionArgs, timeoutMs: 5000);
                var version = FirstLine(result.Stdout + " " + result.Stderr);
                if (version.Length == 0)
                    version = result.Code == 0 ? "(installed)" : $"(exit {result.Code})";
                if (version.Length > 120)
                    version = version[..120] + "…";
                text.AppendLine($"  {probe.Name}: {version}  [{path}]");
            }

            text.AppendLine();
            text.AppendLine("Package managers:");
            foreach (var manager in new[] { "apt-get", "dnf", "brew", "winget", "choco", "pacman", "pip3", "npm" })
            {
                var path = Exec.FindOnPath(manager);
                text.AppendLine($"  {manager}: {path ?? "NOT FOUND"}");
            }
            return text.ToString().TrimEnd();
        }

        string Install(ToolArgs args)
        {
            var name = args.RequireString("tool").Trim().ToLowerInvariant();
            if (name is "dotnet" or ".net")
                return InstallDotnet();

            if (!Packages.TryGetValue(name, out var package))
                throw new ToolException(
                    $"Unknown tool '{name}'. Known: dotnet, {string.Join(", ", Packages.Keys.OrderBy(key => key))}.");

            if (Exec.FindOnPath(package.Executable) is { } existing)
                return $"{name} is already installed: {existing}";

            var (code, stdout, stderr, used) = InstallPackage(name, package);
            if (code != 0)
                throw new ToolException(
                    $"Installing {name} failed ({used}, exit {code}):{Environment.NewLine}" +
                    Truncate((stderr + Environment.NewLine + stdout).Trim(), 2000));

            var installed = Exec.FindOnPath(package.Executable);
            return installed is null
                ? $"{used} finished, but {package.Executable} is not on PATH yet. Restart the terminal and try again."
                : $"{name} installed: {installed}";
        }

        return new[]
        {
            new Tool(
                "scan_environment",
                "Scan this computer for installed languages, runtimes, developer tools and package managers. Run before coding.",
                new Dictionary<string, string>(),
                Scan),
            new Tool(
                "install_tool",
                "Install a missing development tool (python3, node, npm, git, gcc, make, cmake, java, go, rust, docker, sqlite3, jq, ffmpeg, imagemagick, curl, dotnet). Requires approval.",
                new Dictionary<string, string> { ["tool"] = "str" },
                Install,
                Dangerous: true),
        };
    }

    private static (int Code, string Stdout, string Stderr, string Used) InstallPackage(
        string name,
        PackageInfo package)
    {
        if (OperatingSystem.IsWindows())
        {
            var winget = Exec.FindOnPath("winget")
                ?? throw new ToolException("winget was not found. Install the tool manually.");
            if (package.Winget is null)
                throw new ToolException($"No automatic Windows package is known for {name}.");
            var used = $"winget install {package.Winget}";
            var result = Exec.Capture(
                winget,
                new[]
                {
                    "install", "--id", package.Winget, "-e",
                    "--accept-source-agreements", "--accept-package-agreements",
                },
                timeoutMs: 900_000);
            return (result.Code, result.Stdout, result.Stderr, used);
        }

        if (OperatingSystem.IsMacOS())
        {
            var brew = Exec.FindOnPath("brew")
                ?? throw new ToolException("Homebrew was not found. Install it from https://brew.sh.");
            if (package.Brew is null)
                throw new ToolException($"No automatic Homebrew package is known for {name}.");
            var used = $"brew install {package.Brew}";
            var result = Exec.Capture(brew, new[] { "install", package.Brew }, timeoutMs: 900_000);
            return (result.Code, result.Stdout, result.Stderr, used);
        }

        var apt = Exec.FindOnPath("apt-get");
        if (apt is not null && package.Apt is not null)
        {
            var sudoArgs = new List<string>();
            if (Console.IsInputRedirected)
                sudoArgs.Add("-n");
            sudoArgs.AddRange(new[] { "apt-get", "install", "-y", package.Apt });
            var used = $"sudo apt-get install -y {package.Apt}";
            var result = Exec.Capture("sudo", sudoArgs, timeoutMs: 900_000);
            return (result.Code, result.Stdout, result.Stderr, used);
        }

        throw new ToolException(
            "No supported package manager was found (apt-get, brew or winget). Install the tool manually.");
    }

    private static string InstallDotnet()
    {
        if (Exec.FindOnPath("dotnet") is { } existing)
            return $"dotnet is already installed: {existing}";

        if (OperatingSystem.IsWindows())
        {
            var winget = Exec.FindOnPath("winget")
                ?? throw new ToolException("winget was not found. Install the .NET SDK from https://dot.net.");
            var wingetResult = Exec.Capture(
                winget,
                new[]
                {
                    "install", "--id", "Microsoft.DotNet.SDK.10", "-e",
                    "--accept-source-agreements", "--accept-package-agreements",
                },
                timeoutMs: 900_000);
            if (wingetResult.Code != 0)
                throw new ToolException("The .NET SDK install failed. See https://dot.net.");
            return "The .NET SDK was installed with winget.";
        }

        var curl = Exec.FindOnPath("curl")
            ?? throw new ToolException("curl is required to install .NET automatically.");
        var script = Path.Combine(Path.GetTempPath(), "dotnet-install.sh");
        var download = Exec.Capture(
            curl,
            new[] { "-fsSL", "https://dot.net/v1/dotnet-install.sh", "-o", script },
            timeoutMs: 120_000);
        if (download.Code != 0)
            throw new ToolException("Could not download the .NET installer.");

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installDir = Path.Combine(home, ".dotnet");
        var bash = Exec.FindOnPath("bash") ?? "/bin/bash";
        var result = Exec.Capture(
            bash,
            new[] { script, "--channel", "10.0", "--install-dir", installDir },
            timeoutMs: 900_000);
        if (result.Code != 0)
            throw new ToolException(
                "The .NET install failed:" + Environment.NewLine + Truncate(result.Stderr, 1500));

        var dotnet = Path.Combine(installDir, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(dotnet)
            ? $".NET SDK installed at {dotnet}. Add {installDir} to PATH if it is not there yet."
            : ".NET was installed but the dotnet executable was not found.";
    }

    private static string FirstLine(string text)
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
                return trimmed;
        }
        return "";
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";
}
