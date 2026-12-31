namespace Crosscode.Core;

/// <summary>Characters next to each other that all look the same.</summary>
public sealed record TextRun(string Text)
{
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public bool IsCode { get; init; }
    public bool IsStruckThrough { get; init; }

    /// <summary>
    /// Where a click on the text goes, as it is in the message. It can be a website, or a file such as
    /// "src/app.ts:12". Null when the text is not a link.
    /// </summary>
    public string? Link { get; init; }
}

/// <summary>A text that also says which of its characters are bold, a link and so on.</summary>
public sealed record AttributedString(ValueList<TextRun> Runs)
{
    public static readonly AttributedString Empty = new(ValueList<TextRun>.Empty);

    /// <summary>The characters without their looks.</summary>
    public string PlainText => string.Concat(Runs.Select(run => run.Text));
}
