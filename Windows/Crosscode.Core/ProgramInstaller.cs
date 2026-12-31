using System.Text;

namespace Crosscode.Core;

/// <summary>What Crosscode can install for the user.</summary>
public abstract record InstallTarget
{
    public sealed record Harness(HarnessKind Kind) : InstallTarget;
    public sealed record LanguageServer(LanguageServerKind Kind) : InstallTarget;
    public sealed record Tool(DeveloperTool Kind) : InstallTarget;

    public string Name => this switch
    {
        Harness harness => harness.Kind.Name(),
        LanguageServer server => $"{server.Kind.LanguageName} language server",
        Tool tool => tool.Kind.Name,
        _ => throw new InvalidOperationException("This target has no name.")
    };

    /// <summary>The name as it reads in the middle of a sentence.</summary>
    public string NameInSentence => this is LanguageServer ? $"the {Name}" : Name;
}

/// <summary>How to install one program, using the command its maker publishes for PowerShell.</summary>
/// <param name="Command">Shown to the user before anything runs.</param>
public sealed record InstallRecipe(InstallTarget Target, string Command, Uri InstructionsPage)
{
    public ValueMap<string, string> ExtraEnvironment { get; init; } = ValueMap<string, string>.Empty;

    /// <summary>The command runs in this folder.</summary>
    public string Folder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <param name="server">The server to install.</param>
    /// <param name="rootFolder">The folder that the server will work in.</param>
    public static InstallRecipe OfficialFor(LanguageServerKind server, string rootFolder)
    {
        LanguageServerKindInstallation installation = server.Installation;
        var recipe = new InstallRecipe(
            new InstallTarget.LanguageServer(server), installation.Command, installation.InstructionsPage);
        return installation.RunsInProject ? recipe with { Folder = rootFolder } : recipe;
    }

    public static InstallRecipe OfficialFor(DeveloperTool tool)
    {
        return new InstallRecipe(new InstallTarget.Tool(tool), tool.Command, tool.InstructionsPage);
    }

    public static InstallRecipe OfficialFor(HarnessKind harness)
    {
        var target = new InstallTarget.Harness(harness);
        switch (harness)
        {
            case HarnessKind.ClaudeCode:
                return new InstallRecipe(
                    target, "irm https://claude.ai/install.ps1 | iex",
                    new Uri("https://code.claude.com/docs/en/setup"));
            case HarnessKind.Codex:
                return new InstallRecipe(
                    target, "irm https://chatgpt.com/codex/install.ps1 | iex",
                    new Uri("https://github.com/openai/codex"))
                {
                    // The Codex installer can ask questions, and nobody could answer them here.
                    ExtraEnvironment = ValueMap<string, string>.Empty.Setting("CODEX_NON_INTERACTIVE", "1")
                };
            case HarnessKind.Antigravity:
                return new InstallRecipe(
                    target, "irm https://antigravity.google/cli/install.ps1 | iex",
                    new Uri("https://antigravity.google/docs/cli"));
            case HarnessKind.OpenCode:
                // The script of OpenCode needs bash. WinGet is a part of Windows, and npm would need Node.js.
                // Naming the source keeps WinGet from asking about the terms of the Microsoft Store.
                return new InstallRecipe(
                    target, "winget install --id Anomaly.OpenCode --exact --source winget --disable-interactivity",
                    new Uri("https://opencode.ai/docs"));
            case HarnessKind.GrokBuild:
                return new InstallRecipe(
                    target, "irm https://x.ai/cli/unified/install.ps1 | iex",
                    new Uri("https://docs.x.ai/build/overview"));
            case HarnessKind.MuseCode:
                return new InstallRecipe(
                    target, "irm https://dev.meta.ai/install.ps1 | iex", new Uri("https://dev.meta.ai/docs/muse-code"));
            case HarnessKind.Kiro:
                return new InstallRecipe(
                    target, "irm 'https://cli.kiro.dev/install.ps1' | iex",
                    new Uri("https://kiro.dev/docs/getting-started/installation/"));
            case HarnessKind.OpenRouter:
                // It works through Claude Code, so that is what has to be installed.
                return OfficialFor(HarnessKind.ClaudeCode);
            default:
                throw new ArgumentOutOfRangeException(nameof(harness));
        }
    }
}

public static class ProgramInstaller
{
    private const int MaxErrorCharacters = 600;

    /// <summary>Runs the install command. Call this only after the user has agreed to it.</summary>
    public static async Task Install(
        InstallRecipe recipe, Action<string> onOutput, CancellationToken cancellationToken = default)
    {
        CommandResult result = await CommandRunner.Run(MakeRequest(recipe), line =>
        {
            string readableLine = MakeReadable(line);
            if (readableLine.Length > 0)
            {
                onOutput(readableLine);
            }
        }, cancellationToken);

        if (result.ExitCode != 0)
        {
            IEnumerable<string> lines = result.Output.Lines().Select(MakeReadable);
            string details = string.Join("\n", lines.Where(line => line.Length > 0));
            throw new CrosscodeError($"The installer stopped with an error. {details.Last(MaxErrorCharacters)}");
        }
        // The installer has added its folder to the search path, but this app still has the old one.
        ToolFinder.Shared.Refresh();
    }

    private static CommandRequest MakeRequest(InstallRecipe recipe)
    {
        if (OperatingSystem.IsWindows())
        {
            string script = MakePowerShellScript(recipe.Command);
            return MergedOutput.Of(CommandShell.PowerShellRequest(script, recipe.Folder, recipe.ExtraEnvironment));
        }
        // Without "pipefail", a failed download would look like a success.
        string[] arguments = ["-c", $"set -o pipefail\n{recipe.Command}"];
        var request = new CommandRequest("/bin/bash", arguments, recipe.Folder)
        {
            ExtraEnvironment = recipe.ExtraEnvironment
        };
        return MergedOutput.Of(request);
    }

    /// <summary>
    /// PowerShell goes on after most errors, and then ends as if all went well. So this stops at the
    /// first error, and says so with the exit code. "$?" is false when the last program failed.
    /// </summary>
    internal static string MakePowerShellScript(string command)
    {
        return $$"""
            $ErrorActionPreference = 'Stop'
            # A picture of the progress would be of no use here, and it makes downloads much slower.
            $ProgressPreference = 'SilentlyContinue'
            try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { }
            try {
            {{command}}
            if (-not $?) { exit 1 }
            } catch {
            [Console]::Out.WriteLine($_.Exception.Message)
            exit 1
            }
            exit 0
            """;
    }

    /// <summary>Empty for a line that says nothing to the user.</summary>
    private static string MakeReadable(string line)
    {
        // PowerShell can add notes about itself in a form for other programs.
        bool isForPrograms = line.StartsWith("#< CLIXML", StringComparison.Ordinal)
            || line.StartsWith("<Objs ", StringComparison.Ordinal);
        if (isForPrograms)
        {
            return "";
        }
        // Programs show their progress by writing over the same line. Only the last text is still true.
        string text = RemoveColorCodes(line).TrimEnd();
        return text[(text.LastIndexOf('\r') + 1)..].Trim();
    }

    /// <summary>Installers color their text for the terminal with codes such as "ESC[32m".</summary>
    internal static string RemoveColorCodes(string text)
    {
        const char escapeCharacter = '\u001B';
        var cleanText = new StringBuilder();
        bool isInsideCode = false;
        foreach (char character in text)
        {
            if (character == escapeCharacter)
            {
                isInsideCode = true;
            }
            else if (isInsideCode)
            {
                // A color code ends at its first letter.
                if (char.IsLetter(character))
                {
                    isInsideCode = false;
                }
            }
            else
            {
                cleanText.Append(character);
            }
        }
        return cleanText.ToString();
    }
}
