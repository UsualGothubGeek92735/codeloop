using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScriptGPT;

public sealed record ModelSpec(
    string Name,
    string Params,
    double MinRamGb,
    double DownloadGb,
    int Quality,
    string Note);

public sealed record Hardware(
    string OsName,
    string Arch,
    string Cpu,
    int Cores,
    double RamGb,
    string? Gpu = null,
    double? VramGb = null,
    bool UnifiedMemory = false,
    IReadOnlyList<string>? Notes = null);

public static class HardwareDetector
{
    // Approximate Q4 quantization download sizes.
    public static readonly IReadOnlyList<ModelSpec> Catalog = new[]
    {
        new ModelSpec("qwen2.5-coder:1.5b", "1.5B", 4, 1.0, 1, "fast, good for small edits"),
        new ModelSpec("qwen2.5-coder:3b", "3B", 6, 2.0, 2, "small and quick"),
        new ModelSpec("qwen2.5-coder:7b", "7B", 10, 4.7, 3, "good balance of speed and quality"),
        new ModelSpec("qwen2.5-coder:14b", "14B", 18, 9.0, 4, "strong coding quality"),
        new ModelSpec("qwen2.5-coder:32b", "32B", 30, 20.0, 5, "best coding quality, needs a lot of memory"),
    };

    public static Hardware Detect()
    {
        var os = OperatingSystem.IsWindows() ? "Windows"
            : OperatingSystem.IsMacOS() ? "macOS"
            : OperatingSystem.IsLinux() ? "Linux"
            : RuntimeInformation.OSDescription;
        var arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        var ram = Math.Round(TotalRamBytes() / 1024d / 1024d / 1024d, 1);
        var hw = new Hardware(os, arch, CpuName(), Environment.ProcessorCount, ram);

        var nvidia = NvidiaGpu();
        if (nvidia is not null)
            return hw with { Gpu = nvidia.Value.Name, VramGb = nvidia.Value.VramGb };

        if (OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64)
        {
            var chip = Run("sysctl", "-n", "machdep.cpu.brand_string") ?? "Apple Silicon";
            return hw with
            {
                Gpu = $"{chip} GPU (Metal)",
                UnifiedMemory = true,
                Notes = new[] { "Unified memory: the GPU can use most of system RAM." },
            };
        }

        var amd = AmdGpu();
        if (amd is not null)
            return hw with { Gpu = amd.Value.Name, VramGb = amd.Value.VramGb };

        return hw;
    }

    public static double MemoryBudgetGb(Hardware hw)
    {
        if (hw.UnifiedMemory)
            return Math.Round(hw.RamGb * 0.65, 1);
        if (hw.VramGb is { } vram)
            return Math.Round(Math.Min(vram * 0.9, hw.RamGb * 0.8), 1);
        // CPU-only inference is slow; do not recommend huge models just because RAM is large.
        return Math.Round(Math.Min(hw.RamGb * 0.6, 12.0), 1);
    }

    public static ModelSpec RecommendModel(Hardware hw)
    {
        var budget = MemoryBudgetGb(hw);
        var cpuOnly = hw.Gpu is null;
        var best = Catalog[0];
        foreach (var spec in Catalog)
        {
            var need = spec.DownloadGb + 2.5; // weights + KV cache / runtime overhead
            if (need > budget || spec.MinRamGb > hw.RamGb)
                continue;
            if (cpuOnly && spec.Quality > 3)
                continue;
            best = spec;
        }
        return best;
    }

    public static string Describe(Hardware hw)
    {
        var lines = new List<string>
        {
            $"OS:    {hw.OsName} ({hw.Arch})",
            $"CPU:   {hw.Cpu} ({hw.Cores} cores)",
            $"RAM:   {hw.RamGb:F1} GB",
        };
        if (hw.Gpu is not null)
        {
            var mem = hw.UnifiedMemory ? "unified memory" : $"{hw.VramGb:F1} GB VRAM";
            lines.Add($"GPU:   {hw.Gpu} ({mem})");
        }
        else
        {
            lines.Add("GPU:   none detected (CPU inference)");
        }
        lines.Add($"Model memory budget: ~{MemoryBudgetGb(hw):F1} GB");
        if (hw.Notes is not null)
            lines.AddRange(hw.Notes.Select(n => $"Note:  {n}"));
        return string.Join(Environment.NewLine, lines);
    }

    public static string? FitWarning(Hardware hw, string model, bool suggestUpgrade = true)
    {
        var spec = Catalog.FirstOrDefault(s => s.Name == model);
        if (spec is null)
            return null;
        var recommended = RecommendModel(hw);
        var budget = MemoryBudgetGb(hw);
        if (spec.DownloadGb + 2.5 > budget)
        {
            return recommended.Name == model
                ? suggestUpgrade
                    ? $"{model} is the smallest model in the catalog but may be slow on this hardware ({budget:F1} GB memory budget)."
                    : null
                : $"{model} may not fit your hardware (budget ~{budget:F1} GB). Recommended: {recommended.Name}.";
        }
        if (suggestUpgrade && spec.Quality < recommended.Quality)
            return $"Your hardware can run {recommended.Name} for better results (currently {model}). Run `scriptgpt setup` to switch.";
        return null;
    }

    private static double TotalRamBytes()
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (!line.StartsWith("MemTotal:", StringComparison.Ordinal))
                        continue;
                    var kb = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
                    return double.Parse(kb) * 1024;
                }
            }
            catch
            {
                // fall through
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (Run("sysctl", "-n", "hw.memsize") is { } value && double.TryParse(value, out var bytes))
                return bytes;
        }
        else if (OperatingSystem.IsWindows())
        {
            var status = new MEMORYSTATUSEX();
            status.dwLength = (uint)Marshal.SizeOf(status);
            if (GlobalMemoryStatusEx(ref status))
                return status.ullTotalPhys;
        }
        return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    }

    private static string CpuName()
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                string? fallback = null;
                foreach (var line in File.ReadLines("/proc/cpuinfo"))
                {
                    if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
                        return line.Split(':', 2)[1].Trim();
                    if ((line.StartsWith("Model", StringComparison.OrdinalIgnoreCase) ||
                         line.StartsWith("Hardware", StringComparison.OrdinalIgnoreCase)) &&
                        line.Contains(':') && fallback is null)
                        fallback = line.Split(':', 2)[1].Trim();
                }
                if (fallback is not null)
                    return fallback;
            }
            catch
            {
                // fall through
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (Run("sysctl", "-n", "machdep.cpu.brand_string") is { } value)
                return value;
        }
        else if (OperatingSystem.IsWindows())
        {
            var value = Run("powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Processor).Name");
            if (!string.IsNullOrWhiteSpace(value))
                return value.Split('\n')[0].Trim();
        }
        return RuntimeInformation.ProcessArchitecture.ToString();
    }

    private static (string Name, double VramGb)? NvidiaGpu()
    {
        var output = Run("nvidia-smi", "--query-gpu=name,memory.total", "--format=csv,noheader,nounits");
        if (string.IsNullOrWhiteSpace(output))
            return null;
        (string Name, double Vram)? best = null;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || !double.TryParse(parts[1], out var mb))
                continue;
            var vram = Math.Round(mb / 1024d, 1);
            if (best is null || vram > best.Value.Vram)
                best = (parts[0], vram);
        }
        return best;
    }

    private static (string Name, double VramGb)? AmdGpu()
    {
        if (!OperatingSystem.IsLinux())
            return null;
        long total = 0;
        try
        {
            foreach (var dir in Directory.GetDirectories("/sys/class/drm", "card*"))
            {
                var file = Path.Combine(dir, "device", "mem_info_vram_total");
                if (!File.Exists(file))
                    continue;
                var text = File.ReadAllText(file).Trim();
                if (long.TryParse(text, out var value))
                    total += value;
            }
        }
        catch
        {
            return null;
        }
        return total > 0 ? ("AMD GPU", Math.Round(total / 1024d / 1024d / 1024d, 1)) : null;
    }

    internal static string? Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            if (!process.WaitForExit(10000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            return process.ExitCode == 0 ? output.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
