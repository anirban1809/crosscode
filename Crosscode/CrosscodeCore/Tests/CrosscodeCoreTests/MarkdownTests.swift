import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct MarkdownTests {
    private func plainText(_ text: AttributedString) -> String {
        return String(text.characters)
    }

    @Test func readsHeadingsParagraphsAndLines() {
        let blocks = MarkdownReader.blocks(in: "## Next steps\n\nOne `two`\nthree\n\n---\n\nEnd")
        #expect(blocks.map(\.kind) == [.heading(level: 2), .paragraph, .line, .paragraph])
        #expect(plainText(blocks[0].text) == "Next steps")
        // A new line in the message stays a new line.
        #expect(plainText(blocks[1].text) == "One two\(MarkdownReader.lineBreak)three")
    }

    @Test func readsTables() throws {
        let blocks = MarkdownReader.blocks(in: """
            It has two folders:

            | Folder | Contents |
            |---|--:|
            | `backend/` | API \\| workers |
            | | one<br>two |
            """)
        #expect(blocks.count == 2)
        guard case .table(let table) = blocks[1].kind else {
            Issue.record("The table was not found.")
            return
        }
        #expect(table.alignments == [.left, .right])
        #expect(table.rows.map { $0.map(plainText) } == [
            ["Folder", "Contents"],
            ["backend/", "API | workers"],
            ["", "one\(MarkdownReader.lineBreak)two"]
        ])
    }

    @Test func readsListsInsideLists() {
        let blocks = MarkdownReader.blocks(in: """
            3. three

               more about three
               - inside
            4. four
            - [ ] open
            - [x] done
            """)
        #expect(blocks.map { plainText($0.text) } == ["three", "more about three", "inside", "four", "open", "done"])
        #expect(blocks.map(\.listMarker) == ["3.", nil, "\u{2022}", "4.", "\u{2610}", "\u{2611}"])
        #expect(blocks.map(\.listDepth) == [1, 1, 2, 1, 1, 1])
    }

    @Test func readsQuotesAndCode() {
        let blocks = MarkdownReader.blocks(in: "> one\n>\n> ```go\n> a\n>\n> b\n> ```\n\n> two\n\nafter")
        #expect(blocks.map(\.kind) == [.paragraph, .code(language: "go"), .paragraph, .paragraph])
        #expect(plainText(blocks[1].text) == "a\n\nb")
        #expect(blocks[0].quoteIDs == blocks[1].quoteIDs)
        #expect(blocks[0].quoteIDs != blocks[2].quoteIDs)
        #expect(blocks[3].quoteIDs.isEmpty)
    }

    /// While an agent is still writing, its last code block has no end yet.
    @Test func readsUnfinishedCode() {
        let blocks = MarkdownReader.blocks(in: "Run:\n```sh\nmake")
        #expect(blocks.map(\.kind) == [.paragraph, .code(language: "sh")])
        #expect(plainText(blocks[1].text) == "make")
    }

    @Test func keepsHTMLVisible() {
        let blocks = MarkdownReader.blocks(in: "Use <b>this</b>\n\n<div>\nhello\n</div>")
        let allText = blocks.map { plainText($0.text) }.joined(separator: "\n")
        #expect(allText.contains("<b>this</b>"))
        #expect(allText.contains("<div>"))
        #expect(allText.contains("hello"))
    }

    @Test func quotesSelectedText() throws {
        let quote = QuotedText("First line\n\nSecond   line")
        #expect(quote.explanationForAgent
            == "The user selected this part of the conversation:\n\n> First line\n>\n> Second   line")
        #expect(quote.excerpt(maxCharacters: 100) == "First line Second line")
        #expect(quote.excerpt(maxCharacters: 11) == "First line\u{2026}")

        let handedOffQuote = QuotedText("First line", sourceTitle: "Fix login")
        #expect(handedOffQuote.explanationForAgent.contains("another conversation, called \"Fix login\""))
        #expect(handedOffQuote.explanationForAgent.hasSuffix("\n\n> First line"))

        let items = [ChatItem(.quote(quote)), ChatItem(.user("Why?"))]
        #expect(items.transcript(maxCharacters: 1_000).contains("> First line"))
        let saved = try JSONEncoder().encode(items)
        #expect(try JSONDecoder().decode([ChatItem].self, from: saved) == items)
    }
}
