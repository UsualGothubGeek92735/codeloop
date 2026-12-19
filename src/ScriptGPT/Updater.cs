using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ScriptGPT;

public sealed record UpdateResult(bool Checked, bool UpdateAvailable, bool Installed, string Message);

/// <summary>
/// Checks the GitHub releases for the newest ScriptGPT build, downloads the
/// matching single-file executable and replaces the installed app.
/// </summary>
public static class Updater
{
    private const string Repo = "UsualGothubGeek92735/scriptgpt";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static string StampPath => Path.Combine(ConfigStore.ConfigDir, "last-update-check");

    public static bool IsCheckDue(DateTimeOffset last, DateTimeOffset now, TimeSpan interval) =>
        now - last >= interval;

    public static UpdateResult CheckAndInstall(bool force = false, Action<string>? progress = null, bool ignoreThrottle = false)
    {
        if (!ignoreThrottle)
        {
            var stamp = StampPath;
            try
            {
                if (File.Exists(stamp) &&
                    !IsCheckDue(File.GetLastWriteTimeUtc(stamp), DateTime.UtcNow, TimeSpan.FromHours(1)))
                    return new UpdateResult(true, false, false, "Update check skipped (checked recently).");
            }
            catch (IOException)
            {
                // Check anyway.
            }
        }

        var current = CurrentVersion();
        string tag;
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.github.com/repos/{Repo}/releases/latest");
            request.Headers.TryAddWithoutValidation("User-Agent", "ScriptGPT-Updater");
            using var response = Http.SendAsync(request, cts.Token).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                return new UpdateResult(false, false, false, $"Update check failed ({(int)response.StatusCode}).");
            using var document = JsonDocument.Parse(
                response.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult());
            tag = document.RootElement.TryGetProperty("tag_name", out var tagElement)
                ? tagElement.GetString() ?? ""
                : "";
            if (document.RootElement.TryGetProperty("assets", out var assetElements))
            {
                foreach (var asset in assetElements.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(url))
                        assets[name] = url;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            return new UpdateResult(false, false, false, "Could not check for updates: " + ex.Message);
        }

        try
        {
            Directory.CreateDirectory(ConfigStore.ConfigDir);
            File.WriteAllText(StampPath, DateTimeOffset.UtcNow.ToString("o"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The stamp is only an optimization.
        }

        var latest = ParseVersion(tag);
        if (latest is null)
            return new UpdateResult(false, false, false, $"Could not read the latest version ({tag}).");
        if (!force && latest.CompareTo(current) <= 0)
            return new UpdateResult(true, false, false, $"ScriptGPT {current.ToString(3)} is up to date.");

        var assetName = AssetName();
        if (assetName is null || !assets.TryGetValue(assetName, out var downloadUrl))
        {
            return new UpdateResult(
                true,
                true,
                false,
                $"ScriptGPT {tag} is available, but there is no build for " +
                $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}).");
        }

        progress?.Invoke($"Downloading ScriptGPT {tag}...");
        string downloaded;
        try
        {
            var extension = OperatingSystem.IsWindows() ? ".exe" : "";
            downloaded = Path.Combine(
                Path.GetTempPath(),
                "scriptgpt-update-" + Guid.NewGuid().ToString("N") + extension);
            using var response = DownloadHttp
                .GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead)
                .GetAwaiter()
                .GetResult();
            response.EnsureSuccessStatusCode();
            using var stream = File.Create(downloaded);
            response.Content.CopyToAsync(stream).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return new UpdateResult(true, true, false, "Download failed: " + ex.Message);
        }

        return Install(downloaded, progress)
            ? new UpdateResult(true, true, true, $"Updated to ScriptGPT {tag}. Restart the app to use it.")
            : new UpdateResult(true, true, false, $"Downloaded ScriptGPT {tag}, but could not replace the running app.");
    }

    public static Version CurrentVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    public static Version? ParseVersion(string tag)
    {
        var value = tag.Trim().TrimStart('v', 'V');
        var parts = value.Split('.', '-', '+');
        if (parts.Length == 0 || !int.TryParse(parts[0], out var major))
            return null;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var m) ? m : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;
        return new Version(major, minor, patch);
    }

    public static bool IsNewer(string tag, Version current) =>
        ParseVersion(tag) is { } latest && latest.CompareTo(current) > 0;

    public static string? AssetNameFor(string os, string architecture)
    {
        var arch = architecture.ToLowerInvariant() switch
        {
            "arm64" or "aarch64" => "arm64",
            "x64" or "x86_64" or "amd64" => "x86_64",
            _ => null,
        };
        if (arch is null)
            return null;
        return os.ToLowerInvariant() switch
        {
            "linux" => $"scriptgpt-linux-{arch}",
            "macos" or "osx" => "scriptgpt-macos-arm64",
            "windows" or "win" => "scriptgpt-windows-x86_64.exe",
            _ => null,
        };
    }

    private static string? AssetName()
    {
        var os = OperatingSystem.IsWindows() ? "windows"
            : OperatingSystem.IsMacOS() ? "macos"
            : "linux";
        return AssetNameFor(os, RuntimeInformation.OSArchitecture.ToString());
    }

    private static bool Install(string downloaded, Action<string>? progress)
    {
        var installation = Installation.Current();
        Directory.CreateDirectory(installation.InstallDir);

        if (OperatingSystem.IsWindows())
        {
            var target = Path.Combine(installation.InstallDir, "scriptgpt.exe");
            if (!IsRunningFrom(target))
            {
                try
                {
                    File.Copy(downloaded, target, overwrite: true);
                    File.Delete(downloaded);
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
            return ScheduleWindowsUpdate(downloaded, target, progress);
        }

        var unixTarget = Path.Combine(installation.InstallDir, "scriptgpt");
        try
        {
            var staging = unixTarget + ".new";
            File.Copy(downloaded, staging, overwrite: true);
            File.SetUnixFileMode(
                staging,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.Move(staging, unixTarget, overwrite: true);
            File.Delete(downloaded);
            progress?.Invoke($"Installed {unixTarget}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsRunningFrom(string target)
    {
        var running = Environment.ProcessPath;
        return running is not null &&
               string.Equals(
                   Path.GetFullPath(running),
                   Path.GetFullPath(target),
                   OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool ScheduleWindowsUpdate(string downloaded, string target, Action<string>? progress)
    {
        try
        {
            var script = Path.Combine(Path.GetTempPath(), "scriptgpt-update-" + Guid.NewGuid().ToString("N") + ".ps1");
            File.WriteAllText(script, $"""
Start-Sleep -Seconds 2
Copy-Item -LiteralPath '{downloaded}' -Destination '{target}' -Force
Start-Process -FilePath '{target}'
Remove-Item -LiteralPath '{downloaded}' -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath '{script}' -Force -ErrorAction SilentlyContinue
""");
            var psi = new ProcessStartInfo("powershell")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(script);
            progress?.Invoke("The update will install and restart after ScriptGPT exits.");
            return Process.Start(psi) is not null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
