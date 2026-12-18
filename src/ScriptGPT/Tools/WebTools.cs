using System.Net;
using System.Text.RegularExpressions;

namespace ScriptGPT;

public static class WebTools
{
    private const string UserAgent =
        "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    public static IEnumerable<Tool> Build()
    {
        string Search(ToolArgs args)
        {
            var query = args.RequireString("query");
            var limit = Math.Clamp(args.GetInt("max_results", 5), 1, 10);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["q"] = query });
            using var response = Http.PostAsync("https://html.duckduckgo.com/html/", content).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            var html = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            var titles = Regex.Matches(
                html,
                """<a\b[^>]*class="[^"]*result__a[^"]*"[^>]*>(.*?)</a>""",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            var snippets = Regex.Matches(
                html,
                """<a\b[^>]*class="[^"]*result__snippet[^"]*"[^>]*>(.*?)</a>""",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);

            var results = new List<string>();
            foreach (Match match in titles)
            {
                var tag = match.Value[..(match.Value.IndexOf('>') + 1)];
                var href = Regex.Match(tag, """href="([^"]+)""", RegexOptions.IgnoreCase);
                var url = href.Success ? CleanDuckDuckGoUrl(WebUtility.HtmlDecode(href.Groups[1].Value)) : "";
                var title = StripTags(match.Groups[1].Value);
                var snippet = results.Count < snippets.Count ? StripTags(snippets[results.Count].Groups[1].Value) : "";
                results.Add($"{results.Count + 1}. {title}{Environment.NewLine}   {url}{Environment.NewLine}   {snippet}");
                if (results.Count >= limit)
                    break;
            }

            return results.Count == 0
                ? $"No search results could be parsed for: {query}"
                : string.Join(Environment.NewLine + Environment.NewLine, results);
        }

        string Fetch(ToolArgs args)
        {
            var url = args.RequireString("url");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ToolException("url must start with http:// or https://");

            var maxChars = Math.Clamp(args.GetInt("max_chars", 6000), 500, 20000);
            using var response = Http.GetAsync(uri).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            var finalUrl = response.RequestMessage?.RequestUri ?? uri;

            string header;
            string text;
            if (contentType.Contains("html", StringComparison.OrdinalIgnoreCase) ||
                body.TrimStart().StartsWith('<'))
            {
                var titleMatch = Regex.Match(
                    body,
                    @"<title[^>]*>(.*?)</title>",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase);
                var title = titleMatch.Success ? StripTags(titleMatch.Groups[1].Value) : "";
                text = HtmlToText(body);
                header = $"URL: {finalUrl}{Environment.NewLine}Title: {title}{Environment.NewLine}{Environment.NewLine}";
            }
            else
            {
                header = $"URL: {finalUrl}{Environment.NewLine}{Environment.NewLine}";
                text = body;
            }

            var trimmed = text.Length > maxChars
                ? text[..maxChars] + $"{Environment.NewLine}... truncated ({text.Length - maxChars} chars omitted)"
                : text;
            return header + trimmed;
        }

        return new[]
        {
            new Tool(
                "web_search",
                "Search the web with DuckDuckGo and return titles, URLs and snippets.",
                new Dictionary<string, string> { ["query"] = "str", ["max_results"] = "int = 5" },
                Search),
            new Tool(
                "web_fetch",
                "Download a web page or URL and return its readable text.",
                new Dictionary<string, string> { ["url"] = "str", ["max_chars"] = "int = 6000" },
                Fetch),
        };
    }

    private static string HtmlToText(string html)
    {
        html = Regex.Replace(
            html,
            @"<(script|style|noscript|svg)\b[^>]*>.*?</\1>",
            " ",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(
            html,
            @"</(p|div|li|tr|h[1-6]|section|article|header|footer)>",
            "\n",
            RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<[^>]+>", " ");
        html = WebUtility.HtmlDecode(html);
        var lines = html
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(line => Regex.Replace(line, @"[ \t]+", " ").Trim())
            .Where(line => line.Length > 0);
        return string.Join(Environment.NewLine, lines);
    }

    private static string StripTags(string html)
    {
        var text = Regex.Replace(html, @"<[^>]+>", " ");
        return Regex.Replace(WebUtility.HtmlDecode(text), @"\s+", " ").Trim();
    }

    private static string CleanDuckDuckGoUrl(string url)
    {
        if (url.StartsWith("//"))
            url = "https:" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;
        if (uri.Host.Contains("duckduckgo.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith("/l/", StringComparison.Ordinal))
        {
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length == 2 && parts[0] == "uddg")
                    return Uri.UnescapeDataString(parts[1]);
            }
        }
        return url;
    }
}
