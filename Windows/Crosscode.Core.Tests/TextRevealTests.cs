using Xunit;

namespace Crosscode.Core.Tests;

public class TextRevealTests
{
    private const double SecondsPerFrame = 1.0 / 60;

    /// <summary>Moves the reveal on for a while, one picture of the screen at a time. Returns when it ended.</summary>
    private static double Play(ref TextReveal reveal, double start, double seconds)
    {
        double now = start;
        while (now < start + seconds)
        {
            reveal = reveal.Advance(now);
            now += SecondsPerFrame;
        }
        return now;
    }

    [Fact]
    public void AddsTextBitByBit()
    {
        TextReveal reveal = new TextReveal().ChangeLength(200);
        Assert.Equal(0, reveal.VisibleLength);

        double now = Play(ref reveal, start: 100, seconds: 0.2);
        Assert.InRange(reveal.VisibleLength, 21, 119);
        Assert.True(reveal.Parts[^1].Opacity < reveal.Parts[1].Opacity);

        Play(ref reveal, now, seconds: 1);
        Assert.True(reveal.IsFinished);
        Assert.Equal<ValueList<TextRevealPart>>([new TextRevealPart(new TextSpan(0, 200), 1)], reveal.Parts);
    }

    [Fact]
    public void FinishesALongMessageSoon()
    {
        TextReveal reveal = new TextReveal().ChangeLength(50_000);
        Play(ref reveal, start: 0, seconds: 1);
        Assert.False(reveal.IsFinished);
        Play(ref reveal, start: 1, seconds: 1.5);
        Assert.True(reveal.IsFinished);
    }

    [Fact]
    public void DoesNotJumpAfterAPause()
    {
        TextReveal reveal = new TextReveal().ChangeLength(10);
        Play(ref reveal, start: 0, seconds: 2);
        Assert.True(reveal.IsFinished);

        // The agent used a tool for a minute, and then went on with the same message.
        reveal = reveal.ChangeLength(300).Advance(60).Advance(60 + SecondsPerFrame);
        Assert.True(reveal.VisibleLength < 30);
    }

    [Fact]
    public void KeepsWorkingWhenTheTextGetsShorter()
    {
        TextReveal reveal = new TextReveal().ChangeLength(100);
        Play(ref reveal, start: 0, seconds: 0.4);
        reveal = reveal.ChangeLength(5);
        Assert.Equal(5, reveal.VisibleLength);
        Assert.All(reveal.Parts, part => Assert.True(part.Characters.End <= 5));
    }

    [Fact]
    public void ShowsEarlierMessagesRightAway()
    {
        TextReveal reveal = new TextReveal().ShowAll(80);
        Assert.True(reveal.IsFinished);
        Assert.Equal(80, reveal.VisibleLength);
    }
}
