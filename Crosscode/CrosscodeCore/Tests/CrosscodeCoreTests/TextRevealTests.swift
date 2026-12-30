import Testing
@testable import CrosscodeCore

@Suite struct TextRevealTests {
    private let secondsPerFrame = 1.0 / 60

    /// Moves the reveal on for a while, one picture of the screen at a time.
    private func play(_ reveal: inout TextReveal, from start: Double, seconds: Double) -> Double {
        var now = start
        while now < start + seconds {
            reveal.advance(to: now)
            now += secondsPerFrame
        }
        return now
    }

    @Test func addsTextBitByBit() {
        var reveal = TextReveal()
        reveal.changeLength(to: 200)
        #expect(reveal.visibleLength == 0)

        let now = play(&reveal, from: 100, seconds: 0.2)
        #expect(reveal.visibleLength > 20)
        #expect(reveal.visibleLength < 120)
        #expect(reveal.parts.last!.opacity < reveal.parts[1].opacity)

        _ = play(&reveal, from: now, seconds: 1)
        #expect(reveal.isFinished)
        #expect(reveal.parts == [TextReveal.Part(characters: 0..<200, opacity: 1)])
    }

    @Test func finishesALongMessageSoon() {
        var reveal = TextReveal()
        reveal.changeLength(to: 50_000)
        _ = play(&reveal, from: 0, seconds: 1)
        #expect(!reveal.isFinished)
        _ = play(&reveal, from: 1, seconds: 1.5)
        #expect(reveal.isFinished)
    }

    @Test func doesNotJumpAfterAPause() {
        var reveal = TextReveal()
        reveal.changeLength(to: 10)
        _ = play(&reveal, from: 0, seconds: 2)
        #expect(reveal.isFinished)

        // The agent used a tool for a minute, and then went on with the same message.
        reveal.changeLength(to: 300)
        reveal.advance(to: 60)
        reveal.advance(to: 60 + secondsPerFrame)
        #expect(reveal.visibleLength < 30)
    }

    @Test func keepsWorkingWhenTheTextGetsShorter() {
        var reveal = TextReveal()
        reveal.changeLength(to: 100)
        _ = play(&reveal, from: 0, seconds: 0.4)
        reveal.changeLength(to: 5)
        #expect(reveal.visibleLength == 5)
        for part in reveal.parts {
            #expect(part.characters.upperBound <= 5)
        }
    }

    @Test func showsEarlierMessagesRightAway() {
        var reveal = TextReveal()
        reveal.showAll(length: 80)
        #expect(reveal.isFinished)
        #expect(reveal.visibleLength == 80)
    }
}
