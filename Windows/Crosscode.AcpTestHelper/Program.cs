using Crosscode.AcpTestHelper;

// Stands in for the program of an agent, so that the tests never start a real one.
// The first argument says which part to play, and the second one is a file that says what to do.
string part = args[0];
string scenarioFile = args[1];

return part switch
{
    "acp" => AcpPart.Play(scenarioFile),
    "login" => LoginPart.Play(scenarioFile, args[2..]),
    _ => throw new ArgumentException($"There is no part called {part}.")
};
