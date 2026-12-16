using System.Text.Json;

namespace CodeLoop;

public sealed class Config
{
    public string Model { get; set; } = "qwen2.5-coder:7b";
    public string OllamaUrl { get; set; } = "http://localhost:11434";
    public int MaxSteps { get; set; } = 40;
    public int MaxReviewRounds { get; set; } = 4;
    public double Temperature { get; set; } = 0.2;
    public bool AutoApprove { get; set; }
    public bool BrowserHeadless { get; set; } = true;
    public bool OpenEditorOnWrite { get; set; } = true;
    public bool VoiceEnabled { get; set; } = true;
    public bool LiquidGlass { get; set; } = true;
    public string WakeWord { get; set; } = "CodeLoop";
    public string VoiceName { get; set; } = "";
    public string VoiceListenCommand { get; set; } = "";
    public string VoiceSpeakCommand { get; set; } = "";
    public int? NumCtx { get; set; }
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string ConfigDir
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("CODELOOP_CONFIG_DIR");
            if (!string.IsNullOrWhiteSpace(overridden))
                return Path.GetFullPath(overridden);
            if (OperatingSystem.IsWindows())
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(appData, "codeloop");
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "codeloop");
        }
    }

    public static string ConfigPath => Path.Combine(ConfigDir, "config.json");

    public static Config Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                return JsonSerializer.Deserialize<Config>(json, JsonOptions) ?? new Config();
            }
        }
        catch (Exception)
        {
            // A broken config should not stop the app; fall back to defaults.
        }
        return new Config();
    }

    public static void Save(Config config)
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, JsonOptions));
    }
}
