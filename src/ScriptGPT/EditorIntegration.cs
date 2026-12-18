using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ScriptGPT;

/// <summary>
/// Opens files that the AI writes in the user's editor, and can install VS Code
/// when no editor is available.
/// </summary>
public static class EditorIntegration
{
    private static string? _editor;
    private static string? _editorName;

    /// <summary>Inert until the app explicitly configures it (keeps tests and libraries side-effect free).</summary>
    public static bool Enabled { get; private set; }

    public static void Configure(bool enabled)
    {
        Enabled = enabled &&
                  string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SCRIPTGPT_NO_EDITOR"));
        if (Enabled)
            Detect();
    }

    public static string? Detect()
    {
        foreach (var name in new[] { "code", "codium", "cursor", "subl", "gedit", "xed", "kate" })
        {
            if (Exec.FindOnPath(name) is { } path)
            {
                _editor = path;
                _editorName = name;
                return path;
            }
        }
        _editor = null;
        _editorName = null;
        return null;
    }

    public static void Open(string path, int line = 1)
    {
        if (!Enabled)
            return;
        if (_editor is null && Detect() is null)
            return;
        try
        {
            var psi = new ProcessStartInfo(_editor!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            switch (_editorName)
            {
                case "code":
                case "codium":
                case "cursor":
                    psi.ArgumentList.Add("--reuse-window");
                    psi.ArgumentList.Add("-g");
                    psi.ArgumentList.Add($"{path}:{line}");
                    break;
                case "subl":
                    psi.ArgumentList.Add($"{path}:{line}");
                    break;
                default:
                    psi.ArgumentList.Add(path);
                    break;
            }
            Process.Start(psi);
        }
        catch
        {
            // Opening the editor is a convenience; never fail a tool because of it.
        }
    }

    public static bool EnsureEditor(Ui ui, bool assumeYes)
    {
        if (Detect() is { } editor)
        {
            ui.Success($"Editor: {editor}");
            EnsureExtension(ui, force: false);
            return true;
        }

        ui.Warn("No code editor was found.");
        if (!(assumeYes || ui.Confirm("Install Visual Studio Code now?")))
            return false;
        var installed = InstallVsCode(ui);
        if (installed)
            EnsureExtension(ui, force: false);
        return installed;
    }

    public static string? FindVsCodeCli()
    {
        foreach (var name in new[] { "code", "codium", "cursor" })
        {
            if (Exec.FindOnPath(name) is { } path)
                return path;
        }
        return null;
    }

    /// <summary>Installs the ScriptGPT extension embedded in this executable.</summary>
    public static bool EnsureExtension(Ui ui, bool force = true)
    {
        var code = FindVsCodeCli();
        if (code is null)
        {
            ui.Info("VS Code was not found; skipping the ScriptGPT extension.");
            return false;
        }

        if (!force && ExtensionUpToDate(code))
            return true;

        var vsix = ExtractVsix();
        if (vsix is null)
        {
            ui.Warn("No bundled ScriptGPT extension was found. Download the .vsix from the ScriptGPT releases page.");
            return false;
        }

        try
        {
            ui.Info("Installing the ScriptGPT VS Code extension...");
            var args = force
                ? new[] { "--install-extension", vsix, "--force" }
                : new[] { "--install-extension", vsix };
            var result = Exec.Interactive(code, args);
            var after = InstalledExtensionVersion(code);
            var embedded = EmbeddedExtensionVersion();
            if (result == 0 && after is not null &&
                (embedded is null || CompareVersions(after, embedded) >= 0))
            {
                ui.Success("ScriptGPT VS Code extension installed.");
                return true;
            }
            ui.Warn(
                $"VS Code did not update the extension (installed: {after ?? "unknown"}, " +
                $"bundled: {embedded ?? "unknown"}).");
            return false;
        }
        finally
        {
            try { File.Delete(vsix); } catch { /* ignore */ }
        }
    }

    private static bool ExtensionUpToDate(string code)
    {
        var installed = InstalledExtensionVersion(code);
        var embedded = EmbeddedExtensionVersion();
        if (installed is null)
            return false;
        return embedded is null || CompareVersions(installed, embedded) >= 0;
    }

    private static int CompareVersions(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        for (var index = 0; index < Math.Max(leftParts.Length, rightParts.Length); index++)
        {
            var leftValue = index < leftParts.Length && int.TryParse(leftParts[index], out var a) ? a : 0;
            var rightValue = index < rightParts.Length && int.TryParse(rightParts[index], out var b) ? b : 0;
            if (leftValue != rightValue)
                return leftValue.CompareTo(rightValue);
        }
        return 0;
    }

    private static string? InstalledExtensionVersion(string code)
    {
        var result = Exec.Capture(code, new[] { "--list-extensions", "--show-versions" }, timeoutMs: 20_000);
        foreach (var line in result.Stdout.Split('\n'))
        {
            var trimmed = line.Trim();
            const string prefix = "scriptgpt.scriptgpt@";
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return trimmed[prefix.Length..];
        }
        return null;
    }

    private static string? EmbeddedExtensionVersion()
    {
        try
        {
            var assembly = typeof(EditorIntegration).Assembly;
            using var resource = assembly.GetManifestResourceStream("ScriptGPT.scriptgpt.vsix");
            if (resource is null)
                return null;
            using var memory = new MemoryStream();
            resource.CopyTo(memory);
            memory.Position = 0;
            using var archive = new ZipArchive(memory, ZipArchiveMode.Read);
            var manifest = archive.GetEntry("extension.vsixmanifest");
            if (manifest is null)
                return null;
            using var reader = new StreamReader(manifest.Open());
            var xml = reader.ReadToEnd();
            var match = Regex.Match(xml, @"<Identity[^>]*Version=""([^""]+)""");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractVsix()
    {
        var assembly = typeof(EditorIntegration).Assembly;
        using var resource = assembly.GetManifestResourceStream("ScriptGPT.scriptgpt.vsix");
        if (resource is null)
            return null;
        var path = Path.Combine(
            Path.GetTempPath(),
            "scriptgpt-" + Guid.NewGuid().ToString("N") + ".vsix");
        using var file = File.Create(path);
        resource.CopyTo(file);
        return path;
    }

    private static bool InstallVsCode(Ui ui)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64
                    ? "arm64"
                    : "x64";
                var url = $"https://update.code.visualstudio.com/latest/linux-deb-{architecture}/stable";
                var target = Path.Combine(Path.GetTempPath(), "vscode.deb");
                ui.Info($"Downloading VS Code ({architecture})...");
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                using var response = http.GetAsync(url).GetAwaiter().GetResult();
                response.EnsureSuccessStatusCode();
                using (var stream = File.Create(target))
                    response.Content.CopyToAsync(stream).GetAwaiter().GetResult();

                ui.Info("Installing VS Code (sudo required)...");
                if (Exec.Interactive("sudo", new[] { "apt-get", "install", "-y", target }) != 0)
                {
                    ui.Error("VS Code installation failed.");
                    return false;
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                if (Exec.FindOnPath("brew") is null)
                {
                    ui.Info("Install VS Code from https://code.visualstudio.com/");
                    return false;
                }
                if (Exec.Interactive("brew", new[] { "install", "--cask", "visual-studio-code" }) != 0)
                    return false;
            }
            else if (OperatingSystem.IsWindows())
            {
                if (Exec.FindOnPath("winget") is null)
                {
                    ui.Info("Install VS Code from https://code.visualstudio.com/");
                    return false;
                }
                if (Exec.Interactive("winget", new[]
                    {
                        "install", "Microsoft.VisualStudioCode",
                        "--accept-package-agreements", "--accept-source-agreements",
                    }) != 0)
                    return false;
            }
            else
            {
                return false;
            }

            Detect();
            if (_editor is null)
            {
                ui.Warn("VS Code was installed but is not on PATH yet. Restart the terminal.");
                return false;
            }
            ui.Success($"Editor: {_editor}");
            return true;
        }
        catch (Exception ex)
        {
            ui.Error($"Could not install VS Code: {ex.Message}");
            return false;
        }
    }
}
