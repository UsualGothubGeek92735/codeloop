using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ScriptGPT;

public static class Bootstrap
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static string? FindOllama()
    {
        var exe = Exec.FindOnPath("ollama");
        if (exe is not null)
            return exe;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<string>
        {
            "/usr/local/bin/ollama",
            "/usr/bin/ollama",
            "/opt/homebrew/bin/ollama",
            Path.Combine(home, ".ollama", "bin", "ollama"),
        };
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            candidates.Add(Path.Combine(local, "Programs", "Ollama", "ollama.exe"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool OllamaInstalled => FindOllama() is not null;

    public static bool ServerUp(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var response = Http.GetAsync(url.TrimEnd('/') + "/api/tags", cts.Token).GetAwaiter().GetResult();
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public static bool InstallOllama(Ui ui, bool assumeYes)
    {
        if (OllamaInstalled)
            return true;

        string command;
        string hint;
        if (OperatingSystem.IsLinux())
        {
            command = "curl -fsSL https://ollama.com/install.sh | sh";
            hint = "This runs Ollama's official installer and may ask for sudo.";
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (Exec.FindOnPath("brew") is null)
            {
                ui.Warn("Homebrew was not found. Opening Ollama's macOS download page.");
                OpenUrl("https://ollama.com/download/mac");
                return false;
            }
            command = "brew install ollama";
            hint = "Installing Ollama with Homebrew.";
        }
        else if (OperatingSystem.IsWindows())
        {
            if (Exec.FindOnPath("winget") is null)
            {
                ui.Warn("winget was not found. Opening Ollama's Windows download page.");
                OpenUrl("https://ollama.com/download/windows");
                return false;
            }
            command = "winget install --id Ollama.Ollama -e --accept-source-agreements --accept-package-agreements";
            hint = "Installing Ollama with winget.";
        }
        else
        {
            ui.Error("Unsupported operating system.");
            return false;
        }

        ui.Info(hint);
        if (!assumeYes && !ui.Confirm($"Run: {command}?"))
            return false;

        ui.Info($"Running: {command}");
        var code = OperatingSystem.IsWindows()
            ? Exec.Interactive("cmd.exe", new[] { "/c", command })
            : Exec.Interactive("/bin/sh", new[] { "-c", command });

        if (code != 0)
        {
            ui.Error("Ollama installation failed.");
            return false;
        }
        if (!OllamaInstalled)
        {
            ui.Warn("Ollama was installed but is not on PATH yet. Restart the terminal and run setup again.");
            return false;
        }
        return true;
    }

    public static bool EnsureServer(string url, Ui ui, int waitSeconds = 30)
    {
        if (ServerUp(url))
            return true;

        var exe = FindOllama();
        if (exe is null)
            return false;

        var log = Path.Combine(ConfigStore.ConfigDir, "ollama.log");
        Directory.CreateDirectory(ConfigStore.ConfigDir);
        ui.Info("Starting the Ollama server...");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("serve");
                Process.Start(psi);
            }
            else
            {
                var quotedExe = exe.Replace("'", "'\\''");
                var quotedLog = log.Replace("'", "'\\''");
                Exec.Capture(
                    "/bin/sh",
                    new[] { "-c", $"nohup '{quotedExe}' serve >> '{quotedLog}' 2>&1 &" },
                    timeoutMs: 5000);
            }
        }
        catch (Exception ex)
        {
            ui.Error($"Could not start Ollama: {ex.Message}");
            return false;
        }

        for (var i = 0; i < waitSeconds * 2; i++)
        {
            if (ServerUp(url))
                return true;
            Thread.Sleep(500);
        }
        ui.Error($"Ollama did not start. Check the log at {log}.");
        return false;
    }

    public static bool PullModel(string model, string url, Ui ui)
    {
        var exe = FindOllama();
        if (exe is not null)
            return Exec.Interactive(exe, new[] { "pull", model }) == 0;

        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Post, url.TrimEnd('/') + "/api/pull")
            {
                Content = JsonContent.Create(new { model, stream = true }),
            };
            using var response = http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .GetAwaiter()
                .GetResult();
            response.EnsureSuccessStatusCode();

            using var stream = response.Content.ReadAsStream();
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("error", out var error))
                {
                    ui.Error(error.GetString() ?? "model download failed");
                    return false;
                }
                if (doc.RootElement.TryGetProperty("status", out var status))
                    ui.Info(status.GetString() ?? "");
            }
            return true;
        }
        catch (Exception ex)
        {
            ui.Error($"Could not pull {model}: {ex.Message}");
            return false;
        }
    }

    public static Config Setup(Config config, Ui ui, bool assumeYes, string? sshHost = null)
    {
        var hw = HardwareDetector.Detect();
        ui.Panel("Hardware", HardwareDetector.Describe(hw));

        ui.Panel("SSH", "Preparing your SSH client: keys, config, agent and server.");
        SshSetup.Run(ui, sshHost, enableServer: assumeYes);

        if (!OllamaInstalled)
        {
            ui.Warn("Ollama is not installed.");
            if (!InstallOllama(ui, assumeYes))
            {
                ui.Error("Ollama is required. Install it from https://ollama.com and run setup again.");
                return config;
            }
        }
        else
        {
            ui.Info($"Ollama found: {FindOllama()}");
        }

        if (!EnsureServer(config.OllamaUrl, ui))
        {
            ui.Error($"Could not start Ollama at {config.OllamaUrl}.");
            return config;
        }

        var recommended = HardwareDetector.RecommendModel(hw);
        var warning = HardwareDetector.FitWarning(hw, config.Model);
        if (warning is not null)
            ui.Warn(warning);
        ui.Info(
            $"Recommended model for this hardware: {recommended.Name} " +
            $"({recommended.Params}, ~{recommended.DownloadGb} GB, {recommended.Note})");

        List<string> installed;
        try
        {
            installed = new OllamaClient(config.Model, config.OllamaUrl).ListModels();
        }
        catch (LlmException ex)
        {
            ui.Error(ex.Message);
            return config;
        }
        ui.Info($"Installed models: {(installed.Count > 0 ? string.Join(", ", installed) : "none")}");

        var target = recommended.Name;
        if (!installed.Contains(target))
        {
            if (assumeYes || ui.Confirm($"Download {target} now?"))
            {
                ui.Info($"Pulling {target}...");
                if (!PullModel(target, config.OllamaUrl, ui))
                {
                    ui.Error("Model download failed.");
                    return config;
                }
            }
            else
            {
                ui.Warn("Skipped model download; keeping the existing model setting.");
                return config;
            }
        }

        config.Model = target;
        ui.Panel("Editor", "Checking for a code editor...");
        EditorIntegration.EnsureEditor(ui, assumeYes);
        ui.Panel("Voice", "Checking microphone and speech tools...");
        VoiceSetup.EnsureVoice(config, ui, assumeYes);
        ConfigStore.Save(config);
        ui.Info($"Saved configuration to {ConfigStore.ConfigPath}");
        ui.Info($"ScriptGPT is ready with {target}.");
        return config;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", new[] { url });
            else
                Process.Start("xdg-open", new[] { url });
        }
        catch
        {
            // Opening a browser is best effort.
        }
    }
}
