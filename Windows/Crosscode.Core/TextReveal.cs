namespace Crosscode.Core;

/// <summary>Characters that are equally visible. An opacity of 1 means fully visible.</summary>
public sealed record TextRevealPart(TextSpan Characters, double Opacity);

/// <summary>
/// Decides how much of a message is visible while it appears on screen.
///
/// Agents send their text in pieces: a few words, or a whole message at once. This spreads
/// each piece over a short time, and lets every new character fade in.
/// </summary>
public sealed record TextReveal
{
    /// <summary>Characters that became visible at the same moment.</summary>
    private sealed record FadingPart(TextSpan Characters, double StartSeconds);

    private const double FadeSeconds = 0.3;
    private const double SlowestCharactersPerSecond = 60;
    /// <summary>A long piece of text gets more time than a short one, but the user never waits long for the end.</summary>
    private const double ShortestRevealSeconds = 0.5;
    private const double LongestRevealSeconds = 2;
    private const double CharactersPerExtraSecond = 2_000;

    /// <summary>The length of the whole text.</summary>
    public int Length { get; private init; }
    /// <summary>Not a whole number, because a slow reveal adds less than one character at a time.</summary>
    private double VisibleCharacters { get; init; }
    private double CharactersPerSecond { get; init; }
    /// <summary>Null before the first step, and after a time without anything to show.</summary>
    private double? CurrentSeconds { get; init; }
    private ValueList<FadingPart> FadingParts { get; init; } = [];

    public int VisibleLength => (int)VisibleCharacters;

    public bool IsFinished => VisibleLength == Length && FadingParts.IsEmpty;

    /// <summary>The characters before this one don't change any more.</summary>
    public int SettledLength
    {
        get
        {
            if (FadingParts.IsEmpty)
            {
                return VisibleLength;
            }
            return Math.Min(FadingParts[0].Characters.Start, VisibleLength);
        }
    }

    /// <summary>Shows a text right away.</summary>
    public TextReveal ShowAll(int newLength)
    {
        return this with { Length = newLength, VisibleCharacters = newLength, FadingParts = [], CurrentSeconds = null };
    }

    /// <summary>The text changed. What was visible stays visible, and the rest follows bit by bit.</summary>
    public TextReveal ChangeLength(int newLength)
    {
        // Formatting can make a text shorter: "**bold" becomes "bold" once its end arrives.
        double visibleCharacters = Math.Min(VisibleCharacters, newLength);

        double waitingCharacters = newLength - visibleCharacters;
        double wantedSeconds = ShortestRevealSeconds + waitingCharacters / CharactersPerExtraSecond;
        double revealSeconds = Math.Min(wantedSeconds, LongestRevealSeconds);
        return this with
        {
            Length = newLength,
            VisibleCharacters = visibleCharacters,
            CharactersPerSecond = Math.Max(waitingCharacters / revealSeconds, SlowestCharactersPerSecond),
            // When everything was visible, time went by without anything to show.
            // The next step must not count that time.
            CurrentSeconds = IsFinished ? null : CurrentSeconds
        };
    }

    /// <summary>Moves on to a new moment. Call this for every picture that the screen shows.</summary>
    public TextReveal Advance(double newSeconds)
    {
        double secondsSinceLastStep = newSeconds - (CurrentSeconds ?? newSeconds);
        double newCharacters = CharactersPerSecond * secondsSinceLastStep;
        TextReveal next = this with
        {
            CurrentSeconds = newSeconds,
            VisibleCharacters = Math.Min(VisibleCharacters + newCharacters, Length),
            FadingParts = FadingParts.RemovingWhere(part => newSeconds - part.StartSeconds >= FadeSeconds)
        };
        int addedLength = next.VisibleLength - VisibleLength;
        if (addedLength <= 0)
        {
            return next;
        }
        var newPart = new FadingPart(new TextSpan(VisibleLength, addedLength), newSeconds);
        return next with { FadingParts = next.FadingParts.Adding(newPart) };
    }

    /// <summary>The visible characters from start to end. The newest ones are the most see-through.</summary>
    public ValueList<TextRevealPart> Parts
    {
        get
        {
            List<TextRevealPart> result = [new(new TextSpan(0, SettledLength), Opacity: 1)];
            foreach (FadingPart part in FadingParts)
            {
                // The text can have become shorter since this part appeared.
                int start = Math.Min(part.Characters.Start, VisibleLength);
                int end = Math.Min(part.Characters.End, VisibleLength);
                double secondsVisible = (CurrentSeconds ?? part.StartSeconds) - part.StartSeconds;
                result.Add(new TextRevealPart(new TextSpan(start, end - start), secondsVisible / FadeSeconds));
            }
            return result.ToValueList();
        }
    }
}
