using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScriptGPT;

public sealed record VoiceBackends(
    string? Recorder,
    string? Transcriber,
    string? Speaker,
    bool CaptureDevice,
    string Details)
{
    public bool ReadyForChat =>
        Recorder is not null && CaptureDevice && Transcriber is not null;
}

/// <summary>
/// Voice chat: records with the system recorder, transcribes with a local
/// speech-to-text tool, and speaks replies with a local text-to-speech tool.
/// The wake word starts a new voice conversation.
/// </summary>
public static class Voice
{
    public static VoiceBackends Detect(Config config)
    {
        var recorder = OperatingSystem.IsLinux()
            ? Exec.FindOnPath("arecord") ?? Exec.FindOnPath("pw-record") ?? Exec.FindOnPath("rec")
            : Exec.FindOnPath("rec") ?? Exec.FindOnPath("ffmpeg");

        var capture = HasCaptureDevice(recorder);
        var transcriber = !string.IsNullOrWhiteSpace(config.VoiceListenCommand)
            ? "configured"
            : Exec.FindOnPath("hex") is not null
                ? "hex"
                : Exec.FindOnPath("whisper") is not null
                    ? "whisper"
                    : Exec.FindOnPath("whisper-cli") is not null
                        ? "whisper-cli"
                        : Exec.FindOnPath("vosk-transcriber") is not null
                            ? "vosk-transcriber"
                            : null;
        var speaker = !string.IsNullOrWhiteSpace(config.VoiceSpeakCommand)
            ? "configured"
            : Exec.FindOnPath("espeak-ng") is not null
                ? "espeak-ng"
                : Exec.FindOnPath("espeak") is not null
                    ? "espeak"
                    : Exec.FindOnPath("say") is not null
                        ? "say"
                        : OperatingSystem.IsWindows() && Exec.FindOnPath("powershell") is not null
                            ? "powershell"
                            : Exec.FindOnPath("piper") is not null
                                ? "piper"
                                : null;

        var details = string.Join(
            Environment.NewLine,
            $"wake word:      {config.WakeWord}",
            $"recorder:       {recorder ?? "not found (install arecord, pipewire or sox)"}",
            $"microphone:     {(capture ? "detected" : "NOT detected (no capture device)")}",
            $"speech-to-text: {transcriber ?? "not found (install whisper/vosk or set voiceListenCommand)"}",
            $"text-to-speech: {speaker ?? "not found (install espeak-ng/piper or set voiceSpeakCommand)"}");
        return new VoiceBackends(recorder, transcriber, speaker, capture, details);
    }

    private static bool HasCaptureDevice(string? recorder)
    {
        if (recorder is null)
            return false;
        if (OperatingSystem.IsLinux())
        {
            if (Path.GetFileName(recorder).StartsWith("arecord", StringComparison.Ordinal))
            {
                var result = Exec.Capture(recorder, new[] { "-l" }, timeoutMs: 5000);
                return result.Stdout.Contains("card ", StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }
        if (OperatingSystem.IsWindows())
            return Exec.FindOnPath("ffmpeg") is not null && WindowsMicrophone() is not null;
        return true;
    }

    public static bool ContainsWakeWord(string text, string wakeWord)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(wakeWord))
            return false;
        var haystack = Normalize(text);
        var needle = Normalize(wakeWord);
        return needle.Length > 0 && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    public static string StripWakeWord(string text, string wakeWord)
    {
        if (string.IsNullOrWhiteSpace(wakeWord))
            return text.Trim();
        var pattern = string.Join(@"\s*", wakeWord.Select(character => Regex.Escape(character.ToString())));
        var stripped = Regex.Replace(text, pattern, "", RegexOptions.IgnoreCase);
        stripped = Regex.Replace(
            stripped,
            @"^\s*(hey|hi|ok|okay|yo|hello)[\s,!.]+",
            "",
            RegexOptions.IgnoreCase);
        return stripped.Trim(' ', ',', '.', '!', '?');
    }

    private static string Normalize(string value) =>
        new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Blocks while listening. Ctrl+C (or the cancellation token) stops it.</summary>
    public static int RunSession(
        Config config,
        Action<string> say,
        Func<string, string> ask,
        CancellationToken cancellation = default)
    {
        var backends = Detect(config);
        say(backends.Details);
        if (!backends.ReadyForChat)
        {
            say("Voice chat is not available yet. Install a microphone and the missing tools above, then try again.");
            return 1;
        }

        var stop = false;
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop = true;
        };
        var handlerAttached = false;
        try
        {
            try { Console.CancelKeyPress += handler; handlerAttached = true; } catch { /* no console */ }

            var activeUntil = DateTime.MinValue;
            say($"Listening. Say \"{config.WakeWord}\" to start a new voice chat. Ctrl+C stops.");
            while (!stop && !cancellation.IsCancellationRequested)
            {
                var heard = Listen(config, backends, seconds: 4);
                if (string.IsNullOrWhiteSpace(heard))
                    continue;
                heard = heard.Trim();
                say($"heard: {heard}");

                if (ContainsWakeWord(heard, config.WakeWord))
                {
                    activeUntil = DateTime.UtcNow.AddSeconds(60);
                    var remainder = StripWakeWord(heard, config.WakeWord);
                    say("Wake word detected - starting a new voice chat.");
                    if (remainder.Length == 0)
                    {
                        Speak("I'm listening.", config, backends);
                        continue;
                    }
                    heard = remainder;
                }
                else if (DateTime.UtcNow > activeUntil)
                {
                    continue;
                }

                activeUntil = DateTime.UtcNow.AddSeconds(60);
                var answer = ask(heard);
                Speak(answer, config, backends);
            }
        }
        finally
        {
            if (handlerAttached)
                Console.CancelKeyPress -= handler;
        }
        return 0;
    }

    public static string? Listen(Config config, VoiceBackends backends, int seconds)
    {
        if (backends.Recorder is null || !backends.CaptureDevice || backends.Transcriber is null)
            return null;

        var file = Path.Combine(
            Path.GetTempPath(),
            "scriptgpt-voice-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var record = Record(backends.Recorder, file, seconds);
            if (record.Code != 0 && !File.Exists(file))
                return null;
            return Transcribe(config, file, backends.Transcriber);
        }
        finally
        {
            try { File.Delete(file); } catch { /* ignore */ }
        }
    }

    private static (int Code, string Stdout, string Stderr) Record(
        string recorder,
        string file,
        int seconds)
    {
        var name = Path.GetFileName(recorder);
        if (name.StartsWith("arecord", StringComparison.Ordinal))
        {
            return Exec.Capture(
                recorder,
                new[] { "-q", "-f", "S16_LE", "-r", "16000", "-c", "1", "-d", seconds.ToString(), file },
                timeoutMs: (seconds + 5) * 1000);
        }
        if (name.StartsWith("pw-record", StringComparison.Ordinal))
        {
            return Exec.Capture(
                recorder,
                new[] { "--rate", "16000", "--channels", "1", file },
                timeoutMs: seconds * 1000);
        }
        if (name.StartsWith("ffmpeg", StringComparison.Ordinal))
        {
            if (OperatingSystem.IsWindows())
            {
                var device = WindowsMicrophone();
                if (device is null)
                    return (-1, "", "No Windows microphone was found. Set SCRIPTGPT_MIC after listing devices with: ffmpeg -list_devices true -f dshow -i dummy");
                return Exec.Capture(
                    recorder,
                    new[] { "-y", "-f", "dshow", "-i", $"audio={device}", "-t", seconds.ToString(), file },
                    timeoutMs: (seconds + 10) * 1000);
            }
            var input = Environment.GetEnvironmentVariable("SCRIPTGPT_MIC") ?? ":0";
            return Exec.Capture(
                recorder,
                new[] { "-y", "-f", "avfoundation", "-i", input, "-t", seconds.ToString(), file },
                timeoutMs: (seconds + 10) * 1000);
        }
        return Exec.Capture(
            recorder,
            new[] { "-q", "-r", "16000", "-c", "1", file, "trim", "0", seconds.ToString() },
            timeoutMs: (seconds + 5) * 1000);
    }

    private static string? WindowsMicrophone()
    {
        var configured = Environment.GetEnvironmentVariable("SCRIPTGPT_MIC");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        var ffmpeg = Exec.FindOnPath("ffmpeg");
        if (ffmpeg is null)
            return null;
        var result = Exec.Capture(
            ffmpeg,
            new[] { "-list_devices", "true", "-f", "dshow", "-i", "dummy" },
            timeoutMs: 10_000);
        var match = Regex.Match(result.Stderr, "\"([^\"]+)\"\\s+\\(audio\\)");
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? Transcribe(Config config, string file, string? transcriber)
    {
        if (!string.IsNullOrWhiteSpace(config.VoiceListenCommand))
            return RunTemplate(config.VoiceListenCommand, file);

        var executable = transcriber is null ? null : Exec.FindOnPath(transcriber);
        if (executable is null)
            return null;

        if (transcriber == "hex")
        {
            // Hex is OpenCode's local dictation app. Its control CLI needs the app
            // running, so start it if needed, then transcribe the WAV locally.
            Exec.Capture(executable, new[] { "start" }, timeoutMs: 60_000);
            var result = Exec.Capture(executable, new[] { "transcribe", file }, timeoutMs: 600_000);
            return result.Code == 0 ? ExtractTranscript(result.Stdout) : null;
        }
        if (transcriber == "whisper")
        {
            var directory = Path.GetDirectoryName(file)!;
            var baseName = Path.GetFileNameWithoutExtension(file);
            Exec.Capture(
                executable,
                new[] { file, "--model", "base", "--output_format", "txt", "--output_dir", directory },
                timeoutMs: 300_000);
            var textPath = Path.Combine(directory, baseName + ".txt");
            return File.Exists(textPath) ? File.ReadAllText(textPath).Trim() : null;
        }
        if (transcriber == "whisper-cli")
        {
            var model = Environment.GetEnvironmentVariable("SCRIPTGPT_WHISPER_MODEL");
            if (string.IsNullOrEmpty(model))
                return null;
            var result = Exec.Capture(
                executable,
                new[] { "-m", model, "-f", file, "-nt" },
                timeoutMs: 300_000);
            return result.Stdout.Trim();
        }
        if (transcriber == "vosk-transcriber")
        {
            var model = Environment.GetEnvironmentVariable("SCRIPTGPT_VOSK_MODEL");
            if (string.IsNullOrEmpty(model))
                return null;
            var result = Exec.Capture(
                executable,
                new[] { "-i", file, "-m", model },
                timeoutMs: 300_000);
            return result.Stdout.Trim();
        }
        return null;
    }

    public static string ExtractTranscript(string output)
    {
        var text = output.Trim();
        if (text.Length == 0)
            return text;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "transcript", "text", "result" })
                {
                    if (document.RootElement.TryGetProperty(name, out var value) &&
                        value.ValueKind == JsonValueKind.String)
                        return value.GetString()?.Trim() ?? "";
                }
            }
        }
        catch (JsonException)
        {
            // Plain-text output is the normal case.
        }
        return text;
    }

    private static string RunTemplate(string template, string file)    {
        var directory = Path.GetDirectoryName(file) ?? ".";
        var baseName = Path.GetFileNameWithoutExtension(file);
        var command = template
            .Replace("{file}", QuoteForShell(file))
            .Replace("{dir}", QuoteForShell(directory))
            .Replace("{base}", baseName);
        var result = RunShell(command, 300_000);
        return result.Stdout.Trim();
    }

    public static void Speak(string text, Config config, VoiceBackends backends)
    {
        if (string.IsNullOrWhiteSpace(text) || backends.Speaker is null)
            return;

        var spoken = text.Length > 1200 ? text[..1200] : text;
        var voice = config.VoiceName?.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(config.VoiceSpeakCommand))
        {
            RunShell(
                config.VoiceSpeakCommand
                    .Replace("{text}", QuoteForShell(spoken))
                    .Replace("{voice}", QuoteForShell(voice)),
                60_000);
            return;
        }

        var executable = Exec.FindOnPath(backends.Speaker);
        if (executable is null)
            return;
        if (backends.Speaker is "espeak-ng" or "espeak")
        {
            var args = new List<string>();
            if (voice.Length > 0)
            {
                args.Add("-v");
                args.Add(voice);
            }
            args.Add("-s");
            args.Add("160");
            args.Add(spoken);
            Exec.Capture(executable, args, timeoutMs: 60_000);
        }
        else if (backends.Speaker == "say")
        {
            var args = voice.Length > 0 ? new[] { "-v", voice, spoken } : new[] { spoken };
            Exec.Capture(executable, args, timeoutMs: 60_000);
        }
        else if (backends.Speaker == "powershell")
        {
            var select = voice.Length > 0
                ? $"$s.SelectVoice('{voice.Replace("'", "''")}'); "
                : "";
            Exec.Capture(
                executable,
                new[]
                {
                    "-NoProfile", "-Command",
                    "Add-Type -AssemblyName System.Speech; " +
                    "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer; " +
                    select +
                    "$s.Speak([Console]::In.ReadToEnd())",
                },
                stdin: spoken,
                timeoutMs: 60_000);
        }
        // piper needs a voice model; set voiceSpeakCommand for it.
    }

    public static string ListVoices(Config config)
    {
        var backends = Detect(config);
        if (backends.Speaker is null)
            return "No text-to-speech engine found. Run `scriptgpt voice-setup` first.";
        if (backends.Speaker == "configured")
            return "You are using a custom voiceSpeakCommand; the available voices depend on that command.";

        var executable = Exec.FindOnPath(backends.Speaker);
        if (executable is null)
            return $"Text-to-speech engine not found: {backends.Speaker}";
        if (backends.Speaker is "espeak-ng" or "espeak")
            return TruncateLines(Exec.Capture(executable, new[] { "--voices" }, timeoutMs: 10_000).Stdout, 40);
        if (backends.Speaker == "say")
            return TruncateLines(Exec.Capture(executable, new[] { "-v", "?" }, timeoutMs: 10_000).Stdout, 40);
        if (backends.Speaker == "powershell")
        {
            var result = Exec.Capture(
                executable,
                new[]
                {
                    "-NoProfile", "-Command",
                    "Add-Type -AssemblyName System.Speech; " +
                    "(New-Object System.Speech.Synthesis.SpeechSynthesizer).GetInstalledVoices() | " +
                    "ForEach-Object { $_.VoiceInfo.Name }",
                },
                timeoutMs: 15_000);
            return TruncateLines(result.Stdout, 40);
        }
        return $"Listing voices is not supported for {backends.Speaker}.";
    }

    private static string TruncateLines(string text, int maxLines)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length <= maxLines)
            return text.Trim();
        return string.Join(Environment.NewLine, lines.Take(maxLines)) +
               $"{Environment.NewLine}... ({lines.Length - maxLines} more lines)";
    }

    private static (int Code, string Stdout, string Stderr) RunShell(string command, int timeoutMs) =>
        OperatingSystem.IsWindows()
            ? Exec.Capture("cmd.exe", new[] { "/c", command }, timeoutMs: timeoutMs)
            : Exec.Capture("/bin/sh", new[] { "-c", command }, timeoutMs: timeoutMs);

    private static string QuoteForShell(string value) =>
        OperatingSystem.IsWindows()
            ? "\"" + value.Replace("\"", "\\\"") + "\""
            : "'" + value.Replace("'", "'\\''") + "'";
}
