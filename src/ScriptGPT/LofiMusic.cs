using System.Diagnostics;
using System.Text;

namespace ScriptGPT;

/// <summary>
/// Generates a random lofi loop locally and plays it in the background.
/// No audio files or network are needed.
/// </summary>
public static class LofiMusic
{
    private const int SampleRate = 22050;
    private static Process? _player;

    public static bool IsPlaying => _player is { HasExited: false };

    public static string Toggle()
    {
        if (IsPlaying)
        {
            Stop();
            return "Lofi music stopped.";
        }
        return Start()
            ? "Playing random lofi music. Press Ctrl+L again to stop."
            : "No audio player was found (ffplay, mpv, aplay, pw-play or afplay).";
    }

    public static bool Start()
    {
        Stop();
        var path = Path.Combine(ConfigStore.ConfigDir, "lofi.wav");
        Directory.CreateDirectory(ConfigStore.ConfigDir);
        Generate(path, 28);
        _player = Launch(path);
        return _player is not null;
    }

    public static void Stop()
    {
        if (_player is null)
            return;
        try
        {
            if (!_player.HasExited)
            {
                _player.Kill(entireProcessTree: true);
                _player.WaitForExit(2000);
            }
        }
        catch
        {
            // Player may already be gone.
        }
        _player.Dispose();
        _player = null;
    }

    public static void Generate(string path, double seconds)
    {
        var random = new Random();
        var bpm = 68 + random.Next(0, 11);
        var beat = 60.0 / bpm;
        const int bars = 8;
        var beatCount = bars * 4;
        var loopSeconds = Math.Min(seconds, beatCount * beat);
        const double tailSeconds = 0.6;
        var loopSamples = (int)(loopSeconds * SampleRate);
        var tailSamples = (int)(tailSeconds * SampleRate);
        var buffer = new double[loopSamples + tailSamples];

        var progressions = new[]
        {
            new[] { new[] { 60, 64, 67, 71 }, new[] { 57, 60, 64, 67 }, new[] { 62, 65, 69, 72 }, new[] { 55, 59, 62, 65 } },
            new[] { new[] { 53, 57, 60, 64 }, new[] { 52, 55, 59, 62 }, new[] { 50, 53, 57, 60 }, new[] { 48, 52, 55, 59 } },
            new[] { new[] { 58, 62, 65, 69 }, new[] { 55, 58, 62, 65 }, new[] { 53, 57, 60, 64 }, new[] { 51, 55, 58, 62 } },
            new[] { new[] { 60, 63, 67, 70 }, new[] { 57, 60, 64, 67 }, new[] { 53, 57, 60, 64 }, new[] { 55, 58, 62, 65 } },
        };
        var progression = progressions[random.Next(progressions.Length)];

        // Warm pads and bass, one chord every 8 beats.
        for (var chordIndex = 0; chordIndex < 4; chordIndex++)
        {
            var start = chordIndex * 8 * beat;
            var chord = progression[chordIndex];
            foreach (var note in chord)
                AddNote(buffer, start, 8 * beat + 2, MidiToFrequency(note), 0.016, 0.9, 3.4, 2);
            AddNote(buffer, start, 1.2, MidiToFrequency(chord[0] - 12), 0.13, 0.01, 0.5, 2);
            AddNote(buffer, start + 4 * beat, 1.2, MidiToFrequency(chord[0] - 12), 0.11, 0.01, 0.5, 2);
        }

        // Mellow keys, drums and hats.
        for (var beatIndex = 0; beatIndex < beatCount; beatIndex++)
        {
            var time = beatIndex * beat;
            var chord = progression[(beatIndex / 8) % 4];
            if (random.NextDouble() < 0.75)
            {
                var note = chord[random.Next(chord.Length)] + (random.Next(2) == 0 ? 12 : 24);
                AddNote(buffer, time, 1.6, MidiToFrequency(note), 0.065, 0.005, 0.55, 3);
            }
            if (beatIndex % 4 is 0 or 2)
                AddKick(buffer, time, 0.24);
            if (beatIndex % 4 is 1 or 3)
                AddNoise(buffer, time, 0.14, 0.10, 24, random, highPass: false);
            AddNoise(buffer, time + beat / 2, 0.045, 0.035, 60, random, highPass: true);
        }

        // Vinyl hiss and crackle.
        for (var index = 0; index < buffer.Length; index++)
        {
            buffer[index] += (random.NextDouble() * 2 - 1) * 0.0022;
            if (random.NextDouble() >= 0.00035)
                continue;
            var amplitude = 0.04 + random.NextDouble() * 0.07;
            var decay = 20 + random.NextDouble() * 45;
            for (var offset = 0; offset < 140 && index + offset < buffer.Length; offset++)
                buffer[index + offset] += (random.NextDouble() * 2 - 1) * Math.Exp(-offset / decay) * amplitude;
        }

        // Gentle master low-pass for warmth.
        var filtered = 0.0;
        const double alpha = 0.55;
        for (var index = 0; index < buffer.Length; index++)
        {
            filtered += alpha * (buffer[index] - filtered);
            buffer[index] = filtered;
        }

        // Wrap the decay tail into the start so the loop is seamless.
        for (var index = 0; index < tailSamples && index < loopSamples; index++)
            buffer[index] += buffer[loopSamples + index];

        var peak = 0.0;
        for (var index = 0; index < loopSamples; index++)
            peak = Math.Max(peak, Math.Abs(buffer[index]));
        var gain = peak > 0 ? 0.78 / peak : 1.0;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        var dataBytes = loopSamples * 2;
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);
        for (var index = 0; index < loopSamples; index++)
        {
            var value = Math.Tanh(buffer[index] * gain);
            writer.Write((short)(value * short.MaxValue));
        }
    }

    private static Process? Launch(string file)
    {
        var log = Path.Combine(ConfigStore.ConfigDir, "lofi.log");
        if (OperatingSystem.IsWindows())
        {
            var powershell = Exec.FindOnPath("powershell");
            if (powershell is null)
                return null;
            var psi = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(
                "$p = New-Object System.Media.SoundPlayer '" + file.Replace("'", "''") + "'; " +
                "$p.PlayLooping(); Start-Sleep -Seconds 2147483");
            return Process.Start(psi);
        }

        var quoted = "'" + file.Replace("'", "'\\''") + "'";
        var quotedLog = "'" + log.Replace("'", "'\\''") + "'";
        string? command = null;
        if (Exec.FindOnPath("ffplay") is not null)
            command = $"while true; do ffplay -nodisp -autoexit -loglevel error {quoted}; done";
        else if (Exec.FindOnPath("mpv") is not null)
            command = $"mpv --no-video --really-quiet --loop=inf {quoted}";
        else if (Exec.FindOnPath("afplay") is not null)
            command = $"while true; do afplay {quoted}; done";
        else if (Exec.FindOnPath("aplay") is not null)
            command = $"while true; do aplay -q {quoted}; done";
        else if (Exec.FindOnPath("pw-play") is not null)
            command = $"while true; do pw-play {quoted}; done";
        if (command is null)
            return null;

        var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, CreateNoWindow = true };
        shell.ArgumentList.Add("-c");
        shell.ArgumentList.Add($"{command} >{quotedLog} 2>&1");
        return Process.Start(shell);
    }

    private static void AddNote(
        double[] buffer,
        double startSeconds,
        double durationSeconds,
        double frequency,
        double amplitude,
        double attack,
        double decay,
        int harmonics = 1)
    {
        var start = (int)(startSeconds * SampleRate);
        var length = (int)(durationSeconds * SampleRate);
        for (var index = 0; index < length && start + index < buffer.Length; index++)
        {
            var time = index / (double)SampleRate;
            var envelope = Math.Min(1.0, attack > 0 ? time / attack : 1.0) * Math.Exp(-time / decay);
            var value = 0.0;
            for (var harmonic = 1; harmonic <= harmonics; harmonic++)
                value += Math.Sin(2 * Math.PI * frequency * harmonic * time) / harmonic;
            buffer[start + index] += value * envelope * amplitude;
        }
    }

    private static void AddKick(double[] buffer, double startSeconds, double amplitude)
    {
        var start = (int)(startSeconds * SampleRate);
        var length = (int)(0.2 * SampleRate);
        for (var index = 0; index < length && start + index < buffer.Length; index++)
        {
            var time = index / (double)SampleRate;
            var frequency = 92 * Math.Exp(-time * 18) + 38;
            buffer[start + index] +=
                Math.Sin(2 * Math.PI * frequency * time) * Math.Exp(-time * 14) * amplitude;
        }
    }

    private static void AddNoise(
        double[] buffer,
        double startSeconds,
        double durationSeconds,
        double amplitude,
        double decay,
        Random random,
        bool highPass)
    {
        var start = (int)(startSeconds * SampleRate);
        var length = (int)(durationSeconds * SampleRate);
        var previous = 0.0;
        for (var index = 0; index < length && start + index < buffer.Length; index++)
        {
            var time = index / (double)SampleRate;
            var noise = random.NextDouble() * 2 - 1;
            var value = highPass ? noise - previous : noise;
            previous = noise;
            buffer[start + index] += value * Math.Exp(-time * decay) * amplitude;
        }
    }

    private static double MidiToFrequency(int midi) => 440 * Math.Pow(2, (midi - 69) / 12.0);
}
