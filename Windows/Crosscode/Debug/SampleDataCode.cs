namespace Crosscode;

/// <summary>The sample code, for the editor and the terminal.</summary>
public static partial class SampleData
{
    // MARK: Code

    private static readonly ValueList<string> Files =
    [
        "api/parcels.go", "api/parcels_test.go", "api/server.go", "carrier/address.go", "carrier/client.go",
        "carrier/client_test.go", "carrier/errors.go", "config/config.go", "notify/send.go", "go.mod", "main.go",
        "README.md"
    ];

    /// <summary>Shows a file with selected lines, or with the results of a search.</summary>
    private static void ShowCode(AppModel model, bool selectsLines)
    {
        var changes = new FileChanges(new Dictionary<string, FileChange>
        {
            ["api/parcels.go"] = FileChange.Edited,
            ["carrier/client.go"] = FileChange.Edited,
            ["carrier/client_test.go"] = FileChange.Added,
            ["carrier/errors.go"] = FileChange.Deleted,
            ["notify/send.go"] = FileChange.Added,
            ["go.mod"] = FileChange.Conflicted
        });
        model.Code.ShowSample(
            Files, changes, openPaths: ["api/parcels.go", "carrier/client.go", "README.md"],
            new CodeFile("carrier/client.go", ClientCode),
            selectedLines: selectsLines ? new LineRange(43, 49) : null,
            searchText: selectsLines ? "" : "track",
            results: selectsLines ? null : SearchResults);
        model.NewSession = model.NewSession with
        {
            Message = "Can this fail without telling the caller why?"
        };
        model.View = MainViewKind.Code;
    }

    private static ValueList<FileMatches> SearchResults =>
    [
        new FileMatches("api/parcels.go",
        [
            new FileMatchesMatch(41, "parcel, err := s.carrier.Track(r.Context(), id)"),
            new FileMatchesMatch(58, "// Track shows where a parcel is.")
        ]),
        new FileMatches("carrier/client.go",
        [
            new FileMatchesMatch(25, "// Track asks the carrier where a parcel is."),
            new FileMatchesMatch(26, "func (c *Client) Track(ctx context.Context, id string)"),
            new FileMatchesMatch(43, "func (c *Client) trackOnce(ctx context.Context, id")
        ]),
        new FileMatches("carrier/client_test.go",
        [
            new FileMatchesMatch(19, "func TestTrackRetries(t *testing.T) {"),
            new FileMatchesMatch(27, "parcel, err := client.Track(ctx, \"P-1042\")")
        ])
    ];

    private static ChatSession CodeQuestion(Project project)
    {
        ChatSession session = MakeSession(
            "What happens when the carrier is slow?", project, HarnessKind.ClaudeCode, minutesAgo: 1);
        CodeSelection selection = new CodeFile("carrier/client.go", ClientCode).Selection(new LineRange(26, 40));
        return session with
        {
            Agent = new AgentChoice(HarnessKind.ClaudeCode, "opus"),
            Mode = SessionMode.Ask,
            Workspace = new Workspace(CopyFolder, "sample"),
            Items =
            [
                new ChatItem(new ChatItemContent.Code(selection)),
                new ChatItem(new ChatItemContent.User(
                    "What happens here when the carrier is slow instead of down?")),
                new ChatItem(new ChatItemContent.Tools(
                [
                    new ToolUse("1", ToolUseKind.Read, "Read client.go", Status: ToolUseStatus.Done),
                    new ToolUse("2", ToolUseKind.Search, "Searched for http.Client", "main.go", ToolUseStatus.Done)
                ])),
                new ChatItem(new ChatItemContent.Agent("""
                    Nothing stops a slow call here. The loop only reacts to errors, and a slow answer is not an error.

                    - `trackOnce` uses the client from `main.go`, which has no time limit.
                    - So one slow call can take up the whole request, and the second and third attempt never start.

                    A limit per attempt would fix this, for example two seconds inside the loop. Do you want me to add it?
                    """))
            ]
        };
    }

    private const string ClientCode = """
        package carrier

        import (
        	"context"
        	"encoding/json"
        	"fmt"
        	"net/http"
        	"time"
        )

        const (
        	maxAttempts = 3
        	firstWait   = 200 * time.Millisecond
        )

        /*
        Client talks to the carrier's service.
        It is safe to use from several requests at once.
        */
        type Client struct {
        	address string
        	http    *http.Client
        }

        // Track asks the carrier where a parcel is.
        func (c *Client) Track(ctx context.Context, id string) (*Parcel, error) {
        	wait := firstWait
        	for attempt := 1; ; attempt++ {
        		parcel, err := c.trackOnce(ctx, id)
        		if err == nil || !isRetryable(err) || attempt == maxAttempts {
        			return parcel, err
        		}
        		select {
        		case <-ctx.Done():
        			return nil, ctx.Err()
        		case <-time.After(wait):
        			wait = wait * 2
        		}
        	}
        }

        // trackOnce makes a single call.
        func (c *Client) trackOnce(ctx context.Context, id string) (*Parcel, error) {
        	url := fmt.Sprintf("%s/parcels/%s", c.address, id)
        	request, err := http.NewRequestWithContext(ctx, "GET", url, nil)
        	if err != nil {
        		return nil, err
        	}
        	response, err := c.http.Do(request)
        	if err != nil {
        		return nil, err
        	}
        	defer response.Body.Close()
        	if response.StatusCode != http.StatusOK {
        		return nil, StatusError{Code: response.StatusCode}
        	}
        	var parcel Parcel
        	return &parcel, json.NewDecoder(response.Body).Decode(&parcel)
        }
        """;

    // MARK: Terminal

    private const string Prompt = $@"PS {ProjectsFolder}\parcel-api> ";

    /// <summary>What PowerShell, `go test` and git print, with their color codes.</summary>
    public static readonly string TerminalOutput = string.Join("\r\n",
        Prompt + "go test ./...",
        "ok      parcel-api/carriers     0.412s",
        "ok      parcel-api/orders       1.038s",
        "\e[31m--- FAIL: TestRetriesAfterTimeout (0.02s)\e[0m",
        "    client_test.go:48: got 1 try, want 3",
        "\e[31mFAIL\e[0m    parcel-api/webhooks     0.227s",
        Prompt + "git status --short",
        " \e[31mM\e[0m webhooks/client.go",
        "\e[32m??\e[0m webhooks/client_test.go",
        Prompt);
}
