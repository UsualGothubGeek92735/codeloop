using System.Text.Json;

namespace CodeLoop;

public sealed class Agent
{
    private const string SystemPromptTemplate = """
You are CodeLoop, an autonomous AI agent that can write code, operate the user's computer, manage remote machines over SSH, search the web, drive a web browser, and talk to hardware.

You work step by step. On each step reply with exactly ONE JSON object and nothing else - no prose, no markdown fences.

To use a tool:
{"thought": "brief reason", "tool": "tool_name", "args": {"arg": "value"}}

When the task is completely done:
{"thought": "brief reason", "final": "message to the user"}

Available tools:
{tool_docs}

Rules:
- Prefer tools over guessing. Inspect files before editing them.
- Use run_shell for commands on this computer.
- Use ssh_exec for remote commands and ssh_send_file / ssh_download_file to move files between computers.
- Keep commands non-interactive (no editors, pagers, or prompts).
- Never run destructive commands (rm -rf, format, shutdown, ...) unless the user explicitly asked for them.
- If a tool fails, read the error and try a corrected approach.
- Do not claim something happened unless a tool observation confirms it.
- The final message must be concise and state what you did, what you verified, and anything the user needs to know.
""";

    private const string ReviewPromptTemplate = """
You are CodeLoop's strict self-review pass. The draft below is about to be sent to the user. Your job is to find real mistakes before that happens.

Original task:
{task}

Draft answer:
{draft}

Check for:
- claims that are not backed by tool observations in this conversation
- unfinished work or steps that were skipped
- code that would not run, wrong file paths, wrong commands
- contradictions with earlier observations
- unsafe or irreversible actions done without need
- missing verification (tests, re-reading the file, checking output)

Reply with ONLY one JSON object:
{"issues": ["concrete problem", ...], "revised_draft": "the improved final answer"}

If there are no real issues, reply exactly:
{"issues": []}
""";

    private readonly ILlm _llm;
    private readonly ToolRegistry _tools;
    private readonly IAgentUi _ui;
    private readonly int _maxSteps;
    private readonly int _maxReviewRounds;
    private readonly bool _autoApprove;
    private readonly int _maxObservationChars;

    public Agent(
        ILlm llm,
        ToolRegistry tools,
        IAgentUi ui,
        int maxSteps = 40,
        int maxReviewRounds = 3,
        bool autoApprove = false,
        int maxObservationChars = 8000)
    {
        _llm = llm;
        _tools = tools;
        _ui = ui;
        _maxSteps = maxSteps;
        _maxReviewRounds = maxReviewRounds;
        _autoApprove = autoApprove;
        _maxObservationChars = maxObservationChars;
    }

    public string Run(string task)
    {
        var messages = new List<ChatMessage>
        {
            new("system", SystemPromptTemplate.Replace("{tool_docs}", _tools.Docs())),
            new("user", task),
        };
        var invalidReplies = 0;

        for (var step = 1; step <= _maxSteps; step++)
        {
            var raw = _ui.Status($"Thinking (step {step}/{_maxSteps})...", () => _llm.Chat(messages));
            messages.Add(new ChatMessage("assistant", raw));

            var action = Protocol.ParseAction(raw);
            if (action is null)
            {
                invalidReplies++;
                _ui.Warn("Model reply was not a valid action; asking it to retry.");
                if (invalidReplies >= 3)
                    return "The model kept returning malformed actions, so I stopped. Try a more capable model or rephrase the task.";
                messages.Add(new ChatMessage(
                    "user",
                    "Your reply was invalid. Reply with ONE JSON object using either {\"tool\": \"...\", \"args\": {...}} or {\"final\": \"...\"}."));
                continue;
            }

            invalidReplies = 0;
            if (action.Final is not null)
                return Review(task, messages, action.Final);

            if (action.Tool is null)
            {
                messages.Add(new ChatMessage("user", "That JSON had neither a tool nor a final answer. Try again."));
                continue;
            }

            var tool = _tools.Get(action.Tool);
            _ui.ToolCall(action.Tool, action.Args);

            string observation;
            if (tool is null)
            {
                observation = $"ERROR: unknown tool '{action.Tool}'. Available: {string.Join(", ", _tools.Names())}";
            }
            else if (tool.Dangerous && !_autoApprove && !_ui.Confirm($"Run {action.Tool}?"))
            {
                observation = "The user declined to run this tool. Do not retry it.";
            }
            else
            {
                try
                {
                    observation = _tools.Run(action.Tool, action.Args);
                }
                catch (ToolException ex)
                {
                    observation = $"ERROR: {ex.Message}";
                }
            }

            _ui.Observation(observation);
            var trimmed = observation.Length <= _maxObservationChars
                ? observation
                : observation[.._maxObservationChars];
            messages.Add(new ChatMessage("user", $"OBSERVATION from {action.Tool}:\n{trimmed}"));
        }

        return $"I stopped after {_maxSteps} steps without finishing. The task may need to be split into smaller pieces.";
    }

    private string Review(string task, List<ChatMessage> messages, string draft)
    {
        for (var round = 1; round <= _maxReviewRounds; round++)
        {
            var prompt = ReviewPromptTemplate.Replace("{task}", task).Replace("{draft}", draft);
            var reviewMessages = new List<ChatMessage>(messages) { new("user", prompt) };
            var raw = _ui.Status($"Self-review pass {round}...", () => _llm.Chat(reviewMessages));

            var data = Protocol.ExtractJson(raw);
            if (data is not { ValueKind: JsonValueKind.Object })
            {
                _ui.Warn("Self-review returned malformed output; keeping the draft.");
                return draft;
            }
            var review = data.Value;

            var issues = new List<string>();
            if (review.TryGetProperty("issues", out var issuesElement))
            {
                if (issuesElement.ValueKind == JsonValueKind.Array)
                {
                    issues.AddRange(issuesElement.EnumerateArray()
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()?.Trim() ?? "")
                        .Where(item => item.Length > 0));
                }
                else if (issuesElement.ValueKind == JsonValueKind.String &&
                         !string.IsNullOrWhiteSpace(issuesElement.GetString()))
                {
                    issues.Add(issuesElement.GetString()!);
                }
            }

            if (issues.Count == 0)
            {
                _ui.ReviewClean(round);
                return draft;
            }

            _ui.ReviewIssues(round, issues);
            var revised = review.TryGetProperty("revised_draft", out var revisedElement) &&
                          revisedElement.ValueKind == JsonValueKind.String
                ? revisedElement.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(revised))
            {
                draft = revised.Trim();
                continue;
            }

            var fixPrompt =
                "The reviewer found these issues with your draft answer:\n" +
                string.Join("\n", issues.Select(issue => $"- {issue}")) +
                "\nRewrite the final answer fixing every issue. Reply with the corrected final answer only.";
            var fixMessages = new List<ChatMessage>(messages)
            {
                new("user", prompt),
                new("assistant", raw),
                new("user", fixPrompt),
            };
            draft = _ui.Status("Fixing self-review findings...", () => _llm.Chat(fixMessages)).Trim();
        }

        _ui.ReviewCapped(_maxReviewRounds);
        return draft;
    }
}
