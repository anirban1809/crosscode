namespace Crosscode;

/// <summary>The sample sessions, with what was said in them.</summary>
public static partial class SampleData
{
    // MARK: A session that makes a whole change at once

    private static ChatSession RetriesSession(Project project, SessionGroup group)
    {
        ChatSession session =
            MakeSession("Retry failed carrier calls", project, HarnessKind.ClaudeCode, minutesAgo: 4, group);
        return session with
        {
            Agent = new AgentChoice(HarnessKind.ClaudeCode, "opus"),
            Workspace = new Workspace(CopyFolder, "crosscode/retry-failed-carrier-calls-4f2a91"),
            ContextUsage = SampleContextUsage,
            HasChanges = true,
            Items =
            [
                new ChatItem(new ChatItemContent.User(
                    "Looking up a parcel fails whenever the carrier has a bad minute. Can you make it try again?")),
                new ChatItem(new ChatItemContent.Agent("I'll look at how the client handles errors today.")),
                new ChatItem(new ChatItemContent.Tools(
                [
                    new ToolUse("1", ToolUseKind.Read, "Read client.go", Status: ToolUseStatus.Done),
                    new ToolUse(
                        "2", ToolUseKind.Search, "Searched for StatusError", "carrier/client.go", ToolUseStatus.Done),
                    new ToolUse("3", ToolUseKind.Edit, "Changed Track in client.go: wait := firstWait", Status: ToolUseStatus.Done)
                ])),
                new ChatItem(new ChatItemContent.Agent("""
                    `Track` now tries up to three times when the carrier is down.

                    - It only retries codes of 500 and above. A 404 means the parcel doesn't exist, so asking again can't help.
                    - The wait doubles each time, starting at 200 ms.
                    - If the caller cancels, it stops at once.

                    Do you want the number of attempts to be a setting?
                    """)),
                new ChatItem(ListChanges(RetriesDiff)),
                new ChatItem(new ChatItemContent.Check(new CheckResult(
                    "go test ./...", Passed: true, "ok  \tparcel-api/carrier\t0.31s", Seconds: 2)))
            ]
        };
    }

    private static ChatItemContent.Changes ListChanges(string diff)
    {
        return new ChatItemContent.Changes(
            DiffParser.Parse(diff).Select(file => new ChangedFile(file)).ToValueList());
    }

    private static ContextUsage SampleContextUsage => new(UsedTokens: 174_800, MaxTokens: 400_000)
    {
        Parts =
        [
            new ContextUsagePart("messages", "Messages", 109_500, ContextUsagePartKind.Used),
            new ContextUsagePart("mcp_tools", "MCP tools", 22_700, ContextUsagePartKind.Used),
            new ContextUsagePart("system_tools", "System tools", 16_500, ContextUsagePartKind.Used),
            new ContextUsagePart("system_prompt", "System prompt", 11_800, ContextUsagePartKind.Used),
            new ContextUsagePart("skills", "Skills", 8_500, ContextUsagePartKind.Used),
            new ContextUsagePart("mcp_instructions", "MCP server instructions", 5_800, ContextUsagePartKind.Used),
            new ContextUsagePart("autocompact_buffer", "Autocompact buffer", 33_000, ContextUsagePartKind.Buffer),
            new ContextUsagePart(
                "mcp_tools_deferred", "MCP tools (deferred)", 136_100, ContextUsagePartKind.Deferred),
            new ContextUsagePart(
                "system_tools_deferred", "System tools (deferred)", 23_100, ContextUsagePartKind.Deferred)
        ],
        CompactsAtTokens = 367_000
    };

    private const string RetriesDiff = """
        diff --git a/carrier/client.go b/carrier/client.go
        --- a/carrier/client.go
        +++ b/carrier/client.go
        @@ -8,2 +8,7 @@
         )
         
        +const (
        +	maxAttempts = 3
        +	firstWait   = 200 * time.Millisecond
        +)
        +
        @@ -30,3 +35,17 @@
         func (c *Client) Track(ctx context.Context, id string) (*Parcel, error) {
        -	return c.trackOnce(ctx, id)
        +	wait := firstWait
        +	for attempt := 1; ; attempt++ {
        +		parcel, err := c.trackOnce(ctx, id)
        +		if err == nil || !isRetryable(err) || attempt == maxAttempts {
        +			return parcel, err
        +		}
        +		select {
        +		case <-ctx.Done():
        +			return nil, ctx.Err()
        +		case <-time.After(wait):
        +			wait = wait * 2
        +		}
        +	}
         }
        """;

    // MARK: A session with a long task

    /// <summary>The agent is halfway, and its checklist has moved up in the chat.</summary>
    private static void ShowChecklist(AppModel model, Guid sessionId)
    {
        var checklist = new Checklist(
        [
            new ChecklistItem("Find every place that calls a carrier", ChecklistItemStatus.Done),
            new ChecklistItem("Retry in the carrier client", ChecklistItemStatus.Done),
            new ChecklistItem("Add a setting for the number of attempts", ChecklistItemStatus.InProgress),
            new ChecklistItem("Test slow, broken and canceled calls"),
            new ChecklistItem("Describe the setting in the README")
        ]);
        ReplaceItems(model, sessionId,
        [
            new ChatItem(new ChatItemContent.User(
                "Retry failed carrier calls everywhere, make the number of attempts a setting, and document it.")),
            new ChatItem(new ChatItemContent.Agent(
                "This touches several packages, so I'll work through a checklist.")),
            new ChatItem(new ChatItemContent.Checklist(checklist)),
            new ChatItem(new ChatItemContent.Tools(
            [
                new ToolUse("1", ToolUseKind.Search, "Searched for carrier.Client", Status: ToolUseStatus.Done),
                new ToolUse("2", ToolUseKind.Edit, "Changed Track in client.go: wait := firstWait", Status: ToolUseStatus.Done)
            ])),
            new ChatItem(new ChatItemContent.Agent(
                "The client now tries again when a carrier is down. Next is the setting.")),
            new ChatItem(new ChatItemContent.Tools([new ToolUse("3", ToolUseKind.Read, "Read config.go")]))
        ]);
        model.Page = new AppPage.Session(sessionId);
        model.Activity[sessionId] = "Read config.go";
    }

    // MARK: A session with several short questions

    /// <summary>Has most kinds of entries close together, to see whether they fit with each other.</summary>
    private static void ShowShortTurns(AppModel model, Guid sessionId)
    {
        const string answer = """
            Here's the content of `errors.go`:

            ```go
            // StatusError says which code the carrier answered with.
            type StatusError struct {
                Code int
            }
            ```
            """;
        ReplaceItems(model, sessionId,
        [
            new ChatItem(new ChatItemContent.User("Add a type for carrier errors")),
            new ChatItem(new ChatItemContent.Tools(
            [
                new ToolUse("1", ToolUseKind.Edit, "Edited errors.go", Status: ToolUseStatus.Failed),
                new ToolUse("2", ToolUseKind.Edit, "Edited errors.go", Status: ToolUseStatus.Done)
            ])),
            new ChatItem(new ChatItemContent.Agent("Done. The type is in `carrier/errors.go`.")),
            new ChatItem(new ChatItemContent.Changes([new ChangedFile("carrier/errors.go", 4, 0)])),
            new ChatItem(new ChatItemContent.Quote(new QuotedText("The type is in carrier/errors.go."))),
            new ChatItem(new ChatItemContent.User("Show me what you added")),
            new ChatItem(new ChatItemContent.Tools(
                [new ToolUse("3", ToolUseKind.Read, "Read errors.go", Status: ToolUseStatus.Done)])),
            new ChatItem(new ChatItemContent.Agent(answer))
        ]);
        model.Page = new AppPage.Session(sessionId);
    }

    // MARK: A session that works step by step

    private static ChatSession WebhookSession(Project project, SessionGroup group)
    {
        ChatSession session =
            MakeSession("Tell shops about deliveries", project, HarnessKind.ClaudeCode, minutesAgo: 26, group);
        var agent = new AgentChoice(HarnessKind.ClaudeCode, "opus");
        CodingTask plan = WebhookPlan(agent);
        return session with
        {
            Agent = agent,
            Mode = SessionMode.Steps,
            Workspace = new Workspace(CopyFolder, "crosscode/tell-shops-when-a-8c03de"),
            HasChanges = true,
            Plans = [plan],
            Items =
            [
                new ChatItem(new ChatItemContent.User(
                    "Shops want to know as soon as a parcel is delivered. Send them a message when that happens.")),
                new ChatItem(new ChatItemContent.Plan(plan.Id)),
                new ChatItem(new ChatItemContent.Notice("Step 1 accepted and committed.")),
                new ChatItem(new ChatItemContent.Agent(
                    "**Step 2: Send a signed message.** Shops now get the parcel's status as signed JSON. "
                    + "Nothing calls it yet. Step 3 connects it to deliveries.")),
                new ChatItem(ListChanges(WebhookDiff)),
                new ChatItem(new ChatItemContent.Check(
                    new CheckResult("go test ./...", Passed: true, "ok", Seconds: 2)))
            ]
        };
    }

    private static CodingTask WebhookPlan(AgentChoice agent)
    {
        string reviewer = HarnessKind.Codex.Name();
        var signingStep = new Step(
            "Send a signed message", "Send the parcel's status to the shop, signed so the shop can trust it.")
        {
            Status = StepStatus.Review,
            Explanations =
            [
                new Explanation(
                    "notify/send.go", 14, "Sign the message with the shop's own key",
                    "Anyone can send a request to a public address. "
                    + "The signature lets the shop check that it came from us.",
                    "one key for all shops. If it leaked, every shop would be affected.")
            ],
            ReviewedBy = reviewer,
            ReviewNotes =
            [
                new ReviewNote(
                    "notify/send.go", 24, "No time limit",
                    "The default client waits forever, so one slow shop could block all the others.", reviewer)
            ]
        };
        return new CodingTask(
            "Delivery messages for shops", Request: "", CopyFolder, "sample", agent, "go test ./...")
        {
            Steps =
            [
                new Step("Store each shop's web address", "Add a field for the address that receives messages.")
                {
                    Status = StepStatus.Accepted
                },
                signingStep,
                new Step(
                    "Try again when a shop is offline", "Keep unsent messages and send them later, for up to a day.")
            ]
        };
    }

    private const string WebhookDiff = """
        diff --git a/notify/send.go b/notify/send.go
        new file mode 100644
        --- /dev/null
        +++ b/notify/send.go
        @@ -0,0 +1,21 @@
        +// Send tells a shop about a change to one of its parcels.
        +func Send(ctx context.Context, shop Shop, parcel Parcel) error {
        +	body, err := json.Marshal(parcel)
        +	if err != nil {
        +		return err
        +	}
        +	request, err := http.NewRequestWithContext(ctx, "POST", shop.Address, bytes.NewReader(body))
        +	if err != nil {
        +		return err
        +	}
        +	request.Header.Set("X-Signature", sign(body, shop.Key))
        +	response, err := http.DefaultClient.Do(request)
        +	if err != nil {
        +		return err
        +	}
        +	defer response.Body.Close()
        +	if response.StatusCode >= 300 {
        +		return fmt.Errorf("shop answered %d", response.StatusCode)
        +	}
        +	return nil
        +}
        diff --git a/config/config.go b/config/config.go
        --- a/config/config.go
        +++ b/config/config.go
        @@ -12,2 +12,2 @@
         	BaseURL: "https://api.carrier.test",
        -	Timeout: 10 * time.Second,
        +	Timeout: 4 * time.Second,
        """;

    // MARK: A long answer

    /// <summary>A long answer with every kind of formatting.</summary>
    private static ChatSession LongReply(Project project)
    {
        return MakeSession("What does this project do?", project, HarnessKind.ClaudeCode, minutesAgo: 2) with
        {
            Items =
            [
                new ChatItem(new ChatItemContent.Quote(
                    new QuotedText("The wait doubles each time, starting at 200 ms."))),
                new ChatItem(new ChatItemContent.User("Why does it double? And what does this project do?")),
                new ChatItem(new ChatItemContent.Agent(LongAnswer))
            ]
        };
    }

    private const string LongAnswer = """
        # Parcel API

        It looks up parcels at **several carriers** and gives them *one* shape. See [the guide](https://example.com).

        ### Key design rules

        - **Lookups are protected.** They have their own queue, limits and settings, so a slow import can't delay them, even when `carrier/client.go` has to try again.
        - **Imports wait.**
          - They run at night.
          - [the schedule](https://example.com) is in `jobs/`
        - [x] Retries
        - [ ] Webhooks

        ### How it's built

        | Folder | Contents | Files |
        |---|---|--:|
        | `carrier/` | One client for each carrier, with retries and time limits | 14 |
        | `server/` | HTTP API | 9 |
        | `jobs/` | | 121 |

        9. Start the database.
        10. Run the server:

            ```bash
            # Starts everything
            make run && curl "http://localhost:8080/parcels/1Z999AA10123456784?carrier=ups&details=full&language=en"
            ```

        > The first start takes a minute.
        >
        > - Later starts are faster.

        ---

        ```go
        func (c *Client) Track(ctx context.Context, id string) (*Parcel, error) {
            return c.trackOnce(ctx, id) // no retry
        }
        ```

        Do you want to know more?
        """;
}
