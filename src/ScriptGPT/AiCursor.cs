namespace ScriptGPT;

/// <summary>
/// Identity of the AI's on-screen cursor. The colour is chosen once per session
/// and shared by the app's activity feed and the automation browser.
/// </summary>
public static class AiCursor
{
    private static readonly string[] Palette =
    {
        "#67dcb8", "#ffc269", "#a5b4fc", "#ff786e", "#64d2ff", "#f472b6",
    };

    public static string Color { get; } = Palette[Random.Shared.Next(Palette.Length)];

    public static string Markup(string text) =>
        $"<span foreground=\"{Color}\">➤</span> {text}";
}
