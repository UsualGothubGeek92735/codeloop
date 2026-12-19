using System.Diagnostics;

namespace ScriptGPT;

public enum SoundCue
{
    User,
    Assistant,
    Typing,
}

/// <summary>Short generated UI sounds: a soft send blip and a mellow reply chime.</summary>
public static class SoundEffects
{
    private const int SampleRate = 22050;
    private static DateTime _lastTyping = DateTime.MinValue;
    private static Process? _typingPlayer;

    public static void Play(SoundCue cue, Config config)
    {
        if (!config.SoundEffects)
            return;
        try
        {
            Launch(EnsureSound(cue));
        }
        catch
        {
            // Sound is a nicety; never break the UI.
        }
    }

    /// <summary>Soft key tick, throttled so fast typing never spawns a process storm.</summary>
    public static void PlayTyping(Config config)
    {
        if (!config.SoundEffects)
            return;
        var now = DateTime.UtcNow;
        if ((now - _lastTyping).TotalMilliseconds < 90 || _typingPlayer is { HasExited: false })
            return;
        _lastTyping = now;
        try
        {
            _typingPlayer?.Dispose();
            _typingPlayer = Launch(EnsureSound(SoundCue.Typing));
        }
        catch
        {
            // Ignore audio failures.
        }
    }

    private static string EnsureSound(SoundCue cue)
    {
        var directory = Path.Combine(ConfigStore.ConfigDir, "sounds");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, cue.ToString().ToLowerInvariant() + ".wav");
        if (!File.Exists(path) || new FileInfo(path).Length < 100)
            Generate(path, cue);
        return path;
    }

    public static void Generate(string path, SoundCue cue)
    {
        if (cue == SoundCue.Typing)
        {
            var click = new double[(int)(0.045 * SampleRate)];
            var noise = new Random(7);
            for (var index = 0; index < click.Length; index++)
            {
                var time = index / (double)SampleRate;
                var envelope = Math.Exp(-time * 120);
                click[index] =
                    (Math.Sin(2 * Math.PI * 1900 * time) * 0.5 +
                     (noise.NextDouble() * 2 - 1) * 0.2) * envelope * 0.18;
            }
            WavWriter.Write(path, click, SampleRate);
            return;
        }

        var duration = cue == SoundCue.User ? 0.12 : 0.5;
        var buffer = new double[(int)(duration * SampleRate)];
        if (cue == SoundCue.User)
        {
            for (var index = 0; index < buffer.Length; index++)
            {
                var time = index / (double)SampleRate;
                var envelope = Math.Exp(-time * 45) * Math.Min(1, time / 0.004);
                buffer[index] =
                    Math.Sin(2 * Math.PI * 740 * time) * envelope * 0.32 +
                    Math.Sin(2 * Math.PI * 1480 * time) * envelope * 0.10;
            }
        }
        else
        {
            AddChime(buffer, 0.00, 659.25, 0.16, 0.26);
            AddChime(buffer, 0.11, 987.77, 0.20, 0.22);
            AddChime(buffer, 0.22, 1318.51, 0.16, 0.14);
        }

        var peak = buffer.Max(sample => Math.Abs(sample));
        var gain = peak > 0 ? 0.6 / peak : 1.0;
        for (var index = 0; index < buffer.Length; index++)
            buffer[index] *= gain;
        WavWriter.Write(path, buffer, SampleRate);
    }

    private static void AddChime(
        double[] buffer,
        double startSeconds,
        double frequency,
        double decay,
        double amplitude)
    {
        var start = (int)(startSeconds * SampleRate);
        for (var index = start; index < buffer.Length; index++)
        {
            var time = (index - start) / (double)SampleRate;
            var envelope = Math.Exp(-time / decay) * Math.Min(1, time / 0.005);
            buffer[index] +=
                (Math.Sin(2 * Math.PI * frequency * time) +
                 0.35 * Math.Sin(4 * Math.PI * frequency * time)) * envelope * amplitude;
        }
    }

    private static Process? Launch(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var powershell = Exec.FindOnPath("powershell");
            if (powershell is null)
                return null;
            var psi = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(
                "(New-Object System.Media.SoundPlayer '" + path.Replace("'", "''") + "').PlaySync()");
            return Process.Start(psi);
        }

        var quoted = "'" + path.Replace("'", "'\\''") + "'";
        string? command = null;
        if (Exec.FindOnPath("ffplay") is not null)
            command = $"ffplay -nodisp -autoexit -loglevel quiet {quoted}";
        else if (Exec.FindOnPath("afplay") is not null)
            command = $"afplay {quoted}";
        else if (Exec.FindOnPath("paplay") is not null)
            command = $"paplay {quoted}";
        else if (Exec.FindOnPath("aplay") is not null)
            command = $"aplay -q {quoted}";
        if (command is null)
            return null;

        var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, CreateNoWindow = true };
        shell.ArgumentList.Add("-c");
        shell.ArgumentList.Add($"{command} >/dev/null 2>&1");
        return Process.Start(shell);
    }
}
