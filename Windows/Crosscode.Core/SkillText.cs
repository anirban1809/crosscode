using System.Globalization;
using System.Text;

namespace Crosscode.Core;

/// <summary>
/// The text of a skill file, with its parts. Changing a part leaves the rest of the file as it is:
/// <c>text with { Name = "release-notes" }</c>.
/// </summary>
public sealed record SkillText
{
    /// <summary>Agents do not accept longer ones.</summary>
    public const int MaxNameLength = 64;
    public const int MaxDetailsLength = 1024;

    private readonly string wholeFile = "";

    public SkillText(string wholeFile = "")
    {
        WholeFile = wholeFile;
    }

    /// <summary>
    /// Lines always end with "\n" here, also when the file or a text box on Windows uses "\r\n".
    /// SkillDocument remembers how the lines in the file end.
    /// </summary>
    public string WholeFile
    {
        get => wholeFile;
        init => wholeFile = WithPlainLineEndings(value);
    }

    /// <summary>
    /// Empty when the file has no name in it. The agent then uses the name of the folder or the file.
    /// </summary>
    public string Name
    {
        get => ReadField("name");
        init => wholeFile = ChangeField("name", value);
    }

    /// <summary>What the skill does, and when the agent should use it.</summary>
    public string Details
    {
        get => ReadField("description");
        init => wholeFile = ChangeField("description", value);
    }

    /// <summary>Everything below the fields.</summary>
    public string Instructions
    {
        get => SkillFile.TextBelowFields(wholeFile);
        init
        {
            string newInstructions = WithPlainLineEndings(value);
            if (newInstructions != Instructions)
            {
                wholeFile = SkillFile.ReplacingTextBelowFields(wholeFile, newInstructions);
            }
        }
    }

    private static string WithPlainLineEndings(string text) => text.Replace("\r\n", "\n");

    private string ReadField(string fieldName) => SkillFile.Fields(wholeFile).GetValueOrDefault(fieldName, "");

    private string ChangeField(string fieldName, string newValue)
    {
        string newText = WithPlainLineEndings(newValue);
        // Text boxes also report a change when the text is still the same.
        if (newText == ReadField(fieldName))
        {
            return wholeFile;
        }
        return SkillFile.ReplacingField(fieldName, wholeFile, newText);
    }

    /// <summary>
    /// Turns "Release Notes" into "release-notes". Agents only accept small letters, digits and "-".
    /// </summary>
    public static string CleanName(string name)
    {
        // Splits letters such as "é" into "e" and its accent. The accent is then left out below.
        string plainName = name.Normalize(NormalizationForm.FormKD).ToLowerInvariant();
        var cleanName = new StringBuilder();
        bool isBetweenWords = false;
        foreach (char character in plainName)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                if (isBetweenWords && cleanName.Length > 0)
                {
                    cleanName.Append('-');
                }
                cleanName.Append(character);
                isBetweenWords = false;
            }
            else if (char.IsWhiteSpace(character) || character == '-' || character == '_')
            {
                isBetweenWords = true;
            }
        }
        return cleanName.ToString();
    }

    /// <summary>Cleans up what the user typed. The parts that were not changed stay as they are.</summary>
    internal SkillText Tidy(SkillText? before)
    {
        SkillText text = this;
        if (text.Name != before?.Name)
        {
            text = text with { Name = CleanName(text.Name) };
        }
        if (text.Details != before?.Details)
        {
            text = text with { Details = text.Details.Trim() };
        }
        return text;
    }

    /// <summary>
    /// Why an agent could not use this skill, or null when all is well. `before` is null for a new skill.
    /// Only looks at what was changed, so an unusual skill that works can still be edited.
    /// </summary>
    internal string? Problem(SkillText? before)
    {
        if (Name != before?.Name)
        {
            if (Name.Length == 0)
            {
                return "Give the skill a name with letters or digits.";
            }
            if (Name.Length > MaxNameLength)
            {
                return $"The name can have at most {MaxNameLength} characters.";
            }
        }
        if (Details != before?.Details)
        {
            if (Details.Length == 0)
            {
                return "Add a description. Agents read it to decide when to use the skill.";
            }
            int detailsLength = new StringInfo(Details).LengthInTextElements;
            if (detailsLength > MaxDetailsLength)
            {
                return $"The description has {detailsLength} characters. Agents accept at most {MaxDetailsLength}.";
            }
        }
        bool hasNoInstructions = string.IsNullOrWhiteSpace(Instructions);
        if (hasNoInstructions && Instructions != before?.Instructions)
        {
            return "Write the instructions first.";
        }
        return null;
    }
}
