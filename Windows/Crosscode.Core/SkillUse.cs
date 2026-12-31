namespace Crosscode.Core;

/// <summary>
/// Lets every agent use every skill. The user types "/" and the name of a skill:
/// <code>/grill-me about the plan above</code>
/// An agent that has the skill starts it itself. Any other agent gets the instructions with the message,
/// so nothing has to be copied to its own folders.
/// </summary>
public static class SkillUse
{
    /// <summary>
    /// The skills that this agent can use. Its own come first, so when two have the same name,
    /// the agent's own one counts.
    /// </summary>
    public static ValueList<Skill> SkillsFor(HarnessKind harness, IReadOnlyList<Skill> allSkills)
    {
        IEnumerable<Skill> ownSkills = allSkills.Where(skill => skill.Harness == harness);
        // Without its file, a skill only works in the agent that has it.
        IEnumerable<Skill> otherSkills = allSkills.Where(skill => skill.Harness != harness && skill.File is not null);

        List<Skill> usableSkills = [];
        var knownNames = new HashSet<string>();
        foreach (Skill skill in ownSkills.Concat(otherSkills))
        {
            if (knownNames.Add(skill.ShortName.ToLowerInvariant()))
            {
                usableSkills.Add(skill);
            }
        }
        return usableSkills.ToValueList();
    }

    /// <summary>The skills that the user may be typing the name of.</summary>
    public static ValueList<Skill> SuggestionsFor(string message, IReadOnlyList<Skill> usableSkills)
    {
        if (!message.StartsWith('/'))
        {
            return [];
        }
        return usableSkills
            .Where(skill => skill.TypedText.StartsWith(message, StringComparison.OrdinalIgnoreCase))
            .ToValueList();
    }

    /// <summary>True when the message starts like "/name". A path such as "/Users/me" does not.</summary>
    public static bool MayUseSkill(string message) => Split(message) is not null;

    /// <summary>
    /// What to send to the agent. A message that uses no known skill stays the same,
    /// because the agent can have a command with that name.
    /// </summary>
    public static string Prepare(string message, HarnessKind harness, IReadOnlyList<Skill> allSkills)
    {
        if (Split(message) is not var (name, request))
        {
            return message;
        }
        // The full name, such as "tools:pdf", can mean another skill than the short one.
        Skill? skill = allSkills.FirstOrDefault(skill => skill.Harness == harness && IsSame(skill.Name, name));
        if (skill is null)
        {
            ValueList<Skill> usableSkills = SkillsFor(harness, allSkills);
            skill = usableSkills.FirstOrDefault(skill => IsSame(skill.ShortName, name) || IsSame(skill.Name, name));
        }
        if (skill is null)
        {
            return message;
        }
        // Muse Code ignores the skills of a project until the user trusts it in the terminal.
        // Kiro only knows "/name" in its own terminal screen. From here, it reads that as ordinary text.
        bool mayIgnoreSkill = harness == HarnessKind.Kiro
            || (harness == HarnessKind.MuseCode && skill.Origin == SkillOrigin.Project);
        if (skill.Harness == harness && !mayIgnoreSkill)
        {
            return StartOwnSkill(skill, request);
        }
        return IncludeInstructions(skill, request);
    }

    private static bool IsSame(string first, string second)
    {
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Splits "/grill-me about this" into "grill-me" and "about this".</summary>
    private static (string Name, string Request)? Split(string message)
    {
        string text = message.Trim();
        if (!text.StartsWith('/'))
        {
            return null;
        }
        string textAfterSlash = text[1..];
        string name = string.Concat(textAfterSlash.TakeWhile(character => !char.IsWhiteSpace(character)));
        if (name.Length == 0 || name.Contains('/'))
        {
            return null;
        }
        return (name, textAfterSlash[name.Length..].Trim());
    }

    private static string StartOwnSkill(Skill skill, string request)
    {
        // Codex starts a skill with "$" in front of its name. The others use "/".
        string firstCharacter = skill.Harness == HarnessKind.Codex ? "$" : "/";
        string start = firstCharacter + skill.Name;
        return request.Length == 0 ? start : start + " " + request;
    }

    private static string IncludeInstructions(Skill skill, string request)
    {
        if (skill.File is null)
        {
            throw new CrosscodeError($"Crosscode can't find the file of the skill \"{skill.Name}\".");
        }
        string text;
        try
        {
            text = SkillFile.Read(skill.File);
        }
        catch (Exception error) when (SkillFile.IsReadingProblem(error))
        {
            throw new CrosscodeError($"Crosscode can't read the skill \"{skill.Name}\": {error.Message}");
        }
        // Skills can have this mark in the place where the user's request belongs.
        string instructions = SkillFile.Instructions(text).Replace("$ARGUMENTS", request);
        string? folder = Path.GetDirectoryName(skill.File);
        List<string> parts = [
            $"I want you to use the skill \"{skill.ShortName}\". Follow the instructions in it now. "
                + $"Other files that it mentions are in {folder}",
            $"<skill>\n{instructions}\n</skill>"
        ];
        if (request.Length > 0)
        {
            parts.Add("My request: " + request);
        }
        return string.Join("\n\n", parts);
    }
}
