using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crosscode.AcpTestHelper;

/// <summary>What the agent says and does.</summary>
/// <param name="Abilities">What the agent says it can do, as JSON.</param>
/// <param name="Session">The answer to the request that opens the conversation, as JSON.</param>
/// <param name="LinesBeforeSession">What it prints before that answer, such as the earlier messages.</param>
/// <param name="LinesAfterSession">What it prints right after that answer, without being asked.</param>
/// <param name="SignInMethods">The ids of the ways to sign in that it offers.</param>
/// <param name="StopReasons">Why each turn ends. "end_turn" for turns that are not in this list.</param>
/// <param name="Prompts">What it prints after each message, before it says that it is done.</param>
/// <param name="SentFile">Everything that Crosscode sends is added to this file.</param>
/// <param name="LineThatWaits">
/// After this line, the agent waits for an answer or for the request to stop. Null when only questions wait.
/// </param>
public sealed record AcpScenario(
    string Abilities, string Session, string[] LinesBeforeSession, string[] LinesAfterSession,
    string[] SignInMethods, string[] StopReasons, string[][] Prompts, string SentFile, string? LineThatWaits);

/// <summary>Plays the part of an agent that speaks ACP.</summary>
internal static class AcpPart
{
    private const int Success = 0;
    /// <summary>Crosscode closed the input while the agent still expected a message.</summary>
    private const int EndedTooEarly = 3;
    /// <summary>Long enough for Crosscode to read the line before, so that it is already waiting.</summary>
    private const int PauseMilliseconds = 200;

    public static int Play(string scenarioFile)
    {
        AcpScenario scenario = JsonSerializer.Deserialize<AcpScenario>(File.ReadAllText(scenarioFile))!;
        try
        {
            Talk(scenario);
            return Success;
        }
        catch (EndOfStreamException)
        {
            return EndedTooEarly;
        }
    }

    private static void Talk(AcpScenario scenario)
    {
        JsonNode greeting = Receive(scenario);
        string methods = string.Join(",", scenario.SignInMethods.Select(id => $$"""{"id":"{{id}}"}"""));
        Answer(greeting, $$"""
            {"protocolVersion":1,"agentCapabilities":{{scenario.Abilities}},"authMethods":[{{methods}}]}
            """);

        JsonNode request = Receive(scenario);
        if (MethodOf(request) == "authenticate")
        {
            Answer(request, "{}");
            request = Receive(scenario);
        }
        foreach (string line in scenario.LinesBeforeSession)
        {
            Streams.PrintLine(line);
        }
        Answer(request, scenario.Session);
        foreach (string line in scenario.LinesAfterSession)
        {
            Thread.Sleep(PauseMilliseconds);
            Streams.PrintLine(line);
        }

        for (int i = 0; i < scenario.Prompts.Length; i++)
        {
            string stopReason = i < scenario.StopReasons.Length ? scenario.StopReasons[i] : "end_turn";
            PlayTurn(scenario, scenario.Prompts[i], stopReason);
        }
        // The real programs also stay open until their input closes.
        Streams.Input.ReadToEnd();
    }

    private static void PlayTurn(AcpScenario scenario, string[] lines, string stopReason)
    {
        // Everything before the message is a setting.
        JsonNode request = Receive(scenario);
        while (MethodOf(request) != "session/prompt")
        {
            Answer(request, "{}");
            request = Receive(scenario);
        }
        foreach (string line in lines)
        {
            Streams.PrintLine(line);
            JsonNode? sentLine = JsonNode.Parse(line);
            bool isRequest = sentLine?["id"] is not null && sentLine["method"] is not null;
            if (isRequest || line == scenario.LineThatWaits)
            {
                Receive(scenario);
            }
        }
        Answer(request, $$"""{"stopReason":"{{stopReason}}"}""");
    }

    private static JsonNode Receive(AcpScenario scenario)
    {
        string line = Streams.Input.ReadLine() ?? throw new EndOfStreamException();
        File.AppendAllText(scenario.SentFile, line + "\n");
        return JsonNode.Parse(line)!;
    }

    private static string? MethodOf(JsonNode message) => (string?)message["method"];

    private static void Answer(JsonNode request, string result)
    {
        Streams.PrintLine($$"""{"id":{{request["id"]}},"result":{{result.Trim()}}}""");
    }
}
