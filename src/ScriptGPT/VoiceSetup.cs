namespace ScriptGPT;

public enum VoiceInstallKind
{
    LinuxPackage,
    Brew,
    BrewCask,
    Winget,
    Hex,
    Note,
}

public sealed record VoiceInstallStep(
    string Name,
    string Description,
    VoiceInstallKind Kind,
    string Target,
    bool RequiresAdmin);

/// <summary>
/// Installs the recording, speech-to-text and text-to-speech tools needed by voice chat.
/// The plan differs per operating system and uses the native package manager.
/// </summary>
public static class VoiceSetup
{
    public static IReadOnlyList<VoiceInstallStep> PlanFor(string platform) => platform switch
    {
        "windows" => new[]
        {
            new VoiceInstallStep(
                "Microphone tools",
                "ffmpeg for audio capture (winget)",
                VoiceInstallKind.Winget,
                "Gyan.FFmpeg",
                false),
            new VoiceInstallStep(
                "Text to speech",
                "Windows SAPI via PowerShell (built in)",
                VoiceInstallKind.Note,
                "powershell",
                false),
            new VoiceInstallStep(
                "Speech to text",
                "Hex local dictation (installer)",
                VoiceInstallKind.Hex,
                "hex",
                true),
        },
        "macos" => new[]
        {
            new VoiceInstallStep(
                "Microphone tools",
                "sox recorder (Homebrew)",
                VoiceInstallKind.Brew,
                "sox",
                false),
            new VoiceInstallStep(
                "Text to speech",
                "macOS say (built in)",
                VoiceInstallKind.Note,
                "say",
                false),
            new VoiceInstallStep(
                "Speech to text",
                "Hex local dictation (Homebrew cask)",
                VoiceInstallKind.BrewCask,
                "anomalyco/tap/hex",
                false),
        },
        _ => new[]
        {
            new VoiceInstallStep(
                "Microphone tools",
                "ALSA recorder (alsa-utils)",
                VoiceInstallKind.LinuxPackage,
                "alsa-utils",
                true),
            new VoiceInstallStep(
                "Text to speech",
                "espeak-ng",
                VoiceInstallKind.LinuxPackage,
                "espeak-ng",
                true),
            new VoiceInstallStep(
                "Speech to text",
                "Hex local dictation (install script)",
                VoiceInstallKind.Hex,
                "hex",
                false),
        },
    };

    public static IReadOnlyList<VoiceInstallStep> Plan() => PlanFor(
        OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "macos"
        : "linux");

    public static bool EnsureTextToSpeech(Config config, Ui ui, bool assumeYes)
    {
        if (Voice.Detect(config).Speaker is not null)
            return true;

        var step = Plan().FirstOrDefault(item => item.Name == "Text to speech");
        if (step is null)
            return false;
        if (step.Kind == VoiceInstallKind.Note)
        {
            ui.Info("Text to speech is built in on this platform.");
            return false;
        }

        ui.Info($"{step.Name}: {step.Description}");
        return RunStep(step, ui);
    }

    public static bool EnsureVoice(Config config, Ui ui, bool assumeYes)
    {
        var backends = Voice.Detect(config);
        ui.Panel("Voice setup", backends.Details);

        var missing = backends.Recorder is null ||
                      !backends.CaptureDevice ||
                      backends.Transcriber is null ||
                      backends.Speaker is null;
        if (!missing)
        {
            ui.Success("Voice chat is ready.");
            return true;
        }

        foreach (var step in Plan())
        {
            if (step.Kind == VoiceInstallKind.Note)
            {
                ui.Info($"{step.Name}: {step.Description}");
                continue;
            }
            ui.Info($"{step.Name}: {step.Description}");
            var automatic = step.Name == "Text to speech";
            if (!automatic && !assumeYes && !ui.Confirm("Install it now?"))
                continue;
            if (!RunStep(step, ui))
                ui.Warn($"{step.Name} was not installed cleanly.");
        }

        var after = Voice.Detect(config);
        ui.Panel("Voice status", after.Details);
        if (after.Recorder is not null && !after.CaptureDevice)
            ui.Warn("No physical microphone was detected. Plug one in to use voice chat.");
        return after.ReadyForChat;
    }

    private static bool RunStep(VoiceInstallStep step, Ui ui)
    {
        try
        {
            switch (step.Kind)
            {
                case VoiceInstallKind.LinuxPackage:
                {
                    var manager = SystemPackages.FindLinuxManager();
                    if (manager is null)
                    {
                        ui.Warn("No supported Linux package manager was found.");
                        return false;
                    }
                    var result = SystemPackages.Install(manager, step.Target);
                    return Report(ui, result.Code, result.Stderr, result.Used);
                }
                case VoiceInstallKind.Brew:
                case VoiceInstallKind.BrewCask:
                {
                    var brew = Exec.FindOnPath("brew")
                        ?? throw new ToolException("Homebrew was not found. Install it from https://brew.sh.");
                    var arguments = new List<string> { "install" };
                    if (step.Kind == VoiceInstallKind.BrewCask)
                        arguments.Add("--cask");
                    arguments.Add(step.Target);
                    var result = Exec.Capture(brew, arguments, timeoutMs: 900_000);
                    return Report(ui, result.Code, result.Stderr, "brew " + string.Join(" ", arguments));
                }
                case VoiceInstallKind.Winget:
                {
                    var winget = Exec.FindOnPath("winget")
                        ?? throw new ToolException("winget was not found. Install it from Microsoft.");
                    var result = Exec.Capture(
                        winget,
                        new[]
                        {
                            "install", "--id", step.Target, "-e",
                            "--accept-source-agreements", "--accept-package-agreements",
                        },
                        timeoutMs: 900_000);
                    return Report(ui, result.Code, result.Stderr, $"winget install {step.Target}");
                }
                case VoiceInstallKind.Hex:
                    return InstallHex(ui);
                default:
                    return false;
            }
        }
        catch (ToolException ex)
        {
            ui.Warn(ex.Message);
            return false;
        }
    }

    private static bool InstallHex(Ui ui)
    {
        if (OperatingSystem.IsWindows())
        {
            var powershell = Exec.FindOnPath("powershell")
                ?? throw new ToolException("PowerShell was not found.");
            var script =
                "iwr https://anoma.ly/hex/install-windows.ps1 -OutFile \"$env:TEMP\\hex-install.ps1\"; " +
                "& \"$env:TEMP\\hex-install.ps1\"";
            var result = Exec.Capture(
                powershell,
                new[] { "-ExecutionPolicy", "Bypass", "-Command", script },
                timeoutMs: 900_000);
            return Report(ui, result.Code, result.Stderr, "Hex installer");
        }

        if (OperatingSystem.IsMacOS())
        {
            var brew = Exec.FindOnPath("brew")
                ?? throw new ToolException("Homebrew was not found.");
            var result = Exec.Capture(
                brew,
                new[] { "install", "--cask", "anomalyco/tap/hex" },
                timeoutMs: 900_000);
            return Report(ui, result.Code, result.Stderr, "Hex cask");
        }

        var install = Exec.Capture(
            "/bin/sh",
            new[] { "-c", "curl -fsSL https://anoma.ly/hex/install-linux.sh | sh" },
            timeoutMs: 900_000);
        return Report(ui, install.Code, install.Stderr, "Hex installer");
    }

    private static bool Report(Ui ui, int code, string stderr, string used)
    {
        if (code == 0)
        {
            ui.Success($"{used} completed.");
            return true;
        }
        var detail = stderr.Trim();
        if (detail.Length > 400)
            detail = detail[..400] + "…";
        ui.Warn($"{used} failed (exit {code}){(detail.Length > 0 ? ": " + detail : "")}");
        return false;
    }
}
