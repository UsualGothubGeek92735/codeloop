using System.Text;

namespace ScriptGPT;

/// <summary>Writes mono 16-bit PCM WAV files from floating-point samples.</summary>
public static class WavWriter
{
    public static void Write(string path, double[] samples, int sampleRate = 22050)
    {
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        var dataBytes = samples.Length * 2;
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);
        foreach (var sample in samples)
            writer.Write((short)(Math.Clamp(sample, -1.0, 1.0) * short.MaxValue));
    }
}
