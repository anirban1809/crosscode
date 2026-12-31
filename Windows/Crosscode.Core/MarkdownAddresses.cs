using System.Text.RegularExpressions;

namespace Crosscode.Core;

/// <summary>Finds web and mail addresses in normal text, where nothing marks them as a link.</summary>
internal static partial class MarkdownAddresses
{
    /// <summary>The place of an address in a text. NeedsScheme is true for one that starts with "www.".</summary>
    public sealed record WebAddress(int Start, int End, bool NeedsScheme);

    /// <summary>
    /// Looks for an address at the ":" of "https://", or at the "w" of "www.". Null when there is none.
    /// </summary>
    public static WebAddress? FindWebAddress(string text, int position)
    {
        if (text[position] == 'w')
        {
            bool isStartOfWord = position == 0 || char.IsWhiteSpace(text[position - 1]) || "*_~(".Contains(text[position - 1]);
            Match site = isStartOfWord ? SiteWithoutSchemePattern().Match(text, position) : Match.Empty;
            return site.Success ? new WebAddress(position, FindEnd(text, position), NeedsScheme: true) : null;
        }
        int start = position;
        while (start > 0 && char.IsAsciiLetter(text[start - 1]))
        {
            start -= 1;
        }
        if (start == position || !SiteWithSchemePattern().Match(text, start).Success)
        {
            return null;
        }
        return new WebAddress(start, FindEnd(text, start), NeedsScheme: false);
    }

    /// <summary>An address goes on until the next space, but signs at its end belong to the sentence.</summary>
    private static int FindEnd(string text, int start)
    {
        int end = start;
        int openingBrackets = 0;
        int closingBrackets = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '<')
        {
            openingBrackets += text[end] == '(' ? 1 : 0;
            closingBrackets += text[end] == ')' ? 1 : 0;
            end += 1;
        }
        while (end > start)
        {
            char last = text[end - 1];
            Match namedCharacter = NamedCharacterAtEnd().Match(text[start..end]);
            if (namedCharacter.Success)
            {
                // Such as "&amp;gt;" in "<https://example.com>", when all signs were written this way.
                end -= namedCharacter.Length;
                continue;
            }
            if (last == ')' && closingBrackets > openingBrackets)
            {
                closingBrackets -= 1;
            }
            else if (!"?!.,:*_~'\";".Contains(last))
            {
                break;
            }
            end -= 1;
        }
        return end;
    }

    /// <summary>Makes links of the mail addresses in a text.</summary>
    public static List<TextRun> SplitMailAddresses(TextRun run)
    {
        if (!run.Text.Contains('@'))
        {
            return [run];
        }
        List<TextRun> runs = [];
        int end = 0;
        foreach (Match match in MailAddressPattern().Matches(run.Text))
        {
            if (match.Index > end)
            {
                runs.Add(run with { Text = run.Text[end..match.Index] });
            }
            runs.Add(run with { Text = match.Value, Link = "mailto:" + match.Value });
            end = match.Index + match.Length;
        }
        if (end < run.Text.Length)
        {
            runs.Add(run with { Text = run.Text[end..] });
        }
        return runs;
    }

    [GeneratedRegex(@"&[A-Za-z]+;\z")]
    private static partial Regex NamedCharacterAtEnd();

    /// <summary>There has to be a dot in the name of the site, and no "_" in its last two parts.</summary>
    [GeneratedRegex(@"\Gwww\.[\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)*")]
    private static partial Regex SiteWithoutSchemePattern();

    [GeneratedRegex(@"\G(?:https?|ftp)://[\p{L}\p{N}]", RegexOptions.IgnoreCase)]
    private static partial Regex SiteWithSchemePattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9.+_-])[A-Za-z0-9.+_-]+@[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*\.[A-Za-z0-9_-]*[A-Za-z](?![A-Za-z0-9@])")]
    private static partial Regex MailAddressPattern();
}
