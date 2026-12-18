using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScriptGPT;

/// <summary>
/// Drives the user's installed Chrome/Edge/Chromium through the Chrome DevTools
/// Protocol using the built-in WebSocket client. No browser download required.
/// </summary>
public sealed class BrowserSession
{
    private readonly bool _headless;
    private Process? _process;
    private ClientWebSocket? _socket;
    private int _nextId;
    private int _port;
    private string? _profileDir;

    public BrowserSession(bool headless)
    {
        _headless = headless;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
    }

    public static string? FindBrowser()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[]
                     {
                         Environment.GetEnvironmentVariable("ProgramFiles"),
                         Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                         Environment.GetEnvironmentVariable("LocalAppData"),
                     })
            {
                if (string.IsNullOrEmpty(root))
                    continue;
                candidates.Add(Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe"));
                candidates.Add(Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe"));
                candidates.Add(Path.Combine(root, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"));
                candidates.Add(Path.Combine(root, "Chromium", "Application", "chrome.exe"));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.AddRange(new[]
            {
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                "/Applications/Brave Browser.app/Contents/MacOS/Brave Browser",
                "/Applications/Chromium.app/Contents/MacOS/Chromium",
            });
        }
        else
        {
            foreach (var name in new[]
                     {
                         "google-chrome", "google-chrome-stable", "chromium", "chromium-browser",
                         "microsoft-edge", "brave-browser",
                     })
            {
                if (Exec.FindOnPath(name) is { } found)
                    candidates.Add(found);
            }
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private void Ensure()
    {
        if (_socket is { State: WebSocketState.Open })
            return;

        Cleanup();
        var executable = FindBrowser()
            ?? throw new ToolException(
                "No Chrome, Edge, Brave or Chromium browser was found. Install one (for example from https://www.google.com/chrome/).");

        _port = FreePort();
        _profileDir = Path.Combine(Path.GetTempPath(), "scriptgpt-browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_profileDir);

        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in BuildArguments())
            psi.ArgumentList.Add(arg);
        _process = Process.Start(psi) ?? throw new ToolException("Could not start the browser.");
        _ = _process.StandardOutput.ReadToEndAsync();
        _ = _process.StandardError.ReadToEndAsync();

        var websocketUrl = WaitForPageTarget();
        _socket = new ClientWebSocket();
        try
        {
            _socket.ConnectAsync(new Uri(websocketUrl), CancellationToken.None)
                .Wait(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            Cleanup();
            throw new ToolException($"Could not connect to the browser: {ex.Message}");
        }
        if (_socket.State != WebSocketState.Open)
        {
            Cleanup();
            throw new ToolException("Could not connect to the browser.");
        }
    }

    private IEnumerable<string> BuildArguments()
    {
        if (_headless)
            yield return "--headless=new";
        yield return $"--remote-debugging-port={_port}";
        yield return "--remote-allow-origins=*";
        yield return $"--user-data-dir={_profileDir}";
        yield return "--no-first-run";
        yield return "--no-default-browser-check";
        yield return "--disable-background-networking";
        yield return "--disable-sync";
        yield return "--disable-extensions";
        yield return "--disable-popup-blocking";
        yield return "--disable-dev-shm-usage";
        yield return "--mute-audio";
        yield return "about:blank";
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private string WaitForPageTarget()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (_process?.HasExited == true)
                throw new ToolException("The browser exited while starting.");
            try
            {
                var json = http.GetStringAsync($"http://127.0.0.1:{_port}/json/list").GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                foreach (var target in doc.RootElement.EnumerateArray())
                {
                    if (target.TryGetProperty("type", out var type) && type.GetString() == "page" &&
                        target.TryGetProperty("webSocketDebuggerUrl", out var ws) &&
                        ws.GetString() is { } url)
                        return url;
                }
            }
            catch
            {
                // Browser is still starting.
            }
            Thread.Sleep(250);
        }
        Cleanup();
        throw new ToolException("The browser did not expose a page within 30 seconds.");
    }

    private JsonElement Send(string method, object? parameters = null, int timeoutMs = 30_000)
    {
        Ensure();
        var id = ++_nextId;
        var payload = new Dictionary<string, object?> { ["id"] = id, ["method"] = method };
        if (parameters is not null)
            payload["params"] = parameters;
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));

        try
        {
            _socket!.SendAsync(
                    new ArraySegment<byte>(bytes),
                    WebSocketMessageType.Text,
                    true,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();

            using var cts = new CancellationTokenSource(timeoutMs);
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                var result = _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token)
                    .GetAwaiter()
                    .GetResult();
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new ToolException("The browser connection was closed.");
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;

                var text = Encoding.UTF8.GetString(message.ToArray());
                message.SetLength(0);
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.TryGetProperty("id", out var responseId) &&
                    responseId.ValueKind == JsonValueKind.Number &&
                    responseId.GetInt32() == id)
                {
                    if (root.TryGetProperty("error", out var error))
                        throw new ToolException($"Browser error: {error}");
                    return root.TryGetProperty("result", out var resultElement)
                        ? resultElement.Clone()
                        : default;
                }
                // Otherwise it is an event; keep reading until our response arrives.
            }
        }
        catch (OperationCanceledException)
        {
            Cleanup();
            throw new ToolException($"Browser command timed out after {timeoutMs} ms: {method}");
        }
        catch (WebSocketException ex)
        {
            Cleanup();
            throw new ToolException($"Browser connection failed: {ex.Message}");
        }
    }

    private JsonElement Evaluate(string expression)
    {
        var response = Send("Runtime.evaluate", new
        {
            expression,
            returnByValue = true,
            awaitPromise = true,
        });
        if (response.ValueKind == JsonValueKind.Object &&
            response.TryGetProperty("exceptionDetails", out var exception))
        {
            var message = exception.TryGetProperty("exception", out var detail) &&
                          detail.TryGetProperty("description", out var description)
                ? description.GetString()
                : exception.TryGetProperty("text", out var text) ? text.GetString() : "unknown JavaScript error";
            throw new ToolException($"JavaScript error: {message}");
        }
        return response.ValueKind == JsonValueKind.Object &&
               response.TryGetProperty("result", out var result) &&
               result.TryGetProperty("value", out var value)
            ? value
            : default;
    }

    private string EvalString(string expression)
    {
        var value = Evaluate(expression);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => value.ToString(),
        };
    }

    private bool EvalBool(string expression)
    {
        var value = Evaluate(expression);
        return value.ValueKind == JsonValueKind.True ||
               (value.ValueKind == JsonValueKind.String && value.GetString() == "true");
    }

    private void WaitForReady(int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                var state = EvalString("document.readyState");
                if (state is "complete" or "interactive")
                {
                    Thread.Sleep(300);
                    return;
                }
            }
            catch (ToolException)
            {
                // A navigation may be replacing the execution context; retry.
            }
            Thread.Sleep(200);
        }
    }

    public string Open(string url)
    {
        var result = Send("Page.navigate", new { url }, timeoutMs: 45_000);
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("errorText", out var error))
            throw new ToolException($"Could not open {url}: {error.GetString()}");
        WaitForNavigation(url, 30_000);
        ShowCursor(240, 180);
        return $"Opened {EvalString("location.href")} (title: {EvalString("document.title")})";
    }

    private void ShowCursor(double x, double y)
    {
        var xJson = JsonSerializer.Serialize(x);
        var yJson = JsonSerializer.Serialize(y);
        var colorJson = JsonSerializer.Serialize(AiCursor.Color);
        var expression = $$"""
            (() => {
              let el = document.getElementById('__scriptgpt_cursor');
              if (!el) {
                el = document.createElement('div');
                el.id = '__scriptgpt_cursor';
                el.style.position = 'fixed';
                el.style.left = '0';
                el.style.top = '0';
                el.style.width = '20px';
                el.style.height = '20px';
                el.style.pointerEvents = 'none';
                el.style.zIndex = '2147483647';
                el.style.transition = 'transform 180ms ease';
                el.innerHTML = '<svg width="20" height="20" viewBox="0 0 24 24"><path d="M4 2 L20 12 L12 14 L9 22 Z" fill="' + {{colorJson}} + '" stroke="#0b0b0d" stroke-width="1.4"/></svg>';
                document.documentElement.appendChild(el);
              }
              el.style.transform = 'translate(' + {{xJson}} + 'px,' + {{yJson}} + 'px)';
              return true;
            })()
            """;
        Evaluate(expression);
    }

    private (double X, double Y)? ElementCenter(string selector)
    {
        var selectorJson = JsonSerializer.Serialize(selector);
        var expression = $$"""
            (() => {
              const el = document.querySelector({{selectorJson}});
              if (!el) return null;
              const r = el.getBoundingClientRect();
              return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
            })()
            """;
        var value = Evaluate(expression);
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        if (!value.TryGetProperty("x", out var x) || !value.TryGetProperty("y", out var y))
            return null;
        return (x.GetDouble(), y.GetDouble());
    }

    private void WaitForNavigation(string url, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        var wantsBlank = url.Contains("about:blank", StringComparison.OrdinalIgnoreCase);
        var navigated = wantsBlank;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                var href = EvalString("location.href");
                if (!href.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                    navigated = true;
                var state = EvalString("document.readyState");
                if (navigated && state is "complete" or "interactive")
                {
                    Thread.Sleep(300);
                    return;
                }
            }
            catch (ToolException)
            {
                // The navigation may be replacing the execution context; retry.
            }
            Thread.Sleep(200);
        }
        throw new ToolException($"Timed out waiting for the page to load: {url}");
    }

    public string Snapshot(int maxChars)
    {
        var limit = Math.Clamp(maxChars, 500, 20000);
        var text = EvalString("document.body ? document.body.innerText : document.documentElement.innerText");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        var trimmed = text.Length > limit
            ? text[..limit] + $"\n... truncated ({text.Length - limit} chars omitted)"
            : text;
        return $"URL: {EvalString("location.href")}\nTitle: {EvalString("document.title")}\n\n{trimmed}";
    }

    public string Click(string selector)
    {
        if (ElementCenter(selector) is { } center)
        {
            ShowCursor(center.X, center.Y);
            Thread.Sleep(220);
        }
        var expression = $$"""
            (() => {
              const el = document.querySelector({{JsonSerializer.Serialize(selector)}});
              if (!el) return '__NOT_FOUND__';
              el.scrollIntoView({block: 'center'});
              el.click();
              return '__CLICKED__';
            })()
            """;
        var outcome = EvalString(expression);
        if (outcome == "__NOT_FOUND__")
            throw new ToolException($"No element matched selector: {selector}");
        Thread.Sleep(300);
        WaitForReady(15_000);
        return $"Clicked {selector}. Now at {EvalString("location.href")} (title: {EvalString("document.title")})";
    }

    public string TypeText(string selector, string text, bool submit)
    {
        if (ElementCenter(selector) is { } center)
        {
            ShowCursor(center.X, center.Y);
            Thread.Sleep(180);
        }
        var submitJs = submit
            ? "if (el.form) { el.form.requestSubmit(); } else { el.dispatchEvent(new KeyboardEvent('keydown', {key: 'Enter', bubbles: true})); }"
            : "";
        var expression = $$"""
            (() => {
              const el = document.querySelector({{JsonSerializer.Serialize(selector)}});
              if (!el) return '__NOT_FOUND__';
              el.focus();
              el.value = {{JsonSerializer.Serialize(text)}};
              el.dispatchEvent(new Event('input', {bubbles: true}));
              el.dispatchEvent(new Event('change', {bubbles: true}));
              {{submitJs}}
              return '__OK__';
            })()
            """;
        var outcome = EvalString(expression);
        if (outcome == "__NOT_FOUND__")
            throw new ToolException($"No element matched selector: {selector}");
        if (submit)
        {
            Thread.Sleep(300);
            WaitForReady(15_000);
        }
        return $"Typed into {selector}{(submit ? " and submitted" : "")}. Now at {EvalString("location.href")}";
    }

    public string Wait(string? selector, int timeoutMs)
    {
        var limit = Math.Clamp(timeoutMs, 100, 60_000);
        if (string.IsNullOrWhiteSpace(selector))
        {
            Thread.Sleep(limit);
            return $"Waited {limit} ms";
        }
        var deadline = Environment.TickCount64 + limit;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                if (EvalBool($"Boolean(document.querySelector({JsonSerializer.Serialize(selector)}))"))
                    return $"Selector appeared: {selector}";
            }
            catch (ToolException)
            {
                // Page may be navigating; retry.
            }
            Thread.Sleep(200);
        }
        throw new ToolException($"Selector did not appear within {limit} ms: {selector}");
    }

    public string Screenshot(string path, string workdir)
    {
        var target = path;
        if (target == "~" || target.StartsWith("~/") || target.StartsWith("~\\"))
        {
            target = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                target.TrimStart('~').TrimStart('/', '\\'));
        }
        target = Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(workdir, target));
        var parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var metrics = Send("Page.getLayoutMetrics");
        var content = metrics.TryGetProperty("cssContentSize", out var css)
            ? css
            : metrics.TryGetProperty("contentSize", out var legacy) ? legacy : default;
        var width = content.ValueKind == JsonValueKind.Object && content.TryGetProperty("width", out var w) ? w.GetDouble() : 1280;
        var height = content.ValueKind == JsonValueKind.Object && content.TryGetProperty("height", out var h) ? h.GetDouble() : 800;

        var result = Send("Page.captureScreenshot", new
        {
            format = "png",
            captureBeyondViewport = true,
            clip = new { x = 0, y = 0, width = Math.Max(1, width), height = Math.Max(1, height), scale = 1 },
        }, timeoutMs: 60_000);
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("data", out var data))
            throw new ToolException("The browser did not return screenshot data.");
        File.WriteAllBytes(target, Convert.FromBase64String(data.GetString() ?? ""));
        return $"Screenshot saved to {target}";
    }

    public string Close()
    {
        Cleanup();
        return "Browser closed.";
    }

    private void Cleanup()
    {
        try { _socket?.Dispose(); } catch { /* ignore */ }
        _socket = null;
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
            _process?.WaitForExit(3000);
        }
        catch
        {
            // ignore
        }
        _process?.Dispose();
        _process = null;
        if (_profileDir is not null)
        {
            try { Directory.Delete(_profileDir, recursive: true); } catch { /* ignore */ }
            _profileDir = null;
        }
    }
}

public static class BrowserTools
{
    public static IEnumerable<Tool> Build(BrowserSession session, string workdir)
    {
        workdir = Path.GetFullPath(workdir);
        return new[]
        {
            new Tool(
                "browser_open",
                "Open a URL in the automation browser (your installed Chrome/Edge/Chromium).",
                new Dictionary<string, string> { ["url"] = "str" },
                args => session.Open(args.RequireString("url"))),
            new Tool(
                "browser_snapshot",
                "Read the current browser page: URL, title and visible text.",
                new Dictionary<string, string> { ["max_chars"] = "int = 4000" },
                args => session.Snapshot(args.GetInt("max_chars", 4000))),
            new Tool(
                "browser_click",
                "Click an element on the current page using a CSS selector.",
                new Dictionary<string, string> { ["selector"] = "str" },
                args => session.Click(args.RequireString("selector"))),
            new Tool(
                "browser_type",
                "Type text into an input using a CSS selector, optionally pressing Enter.",
                new Dictionary<string, string>
                {
                    ["selector"] = "str",
                    ["text"] = "str",
                    ["submit"] = "bool = false",
                },
                args => session.TypeText(
                    args.RequireString("selector"),
                    args.RequireString("text"),
                    args.GetBool("submit", false))),
            new Tool(
                "browser_wait",
                "Wait for a CSS selector to appear, or wait a number of milliseconds.",
                new Dictionary<string, string>
                {
                    ["selector"] = "str | null",
                    ["timeout_ms"] = "int = 5000",
                },
                args => session.Wait(args.GetString("selector"), args.GetInt("timeout_ms", 5000))),
            new Tool(
                "browser_screenshot",
                "Save a full-page screenshot of the current browser page.",
                new Dictionary<string, string> { ["path"] = "str" },
                args => session.Screenshot(args.RequireString("path"), workdir)),
            new Tool(
                "browser_close",
                "Close the automation browser.",
                new Dictionary<string, string>(),
                _ => session.Close()),
        };
    }
}
