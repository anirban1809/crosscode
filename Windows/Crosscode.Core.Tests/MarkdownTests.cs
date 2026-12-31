using System.Text.Json;
using Xunit;

namespace Crosscode.Core.Tests;

public class MarkdownTests
{
    private const string LineBreak = MarkdownReader.LineBreak;

    private static ValueList<MarkdownBlockKind> KindsOf(ValueList<MarkdownBlock> blocks)
    {
        return blocks.Select(block => block.Kind).ToValueList();
    }

    private static ValueList<string> TextsOf(ValueList<MarkdownBlock> blocks)
    {
        return blocks.Select(block => block.Text.PlainText).ToValueList();
    }

    /// <summary>The runs of a text that is one paragraph.</summary>
    private static ValueList<TextRun> RunsOf(string text)
    {
        MarkdownBlock block = Assert.Single(MarkdownReader.BlocksIn(text));
        return block.Text.Runs;
    }

    [Fact]
    public void ReadsHeadingsParagraphsAndLines()
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn("## Next steps\n\nOne `two`\nthree\n\n---\n\nEnd");
        Assert.Equal<ValueList<MarkdownBlockKind>>(
            [
                new MarkdownBlockKind.Heading(2), new MarkdownBlockKind.Paragraph(),
                new MarkdownBlockKind.Line(), new MarkdownBlockKind.Paragraph()
            ],
            KindsOf(blocks));
        Assert.Equal("Next steps", blocks[0].Text.PlainText);
        // A new line in the message stays a new line.
        Assert.Equal($"One two{LineBreak}three", blocks[1].Text.PlainText);
    }

    [Fact]
    public void ReadsTables()
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn("""
            It has two folders:

            | Folder | Contents |
            |---|--:|
            | `backend/` | API \| workers |
            | | one<br>two |
            """);
        Assert.Equal(2, blocks.Count);
        MarkdownTable table = Assert.IsType<MarkdownBlockKind.Table>(blocks[1].Kind).Content;
        Assert.Equal<ValueList<MarkdownTableAlignment>>(
            [MarkdownTableAlignment.Left, MarkdownTableAlignment.Right], table.Alignments);
        Assert.Equal(["Folder", "Contents"], table.Rows[0].Select(cell => cell.PlainText));
        Assert.Equal(["backend/", "API | workers"], table.Rows[1].Select(cell => cell.PlainText));
        Assert.Equal(["", $"one{LineBreak}two"], table.Rows[2].Select(cell => cell.PlainText));
        Assert.Equal(3, table.Rows.Count);
    }

    [Fact]
    public void ReadsListsInsideLists()
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn("""
            3. three

               more about three
               - inside
            4. four
            - [ ] open
            - [x] done
            """);
        Assert.Equal<ValueList<string>>(
            ["three", "more about three", "inside", "four", "open", "done"], TextsOf(blocks));
        Assert.Equal(["3.", null, "\u2022", "4.", "\u2610", "\u2611"], blocks.Select(block => block.ListMarker));
        Assert.Equal([1, 1, 2, 1, 1, 1], blocks.Select(block => block.ListDepth));
    }

    [Fact]
    public void ReadsQuotesAndCode()
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn(
            "> one\n>\n> ```go\n> a\n>\n> b\n> ```\n\n> two\n\nafter");
        Assert.Equal<ValueList<MarkdownBlockKind>>(
            [
                new MarkdownBlockKind.Paragraph(), new MarkdownBlockKind.Code("go"),
                new MarkdownBlockKind.Paragraph(), new MarkdownBlockKind.Paragraph()
            ],
            KindsOf(blocks));
        Assert.Equal("a\n\nb", blocks[1].Text.PlainText);
        Assert.Equal(blocks[0].QuoteIds, blocks[1].QuoteIds);
        Assert.NotEqual(blocks[0].QuoteIds, blocks[2].QuoteIds);
        Assert.Empty(blocks[3].QuoteIds);
    }

    /// <summary>While an agent is still writing, its last code block has no end yet.</summary>
    [Fact]
    public void ReadsUnfinishedCode()
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn("Run:\n```sh\nmake");
        Assert.Equal<ValueList<MarkdownBlockKind>>(
            [new MarkdownBlockKind.Paragraph(), new MarkdownBlockKind.Code("sh")], KindsOf(blocks));
        Assert.Equal("make", blocks[1].Text.PlainText);
        // There is nothing to show yet.
        Assert.Single(MarkdownReader.BlocksIn("Run:\n```sh\n"));
    }

    [Fact]
    public void KeepsHtmlVisible()
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn("Use <b>this</b>\n\n<div>\nhello\n</div>");
        string allText = string.Join("\n", TextsOf(blocks));
        Assert.Contains("<b>this</b>", allText);
        Assert.Contains("<div>", allText);
        Assert.Contains("hello", allText);
    }

    [Fact]
    public void QuotesSelectedText()
    {
        var quote = new QuotedText("First line\n\nSecond   line");
        Assert.Equal(
            "The user selected this part of the conversation:\n\n> First line\n>\n> Second   line",
            quote.ExplanationForAgent);
        Assert.Equal("First line Second line", quote.Excerpt(maxCharacters: 100));
        Assert.Equal("First line\u2026", quote.Excerpt(maxCharacters: 11));

        var handedOffQuote = new QuotedText("First line", "Fix login");
        Assert.Contains("another conversation, called \"Fix login\"", handedOffQuote.ExplanationForAgent);
        Assert.EndsWith("\n\n> First line", handedOffQuote.ExplanationForAgent);

        ValueList<ChatItem> items = [
            new ChatItem(new ChatItemContent.Quote(quote)), new ChatItem(new ChatItemContent.User("Why?"))
        ];
        Assert.Contains("> First line", items.Transcript(maxCharacters: 1_000));
        string saved = JsonSerializer.Serialize(items, Json.Options);
        Assert.Equal(items, JsonSerializer.Deserialize<ValueList<ChatItem>>(saved, Json.Options));
    }

    // MARK: What macOS does by itself on the Mac. The expected results were compared with it.

    [Fact]
    public void ReadsBoldItalicAndCode()
    {
        Assert.Equal<ValueList<TextRun>>(
            [
                new TextRun("a") { IsBold = true }, new TextRun(" "), new TextRun("b") { IsItalic = true },
                new TextRun(" "), new TextRun("c") { IsBold = true, IsItalic = true }, new TextRun(" some_long_name "),
                new TextRun("x`*y*") { IsCode = true }, new TextRun(" "), new TextRun("old") { IsStruckThrough = true }
            ],
            RunsOf("**a** _b_ ***c*** some_long_name `` x`*y* `` ~~old~~"));
        // Marks without a partner, and marks that are protected, stay visible.
        Assert.Equal<ValueList<TextRun>>(
            [new TextRun("**bold 2 * 3 *a* `x & \u00A9")], RunsOf("**bold 2 * 3 \\*a\\* `x &amp; &copy;"));
        Assert.Equal<ValueList<TextRun>>(
            [
                new TextRun("a "), new TextRun("b ") { IsBold = true },
                new TextRun("c") { IsBold = true, IsItalic = true }
            ],
            RunsOf("a **b *c***"));
    }

    [Fact]
    public void ReadsLinks()
    {
        Assert.Equal<ValueList<TextRun>>(
            [new TextRun("See "), new TextRun("the docs") { Link = "https://x.com/a_(b)" }, new TextRun(".")],
            RunsOf("See [the docs](https://x.com/a_(b) \"Title\")."));
        Assert.Equal<ValueList<TextRun>>(
            [
                new TextRun("https://x.com/a?b=c") { Link = "https://x.com/a?b=c" }, new TextRun(", ("),
                new TextRun("www.x.com") { Link = "http://www.x.com" }, new TextRun(") "),
                new TextRun("me@x.org") { Link = "mailto:me@x.org" }, new TextRun(" "),
                new TextRun("https://y.com") { Link = "https://y.com" }
            ],
            RunsOf("https://x.com/a?b=c, (www.x.com) me@x.org <https://y.com>"));
        // The address can be at the end of the message.
        Assert.Equal<ValueList<TextRun>>(
            [new TextRun("One") { Link = "https://x.com" }, new TextRun(" [two]")],
            RunsOf("[One][1] [two]\n\n[1]: https://x.com 'Title'"));
        Assert.Equal<ValueList<TextRun>>(
            [new TextRun("Build") { Link = "https://x.com" }], RunsOf("[![Build](badge.svg)](https://x.com)"));
        Assert.Equal<ValueList<TextRun>>([new TextRun("[a] (b) [c](d")], RunsOf("[a] (b) [c](d"));
    }

    [Fact]
    public void KeepsWindowsPaths()
    {
        Assert.Equal<ValueList<TextRun>>(
            [new TextRun(@"It is in C:\Users\me\.codex\config.toml, not in *here*.")],
            RunsOf(@"It is in C:\Users\me\.codex\config.toml, not in \*here\*."));
        Assert.Equal<ValueList<TextRun>>(
            [new TextRun("app.ts") { Link = @"C:\work\.app\app.ts:12" }], RunsOf(@"[app.ts](C:\work\.app\app.ts:12)"));
    }

    [Fact]
    public void ReadsOtherKindsOfBlocks()
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn(
            "Title\n===\ntext\n1986. was a year\n- a\n\n      code\n\nend\n\n\tmore code\n");
        Assert.Equal<ValueList<string>>(
            ["Title", $"text{LineBreak}1986. was a year", "a", "code", "end", "more code"], TextsOf(blocks));
        Assert.Equal(new MarkdownBlockKind.Heading(1), blocks[0].Kind);
        Assert.Equal(new MarkdownBlockKind.Code(""), blocks[3].Kind);
        Assert.Equal(1, blocks[3].ListDepth);
        Assert.Equal(new MarkdownBlockKind.Code(""), blocks[5].Kind);
    }

    [Fact]
    public void ReadsWindowsLineEnds()
    {
        const string text = "# One\n\n- two\n- three\n\n```\nfour\n```\n";
        Assert.Equal(MarkdownReader.BlocksIn(text), MarkdownReader.BlocksIn(text.Replace("\n", "\r\n")));
    }

    /// <summary>A message can come from anywhere, so it must never stop the app.</summary>
    [Theory]
    [InlineData("[")]
    [InlineData("*a_ ")]
    [InlineData("> ")]
    [InlineData("- ")]
    [InlineData("<!-- ")]
    [InlineData("`a``")]
    [InlineData("|a|\n|-|\n")]
    [InlineData("[a]: b\n===\n")]
    public void SurvivesStrangeMessages(string part)
    {
        MarkdownReader.BlocksIn(string.Concat(Enumerable.Repeat(part, 2_000)));
    }
}
