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
- If a file does not exist, do not read it again: create it with write_file, or ask for the correct path after listing the directory.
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
  (for example "I created the file" or "the command ran" when no matching tool succeeded)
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
    private readonly PermissionPolicy? _policy;
    private readonly AuditLog? _audit;
    private readonly string? _projectInstructions;

    public Agent(
        ILlm llm,
        ToolRegistry tools,
        IAgentUi ui,
        int maxSteps = 40,
        int maxReviewRounds = 3,
        bool autoApprove = false,
        int maxObservationChars = 8000,
        PermissionPolicy? policy = null,
        AuditLog? audit = null,
        string? projectInstructions = null)
    {
        _llm = llm;
        _tools = tools;
        _ui = ui;
        _maxSteps = maxSteps;
        _maxReviewRounds = maxReviewRounds;
        _autoApprove = autoApprove;
        _maxObservationChars = maxObservationChars;
        _policy = policy;
        _audit = audit;
        _projectInstructions = projectInstructions;
    }

    public string Run(string task)
    {
        var systemPrompt = SystemPromptTemplate.Replace("{tool_docs}", _tools.Docs());
        if (!string.IsNullOrWhiteSpace(_projectInstructions))
        {
            var instructions = _projectInstructions.Length <= 6000
                ? _projectInstructions
                : _projectInstructions[..6000] + "\n...";
            systemPrompt +=
                "\n\nProject instructions (from the working directory; follow them):\n" +
                instructions;
        }
        var messages = new List<ChatMessage>
        {
            new("system", systemPrompt),
            new("user", task),
        };
        var invalidReplies = 0;
        var toolCalls = 0;
        var evidenceNudges = 0;
        var recentCalls = new List<string>();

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
            if (!string.IsNullOrWhiteSpace(action.Thought))
                _ui.Thought(action.Thought);
            if (action.Final is not null)
            {
                var claimsWork = System.Text.RegularExpressions.Regex.IsMatch(
                    action.Final,
                    @"(?i)\b(created|wrote|written|updated|fixed|ran|executed|installed|sent|copied|moved|renamed|deleted|removed|saved|downloaded|uploaded|patched|built|tested|committed|pushed)\b");
                if (toolCalls == 0 && evidenceNudges == 0 && claimsWork)
                {
                    evidenceNudges++;
                    _ui.Warn("The model claimed work was done without using any tool; asking it to do the work first.");
                    messages.Add(new ChatMessage(
                        "user",
                        "Your final answer claims that work was done, but you have not used any tool in this task. Actually do the work with the appropriate tool(s), verify the result, and then give the final answer."));
                    continue;
                }
                return Review(task, messages, action.Final);
            }

            if (action.Tool is null)
            {
                messages.Add(new ChatMessage("user", "That JSON had neither a tool nor a final answer. Try again."));
                continue;
            }

            var tool = _tools.Get(action.Tool);
            _ui.ToolCall(action.Tool, action.Args);

            string observation;
            var decision = "Unknown";
            string? reason = null;
            if (tool is null)
            {
                observation = $"ERROR: unknown tool '{action.Tool}'. Available: {string.Join(", ", _tools.Names())}";
            }
            else
            {
                var signature = action.Tool + "\u0000" + action.Args.GetRawText();
                if (recentCalls.Count(item => item == signature) >= 2)
                {
                    decision = "Blocked";
                    reason = "repeated identical call";
                    observation =
                        "ERROR: you already called this exact tool with the same arguments twice. " +
                        "Do not repeat it. Change the approach: if a file is missing, create it with write_file; " +
                        "if a command failed, read the error and fix the cause.";
                }
                else
                {
                    recentCalls.Add(signature);
                    if (recentCalls.Count > 30)
                        recentCalls.RemoveAt(0);

                    var permission = _policy?.Evaluate(tool, action.Args) ??
                        (tool.Dangerous
                            ? PermissionResult.Confirm("dangerous tool")
                            : PermissionResult.Allow());
                    decision = permission.Decision.ToString();
                    reason = permission.Reason;

                    if (permission.Decision == PermissionDecision.Deny)
                    {
                        observation = $"DENIED by policy: {permission.Reason}";
                    }
                    else if (permission.Decision == PermissionDecision.Confirm && !_autoApprove)
                    {
                        if (_ui.Confirm($"Run {action.Tool}? ({permission.Reason})"))
                        {
                            decision = "Confirmed";
                            observation = Execute(action.Tool, action.Args);
                        }
                        else
                        {
                            decision = "Declined";
                            observation = "The user declined to run this tool. Do not retry it.";
                        }
                    }
                    else
                    {
                        if (permission.Decision == PermissionDecision.Confirm)
                            decision = "AutoApproved";
                        observation = Execute(action.Tool, action.Args);
                    }
                }
            }

            _audit?.Record(action.Tool, action.Args, observation, decision, reason);
            _ui.Observation(observation);
            toolCalls++;
            var trimmed = observation.Length <= _maxObservationChars
                ? observation
                : observation[.._maxObservationChars];
            messages.Add(new ChatMessage("user", $"OBSERVATION from {action.Tool}:\n{trimmed}"));
            if (observation.StartsWith("ERROR", StringComparison.Ordinal))
            {
                messages.Add(new ChatMessage(
                    "user",
                    "That tool failed. Diagnose the error and try a corrected approach before finishing."));
            }
            else if (observation.StartsWith("DENIED", StringComparison.Ordinal))
            {
                messages.Add(new ChatMessage(
                    "user",
                    "That action was blocked. Choose a safe alternative or explain the limitation in your final answer."));
            }
        }

        return $"I stopped after {_maxSteps} steps without finishing. The task may need to be split into smaller pieces.";
    }

    private string Execute(string name, System.Text.Json.JsonElement args)
    {
        try
        {
            return _tools.Run(name, args);
        }
        catch (ToolException ex)
        {
            return $"ERROR: {ex.Message}";
        }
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
