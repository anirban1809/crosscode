using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>
/// Answers the permission questions that Claude Code asks while it works.
///
/// Claude Code prints each question as a line of JSON, and waits until it reads the
/// answer from its input. That input must stay open until the agent is done.
/// </summary>
/// <param name="canApprovePlans">
/// False when Crosscode wants the plan as the answer, and starts the work itself.
/// </param>
internal sealed class ClaudePermissions(LiveInput input, bool canApprovePlans, PermissionHandler askUser)
{
    internal const string PlanTool = "ExitPlanMode";

    /// <summary>Claude Code answers right away. Older versions may not answer at all.</summary>
    private static readonly TimeSpan TimeToWaitForUsage = TimeSpan.FromSeconds(3);

    private static readonly JsonSerializerOptions ReadableOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Lock changeLock = new();
    private readonly Dictionary<string, CancellationTokenSource> openQuestions = [];
    private bool hasAskedForUsage;

    internal static List<string> Arguments(bool canAsk)
    {
        if (canAsk)
        {
            // "stdio" means: ask in the output, and read the answer from the input.
            return ["--permission-prompts", "host", "--permission-prompt-tool", "stdio"];
        }
        // Nobody is there to answer, so refuse instead of waiting forever.
        return ["--permission-prompts", "none"];
    }

    /// <summary>Looks at one line of output. Ignores lines that have nothing to do with permissions.</summary>
    public void Read(string line)
    {
        if (Json.ReadObject(line) is not { } message)
        {
            return;
        }
        string id = message.Text("request_id") ?? "";
        switch (message.Text("type"))
        {
            case "control_request":
                Answer(message.Object("request"), id);
                break;
            case "control_cancel_request":
                TakeQuestion(id)?.Cancel();
                break;
            case "result":
                AskForUsage();
                break;
            case "control_response":
                if (message.Object("response").Text("request_id") == ContextUsage.ClaudeRequestId)
                {
                    input.Close();
                }
                break;
        }
    }

    /// <summary>Null when the question was answered already, or never asked.</summary>
    private CancellationTokenSource? TakeQuestion(string id)
    {
        lock (changeLock)
        {
            openQuestions.Remove(id, out CancellationTokenSource? question);
            return question;
        }
    }

    /// <summary>
    /// The agent is done, and ends when its input closes. First ask how full its context is now.
    /// </summary>
    private void AskForUsage()
    {
        lock (changeLock)
        {
            if (hasAskedForUsage)
            {
                return;
            }
            hasAskedForUsage = true;
        }
        SendLine(ContextUsage.ClaudeRequest);
        _ = CloseLater();
    }

    private async Task CloseLater()
    {
        await Task.Delay(TimeToWaitForUsage);
        input.Close();
    }

    private void Answer(JsonObject? request, string id)
    {
        if (request.Text("subtype") != "can_use_tool")
        {
            // Without an answer, Claude Code would wait forever.
            Send(new JsonObject
            {
                ["subtype"] = "error",
                ["request_id"] = id,
                ["error"] = "Crosscode does not support this request."
            });
            return;
        }
        PermissionRequest question = MakeRequest(request!, id);
        bool isPlan = question.Kind == PermissionRequestKind.Plan;
        if (isPlan && !canApprovePlans)
        {
            SendDecision(MakeDecision("deny", "Do not start yet. Give the plan as your answer."), id);
            return;
        }

        JsonObject allowDecision = MakeAllowDecision(request!, isPlan);
        JsonObject denyDecision = MakeDenyDecision(isPlan);
        var takenBack = new CancellationTokenSource();
        lock (changeLock)
        {
            openQuestions[id] = takenBack;
        }
        // Not awaited: the agent can go on with other things while the user thinks.
        _ = Task.Run(async () =>
        {
            PermissionAnswer answer = await Ask(question, takenBack.Token);
            if (takenBack.IsCancellationRequested)
            {
                // Claude Code took the question back.
                return;
            }
            SendDecision(answer == PermissionAnswer.Allow ? allowDecision : denyDecision, id);
            TakeQuestion(id);
        });
    }

    private async Task<PermissionAnswer> Ask(PermissionRequest question, CancellationToken cancellationToken)
    {
        try
        {
            return await askUser(question, cancellationToken);
        }
        catch (Exception)
        {
            // Without an answer, Claude Code would wait forever. Only a real yes may count as one.
            return PermissionAnswer.Deny;
        }
    }

    private void SendDecision(JsonObject decision, string id)
    {
        Send(new JsonObject { ["subtype"] = "success", ["request_id"] = id, ["response"] = decision });
    }

    private void Send(JsonObject response)
    {
        SendLine(new JsonObject { ["type"] = "control_response", ["response"] = response });
    }

    private void SendLine(JsonObject message) => input.Send(message.ToLine() + "\n");

    internal static JsonObject MakeAllowDecision(JsonObject request, bool isPlan)
    {
        var decision = new JsonObject
        {
            ["behavior"] = "allow",
            // A part of a JSON message can't be in two messages at once, so this needs a copy.
            ["updatedInput"] = request["input"]?.DeepClone() ?? new JsonObject()
        };
        if (isPlan)
        {
            // The user has agreed to the whole plan, so do not ask again for each edit.
            decision["updatedPermissions"] = new JsonArray(new JsonObject
            {
                ["type"] = "setMode",
                ["mode"] = PermissionMode.AcceptEdits.RawValue(),
                ["destination"] = "session"
            });
        }
        return decision;
    }

    internal static JsonObject MakeDenyDecision(bool isPlan)
    {
        string message = "The user did not allow this. Do not try to do the same thing in another way.";
        if (isPlan)
        {
            message = "The user does not want to start yet. Stop here and wait for their next message.";
        }
        return MakeDecision("deny", message);
    }

    private static JsonObject MakeDecision(string behavior, string message)
    {
        return new JsonObject { ["behavior"] = behavior, ["message"] = message };
    }

    /// <summary>
    /// Turns a question from Claude Code into one for the user.
    /// The details are never cut short, because the user decides based on them.
    /// </summary>
    internal static PermissionRequest MakeRequest(JsonObject request, string id)
    {
        string tool = request.Text("tool_name") ?? "a tool";
        JsonObject? input = request.Object("input");
        string filePath = input.Text("file_path") ?? input.Text("notebook_path") ?? "";
        string fileName = PathTools.LastPart(filePath);
        string description = input.Text("description") ?? "";

        switch (tool)
        {
            case PlanTool:
                return new PermissionRequest(
                    id, PermissionRequestKind.Plan, "Start with this plan?", "It can then edit files without asking.");
            // Claude Code has the second one on Windows, for when there is no Bash.
            case "Bash" or "PowerShell":
                return new PermissionRequest(
                    id, PermissionRequestKind.Command, "Run this command?", description, input.Text("command") ?? "");
            case "Edit":
                List<string> oldLines = MarkLines(input.Text("old_string"), "-");
                List<string> newLines = MarkLines(input.Text("new_string"), "+");
                return new PermissionRequest(
                    id, PermissionRequestKind.Edit, $"Edit {fileName}?", filePath,
                    string.Join("\n", [.. oldLines, .. newLines]));
            case "Write":
                return new PermissionRequest(
                    id, PermissionRequestKind.Edit, $"Write {fileName}?", filePath, input.Text("content") ?? "");
            case "Read":
                return new PermissionRequest(id, PermissionRequestKind.Other, $"Read {fileName}?", filePath);
            case "WebFetch":
                return new PermissionRequest(
                    id, PermissionRequestKind.Other, "Open this page?", Details: input.Text("url") ?? "");
            default:
                return new PermissionRequest(
                    id, PermissionRequestKind.Other, $"Use {tool}?", description, PlainTextOf(input));
        }
    }

    /// <summary>Puts a mark such as "+" in front of each line. Empty when there is no text.</summary>
    internal static List<string> MarkLines(string? text, string mark)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }
        return text.Lines().Select(line => $"{mark} {line}").ToList();
    }

    /// <summary>All values of a tool in a form that people can read, sorted by name.</summary>
    internal static string PlainTextOf(JsonObject? input)
    {
        if (input is null || input.Count == 0)
        {
            return "";
        }
        return SortNames(input)!.ToJsonString(ReadableOptions);
    }

    private static JsonNode? SortNames(JsonNode? node)
    {
        if (node is JsonObject values)
        {
            var sortedValues = new JsonObject();
            foreach ((string name, JsonNode? value) in values.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                sortedValues[name] = SortNames(value);
            }
            return sortedValues;
        }
        if (node is JsonArray list)
        {
            var sortedList = new JsonArray();
            foreach (JsonNode? item in list)
            {
                sortedList.Add(SortNames(item));
            }
            return sortedList;
        }
        return node?.DeepClone();
    }
}
