namespace Crosscode.Core;

/// <summary>Small helpers for text.</summary>
public static class TextTools
{
    /// <summary>Makes one line of at most this many characters.</summary>
    public static string Shorten(string text, int limit = 140)
    {
        string oneLine = text.Replace("\r\n", " ").Replace("\n", " ");
        return oneLine.Length <= limit ? oneLine : oneLine.First(limit) + "...";
    }

    /// <summary>The first characters. The whole text when it is shorter. Never cuts an emoji in half.</summary>
    public static string First(this string text, int count)
    {
        if (text.Length <= count)
        {
            return text;
        }
        bool wouldCutPair = count > 0 && char.IsHighSurrogate(text[count - 1]);
        return text[..(wouldCutPair ? count - 1 : count)];
    }

    /// <summary>The last characters. The whole text when it is shorter. Never cuts an emoji in half.</summary>
    public static string Last(this string text, int count)
    {
        if (text.Length <= count)
        {
            return text;
        }
        int start = text.Length - count;
        bool wouldCutPair = start < text.Length && char.IsLowSurrogate(text[start]);
        return text[(wouldCutPair ? start + 1 : start)..];
    }

    /// <summary>The lines of a text, without the characters that end them. Works for Windows and other files.</summary>
    public static string[] Lines(this string text) => text.Replace("\r\n", "\n").Split('\n');

    public static bool ContainsIgnoringCase(this string text, string part)
    {
        return text.Contains(part, StringComparison.CurrentCultureIgnoreCase);
    }
}
