using System.Net;
using System.Text;
using System.Text.Json;

namespace CodeLoop;

public sealed record ChatMessage(string Role, string Content);

public interface ILlm
{
    string Chat(IReadOnlyList<ChatMessage> messages, CancellationToken cancellation = default);
}

public sealed class LlmException : Exception
{
    public LlmException(string message) : base(message) { }
    public LlmException(string message, Exception inner) : base(message, inner) { }
}

public sealed class OllamaClient : ILlm
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    public string Model { get; set; }
    public string BaseUrl { get; }
    public double Temperature { get; }
    public int? NumCtx { get; }

    public OllamaClient(
        string model,
        string baseUrl = "http://localhost:11434",
        double temperature = 0.2,
        int? numCtx = null)
    {
        Model = model;
        BaseUrl = baseUrl.TrimEnd('/');
        Temperature = temperature;
        NumCtx = numCtx;
    }

    public string Chat(IReadOnlyList<ChatMessage> messages, CancellationToken cancellation = default)
    {
        var options = new Dictionary<string, object> { ["temperature"] = Temperature };
        if (NumCtx is > 0)
            options["num_ctx"] = NumCtx.Value;

        var payload = new Dictionary<string, object?>
        {
            ["model"] = Model,
            ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
            ["stream"] = false,
            ["options"] = options,
        };

        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = Http.PostAsync($"{BaseUrl}/api/chat", content, cancellation).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new LlmException(
                $"Could not reach Ollama at {BaseUrl}: {ex.Message}. Run `codeloop setup` or start `ollama serve`.",
                ex);
        }

        using (response)
        {
            var body = response.Content.ReadAsStringAsync(cancellation).GetAwaiter().GetResult();
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new LlmException($"Model '{Model}' was not found. Pull it with: ollama pull {Model}");
            if (!response.IsSuccessStatusCode)
                throw new LlmException($"Ollama error {(int)response.StatusCode}: {Truncate(body, 500)}");

            using var doc = JsonDocument.Parse(body);
            var message = doc.RootElement.GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrEmpty(message))
                throw new LlmException("Ollama returned an empty message.");
            return message;
        }
    }

    public List<string> ListModels()
    {
        try
        {
            using var response = Http.GetAsync($"{BaseUrl}/api/tags").GetAwaiter().GetResult();
            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new LlmException($"Could not list models ({(int)response.StatusCode}): {Truncate(body, 300)}");

            using var doc = JsonDocument.Parse(body);
            var result = new List<string>();
            if (doc.RootElement.TryGetProperty("models", out var models))
            {
                foreach (var model in models.EnumerateArray())
                {
                    if (model.TryGetProperty("name", out var name) && name.GetString() is { } value)
                        result.Add(value);
                }
            }
            return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (LlmException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new LlmException($"Could not reach Ollama at {BaseUrl}: {ex.Message}", ex);
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
