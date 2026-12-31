using System.Text.Json;

namespace Crosscode.AcpTestHelper;

/// <summary>One thing that the program does. Everything that is null is left out.</summary>
/// <param name="Print">A line of normal output.</param>
/// <param name="PrintError">A line of error output.</param>
/// <param name="Ask">Text without a new line behind it.</param>
/// <param name="PrintsProcessId">Prints the number by which the system knows this program.</param>
/// <param name="ReadsLine">Waits for a line of input, such as a code.</param>
/// <param name="FailUnlessLineIs">Ends with an error when the last line of input was something else.</param>
/// <param name="FailUnlessVariable">Ends with an error when this setting has another value: "NAME=value".</param>
/// <param name="ExitCode">Ends the program.</param>
public sealed record LoginStep(
    string? Print = null, string? PrintError = null, string? Ask = null, bool PrintsProcessId = false,
    bool ReadsLine = false, string? FailUnlessLineIs = null, string? FailUnlessVariable = null, int? ExitCode = null);

/// <param name="Arguments">The program ends with an error when it gets other arguments. Null accepts all.</param>
public sealed record LoginScenario(string? Arguments, LoginStep[] Steps);

/// <summary>Plays the part of the command that signs in to an agent.</summary>
internal static class LoginPart
{
    private const int Success = 0;
    private const int Failure = 1;
    private const int WrongArguments = 9;

    public static int Play(string scenarioFile, string[] arguments)
    {
        LoginScenario scenario = JsonSerializer.Deserialize<LoginScenario>(File.ReadAllText(scenarioFile))!;
        if (scenario.Arguments is not null && scenario.Arguments != string.Join(" ", arguments))
        {
            return WrongArguments;
        }
        string? lastLine = null;
        foreach (LoginStep step in scenario.Steps)
        {
            if (step.Print is not null)
            {
                Streams.PrintLine(step.Print);
            }
            if (step.PrintError is not null)
            {
                Streams.PrintError(step.PrintError);
            }
            if (step.Ask is not null)
            {
                Streams.Print(step.Ask);
            }
            if (step.PrintsProcessId)
            {
                Streams.PrintLine($"Process {Environment.ProcessId}");
            }
            if (step.ReadsLine)
            {
                lastLine = Streams.Input.ReadLine();
            }
            if (step.FailUnlessLineIs is not null && step.FailUnlessLineIs != lastLine)
            {
                return Failure;
            }
            if (step.FailUnlessVariable is not null && !HasVariable(step.FailUnlessVariable))
            {
                return Failure;
            }
            if (step.ExitCode is not null)
            {
                return step.ExitCode.Value;
            }
        }
        return Success;
    }

    private static bool HasVariable(string expected)
    {
        string[] parts = expected.Split('=', 2);
        return Environment.GetEnvironmentVariable(parts[0]) == parts[1];
    }
}
