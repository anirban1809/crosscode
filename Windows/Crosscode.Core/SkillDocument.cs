using System.Text;

namespace Crosscode.Core;

/// <summary>Another app changed the file while the user was editing it.</summary>
public sealed class SkillDocumentOtherVersionError() : Exception("Another app changed this file in the meantime.");

/// <summary>The file of a skill, while the user reads or edits it.</summary>
public sealed record SkillDocument
{
    /// <summary>True for a file that another Windows program wrote. Saving keeps it like that.</summary>
    private readonly bool usesWindowsLineEndings;

    /// <summary>Reads the file of the skill.</summary>
    public SkillDocument(Skill skill)
    {
        if (skill.File is null)
        {
            throw new CrosscodeError(
                "Crosscode could not find the file of this skill, so it can't show or change it.");
        }
        Skill = skill;
        File = skill.File;
        string textOnDisk = Read(File);
        usesWindowsLineEndings = textOnDisk.Contains("\r\n");
        Text = new SkillText(textOnDisk);
        SavedText = Text;
    }

    public Skill Skill { get; internal init; }

    /// <summary>The path of the file.</summary>
    public string File { get; internal init; }

    public SkillText Text { get; init; }

    /// <summary>The text as it was on disk when it was last read or saved.</summary>
    public SkillText SavedText { get; private init; }

    public bool HasUnsavedEdits => Text != SavedText;

    private static string Read(string file)
    {
        try
        {
            return SkillFile.Read(file);
        }
        catch (Exception error) when (SkillFile.IsReadingProblem(error))
        {
            throw new CrosscodeError($"Crosscode can't read {file}: {error.Message}");
        }
    }

    /// <summary>
    /// Throws a SkillDocumentOtherVersionError when another app changed the file in the meantime,
    /// unless `replacesOtherVersion` is true.
    /// </summary>
    internal SkillDocument Write(bool replacesOtherVersion)
    {
        if (!replacesOtherVersion)
        {
            var textOnDisk = new SkillText(Read(File));
            if (textOnDisk != SavedText && textOnDisk != Text)
            {
                throw new SkillDocumentOtherVersionError();
            }
        }
        string newText = usesWindowsLineEndings ? Text.WholeFile.Replace("\n", "\r\n") : Text.WholeFile;
        // Many people keep their skills in another folder and link to them. Without this,
        // saving would put a separate file in the place of the link.
        PathTools.WriteWholeFile(FolderLinks.RealPathOf(File), Encoding.UTF8.GetBytes(newText));
        return this with { SavedText = Text };
    }
}
