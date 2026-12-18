namespace ScriptGPT;

/// <summary>
/// Desktop interaction tools: move the real pointer, click, type and send keys.
/// Uses xdotool, so it works on X11 (including XWayland windows). Native Wayland
/// windows do not accept synthetic input without a compositor-specific tool.
/// </summary>
public static class ScreenTools
{
    public static IEnumerable<Tool> Build() => new[]
    {
        new Tool(
            "screen_info",
            "Show the screen size and the current mouse pointer position (X11).",
            new Dictionary<string, string>(),
            _ =>
            {
                var xdotool = XdotoolExecutable();
                var geometry = Exec.Capture(xdotool, new[] { "getdisplaygeometry" }, timeoutMs: 10_000);
                var pointer = Exec.Capture(xdotool, new[] { "getmouselocation", "--shell" }, timeoutMs: 10_000);
                return $"screen: {geometry.Stdout.Trim()}{Environment.NewLine}pointer: {pointer.Stdout.Trim()}";
            }),
        new Tool(
            "screen_move",
            "Move the AI cursor / mouse pointer to screen coordinates.",
            new Dictionary<string, string> { ["x"] = "int", ["y"] = "int" },
            args => Xdotool("mousemove", args.GetInt("x", 0).ToString(), args.GetInt("y", 0).ToString())),
        new Tool(
            "screen_click",
            "Move the AI cursor to screen coordinates and click (1 left, 2 middle, 3 right).",
            new Dictionary<string, string> { ["x"] = "int", ["y"] = "int", ["button"] = "int = 1" },
            args =>
            {
                var x = args.GetInt("x", 0);
                var y = args.GetInt("y", 0);
                var button = Math.Clamp(args.GetInt("button", 1), 1, 3);
                var result = Xdotool("mousemove", x.ToString(), y.ToString(), "click", button.ToString());
                return $"AI cursor at ({x}, {y}), clicked button {button}. {result}";
            },
            Dangerous: true),
        new Tool(
            "screen_type",
            "Type text into the focused window using the AI cursor.",
            new Dictionary<string, string> { ["text"] = "str" },
            args => Xdotool("type", "--delay", "20", args.RequireString("text")),
            Dangerous: true),
        new Tool(
            "screen_key",
            "Press a key or combination in the focused window, e.g. ctrl+l or Return.",
            new Dictionary<string, string> { ["key"] = "str" },
            args => Xdotool("key", args.RequireString("key")),
            Dangerous: true),
    };

    private static string Xdotool(params string[] arguments)
    {
        var xdotool = XdotoolExecutable();
        var result = Exec.Capture(xdotool, arguments, timeoutMs: 15_000);
        return result.Code == 0
            ? "ok"
            : $"ERROR: {result.Stderr.Trim()}";
    }

    private static string XdotoolExecutable()
    {
        var xdotool = Exec.FindOnPath("xdotool")
            ?? throw new ToolException("xdotool is not installed, so desktop control is unavailable.");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            throw new ToolException(
                "No X display is available. Wayland blocks global input injection, so this only works for X11/XWayland windows.");
        return xdotool;
    }
}
