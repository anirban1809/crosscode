/// Decides how much of a message is visible while it appears on screen.
///
/// Agents send their text in pieces: a few words, or a whole message at once. This spreads
/// each piece over a short time, and lets every new character fade in.
public struct TextReveal: Equatable, Sendable {
    /// Characters that are equally visible. An opacity of 1 means fully visible.
    public struct Part: Equatable, Sendable {
        public var characters: Range<Int>
        public var opacity: Double
    }

    /// Characters that became visible at the same moment.
    private struct FadingPart: Equatable {
        var characters: Range<Int>
        var startSeconds: Double
    }

    private static let fadeSeconds = 0.3
    private static let slowestCharactersPerSecond = 60.0
    /// A long piece of text gets more time than a short one, but the user never waits long for the end.
    private static let shortestRevealSeconds = 0.5
    private static let longestRevealSeconds = 2.0
    private static let charactersPerExtraSecond = 2_000.0

    /// The length of the whole text.
    public private(set) var length = 0
    /// Not a whole number, because a slow reveal adds less than one character at a time.
    private var visibleCharacters = 0.0
    private var charactersPerSecond = 0.0
    private var currentSeconds: Double?
    private var fadingParts: [FadingPart] = []

    public init() {}

    public var visibleLength: Int { return Int(visibleCharacters) }

    public var isFinished: Bool { return visibleLength == length && fadingParts.isEmpty }

    /// The characters before this one don't change any more.
    public var settledLength: Int {
        guard let firstFadingPart = fadingParts.first else {
            return visibleLength
        }
        return min(firstFadingPart.characters.lowerBound, visibleLength)
    }

    /// Shows a text right away.
    public mutating func showAll(length newLength: Int) {
        length = newLength
        visibleCharacters = Double(newLength)
        fadingParts = []
        currentSeconds = nil
    }

    /// The text changed. What was visible stays visible, and the rest follows bit by bit.
    public mutating func changeLength(to newLength: Int) {
        if isFinished {
            // Time went by without anything to show. The next step must not count that time.
            currentSeconds = nil
        }
        length = newLength
        // Formatting can make a text shorter: "**bold" becomes "bold" once its end arrives.
        visibleCharacters = min(visibleCharacters, Double(newLength))

        let waitingCharacters = Double(newLength) - visibleCharacters
        let wantedSeconds = Self.shortestRevealSeconds + waitingCharacters / Self.charactersPerExtraSecond
        let revealSeconds = min(wantedSeconds, Self.longestRevealSeconds)
        charactersPerSecond = max(waitingCharacters / revealSeconds, Self.slowestCharactersPerSecond)
    }

    /// Moves on to a new moment. Call this for every picture that the screen shows.
    public mutating func advance(to newSeconds: Double) {
        let secondsSinceLastStep = newSeconds - (currentSeconds ?? newSeconds)
        currentSeconds = newSeconds
        fadingParts.removeAll { newSeconds - $0.startSeconds >= Self.fadeSeconds }

        let lengthBefore = visibleLength
        visibleCharacters = min(visibleCharacters + charactersPerSecond * secondsSinceLastStep, Double(length))
        if visibleLength > lengthBefore {
            fadingParts.append(FadingPart(characters: lengthBefore..<visibleLength, startSeconds: newSeconds))
        }
    }

    /// The visible characters from start to end. The newest ones are the most see-through.
    public var parts: [Part] {
        var result = [Part(characters: 0..<settledLength, opacity: 1)]
        for fadingPart in fadingParts {
            // The text can have become shorter since this part appeared.
            let characters = fadingPart.characters.clamped(to: 0..<visibleLength)
            let secondsVisible = (currentSeconds ?? fadingPart.startSeconds) - fadingPart.startSeconds
            result.append(Part(characters: characters, opacity: secondsVisible / Self.fadeSeconds))
        }
        return result
    }
}
