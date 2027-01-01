import AppKit
import CrosscodeCore
import SwiftUI

/// Shows a message with its formatting. The user can select any part of it.
struct MarkdownText: View {
    private let text: String
    private let fixedTextSize: Double?
    private let isAsNarrowAsText: Bool
    private let isAnimated: Bool
    private let selection: Selection?
    private let fileLinks: FileLinks?
    /// Where the options for the selected text are. Nil when nothing is selected.
    @State private var selectionBarPlace: CGPoint?
    @AppStorage(AppSettings.chatTextSize) private var chatTextSize = AppSettings.standardChatTextSize

    /// For messages where the app wants to know what the user selected.
    struct Selection {
        /// The selected characters. It is empty when nothing is selected.
        var ranges: [NSRange]
        /// Gets the new ranges, and the text in them.
        var onChange: ([NSRange], String) -> Void
        /// Makes the user's next message about the selected text.
        var onAdd: () -> Void
        /// Starts a new chat about the selected text.
        var onHandOff: () -> Void
    }

    /// For messages where the names of files are links.
    struct FileLinks {
        var names: FileNames
        var onOpen: (FileLink) -> Void
    }

    /// Without a text size, it follows the setting for chats.
    /// When it is animated, new text appears bit by bit.
    init(
        _ text: String, textSize: Double? = nil, isAsNarrowAsText: Bool = false, isAnimated: Bool = false,
        selection: Selection? = nil, fileLinks: FileLinks? = nil
    ) {
        self.text = text
        self.fixedTextSize = textSize
        self.isAsNarrowAsText = isAsNarrowAsText
        self.isAnimated = isAnimated
        self.selection = selection
        self.fileLinks = fileLinks
    }

    var body: some View {
        MarkdownTextArea(
            text: text, textSize: fixedTextSize ?? chatTextSize, colorScheme: ChosenColorScheme.shared.scheme,
            isAsNarrowAsText: isAsNarrowAsText, isAnimated: isAnimated, selection: selection, fileLinks: fileLinks,
            onMoveSelectionBar: { selectionBarPlace = $0 }
        )
        .overlay(alignment: .topLeading) {
            if let selection, let selectionBarPlace {
                SelectionBar(onAdd: selection.onAdd, onHandOff: selection.onHandOff)
                    .offset(x: selectionBarPlace.x, y: selectionBarPlace.y)
            }
        }
        // Lines up the text itself with what is above and below it.
        .padding(.horizontal, -MarkdownTextView.sideSpace)
    }
}

private struct MarkdownTextArea: NSViewRepresentable {
    var text: String
    var textSize: Double
    var colorScheme: AppColorScheme
    var isAsNarrowAsText: Bool
    var isAnimated: Bool
    var selection: MarkdownText.Selection?
    var fileLinks: MarkdownText.FileLinks?
    var onMoveSelectionBar: (CGPoint?) -> Void

    func makeNSView(context: Context) -> MarkdownTextView {
        return MarkdownTextView.make()
    }

    func updateNSView(_ view: MarkdownTextView, context: Context) {
        view.onSelect = selection?.onChange
        view.onMoveSelectionBar = selection == nil ? nil : onMoveSelectionBar
        view.isAnimated = isAnimated
        view.onOpenFile = fileLinks?.onOpen
        view.show(text, textSize: textSize, colorScheme: colorScheme, fileNames: fileLinks?.names)
        if let selection {
            view.showSelection(selection.ranges)
        }
    }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView: MarkdownTextView, context: Context) -> CGSize? {
        var width = Layout.columnWidth
        if let proposedWidth = proposal.width, proposedWidth.isFinite {
            width = proposedWidth
        }
        let textArea = nsView.sizeOfText(forWidth: width)
        return CGSize(width: isAsNarrowAsText ? textArea.width : width, height: textArea.height)
    }
}

/// The text of one message. It can be selected and copied, but not changed.
final class MarkdownTextView: NSTextView, NSTextViewDelegate {
    /// Room for the background of `code` at the start of a line.
    static let sideSpace: CGFloat = 4

    var onSelect: (([NSRange], String) -> Void)?
    /// Gets the top left corner of the options for the selected text, or nil to hide them.
    var onMoveSelectionBar: ((CGPoint?) -> Void)?
    private var selectionBarPlace: CGPoint?
    /// Called when the user clicks the name of a file.
    var onOpenFile: ((FileLink) -> Void)?
    var isAnimated = false

    private var latestText = ""
    private var latestTextSize = 0.0
    private var latestColorScheme = AppColorScheme.crosscode
    private var latestFileNames: FileNames?
    private var shownText: String?
    private var shownTextSize = 0.0
    private var shownColorScheme = AppColorScheme.crosscode
    private var shownFileNames: FileNames?
    /// True while the user drags to select. The text must stay the same until they let go.
    private var isMouseDown = false
    /// True while the app changes the text or the selection, so that it isn't reported as the user's.
    private var isUpdating = false
    /// Measuring a long message takes a while, and SwiftUI asks for the same widths many times.
    private var measuredSizes: [CGFloat: CGSize] = [:]
    /// Which part of the text is visible while it appears bit by bit.
    private var reveal = TextReveal()
    /// Calls this view for every picture that the screen shows, until all text is visible.
    private var screenTimer: CADisplayLink?

    static func make() -> MarkdownTextView {
        let storage = NSTextStorage()
        let layoutManager = MarkdownLayoutManager()
        storage.addLayoutManager(layoutManager)
        let container = NSTextContainer(size: NSSize(width: 0, height: CGFloat.greatestFiniteMagnitude))
        container.widthTracksTextView = true
        container.lineFragmentPadding = 0
        layoutManager.addTextContainer(container)

        let textView = MarkdownTextView(frame: .zero, textContainer: container)
        textView.isEditable = false
        textView.isSelectable = true
        textView.drawsBackground = false
        textView.isVerticallyResizable = false
        textView.isHorizontallyResizable = false
        textView.textContainerInset = NSSize(width: sideSpace, height: 0)
        // Without a text color here, selected text keeps its own colors.
        textView.selectedTextAttributes = [.backgroundColor: NSColor.selectedTextBackgroundColor]
        textView.delegate = textView
        return textView
    }

    // MARK: Text

    func show(_ text: String, textSize: Double, colorScheme: AppColorScheme, fileNames: FileNames?) {
        latestText = text
        latestTextSize = textSize
        latestColorScheme = colorScheme
        latestFileNames = fileNames
        showLatestText()
    }

    private func showLatestText() {
        let hasSameLook = shownTextSize == latestTextSize && shownColorScheme == latestColorScheme
        let isUpToDate = shownText == latestText && hasSameLook && shownFileNames == latestFileNames
        if isUpToDate || isMouseDown {
            return
        }
        // New text clears the selection. While an agent is still writing, the start stays the same.
        let ranges = selectedRanges.map(\.rangeValue)
        shownText = latestText
        shownTextSize = latestTextSize
        shownColorScheme = latestColorScheme
        shownFileNames = latestFileNames
        linkTextAttributes = [
            .foregroundColor: NSColor(Theme.link),
            .cursor: NSCursor.pointingHand
        ]
        isUpdating = true
        textStorage?.setAttributedString(
            MarkdownFormatter.format(latestText, textSize: latestTextSize, fileNames: latestFileNames))
        isUpdating = false
        updateReveal()
        measuredSizes = [:]
        invalidateIntrinsicContentSize()
        showSelection(ranges)
    }

    // MARK: Links

    /// Opens files in the app. Returning false lets macOS open other links in the browser.
    func textView(_ textView: NSTextView, clickedOnLink link: Any, at characterIndex: Int) -> Bool {
        let fileLink = textStorage?.attribute(.fileLink, at: characterIndex, effectiveRange: nil) as? FileLink
        guard let fileLink else {
            return false
        }
        onOpenFile?(fileLink)
        return true
    }

    // MARK: Text that appears bit by bit

    private func updateReveal() {
        let length = textStorage?.length ?? 0
        if isAnimated && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            reveal.changeLength(to: length)
        } else {
            reveal.showAll(length: length)
        }
        applyReveal()
    }

    private func applyReveal() {
        let isRevealing = !reveal.isFinished
        (layoutManager as? MarkdownLayoutManager)?.visibleParts = isRevealing ? reveal.parts : nil
        // The background of a code block is as tall as all of its lines, also those that are not visible yet.
        clipsToBounds = isRevealing

        if isRevealing && window != nil {
            startScreenTimer()
        } else {
            stopScreenTimer()
        }
    }

    private func startScreenTimer() {
        if screenTimer != nil {
            return
        }
        let timer = displayLink(target: self, selector: #selector(showMoreText))
        // Also runs while the user scrolls or selects text.
        timer.add(to: .main, forMode: .common)
        screenTimer = timer
    }

    private func stopScreenTimer() {
        screenTimer?.invalidate()
        screenTimer = nil
    }

    /// The timer keeps this view alive, so it must stop when the view goes away.
    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        applyReveal()
    }

    @objc private func showMoreText(_ timer: CADisplayLink) {
        let firstChangingCharacter = reveal.settledLength
        let heightBefore = visibleTextHeight()
        reveal.advance(to: timer.targetTimestamp)
        applyReveal()
        if visibleTextHeight() != heightBefore {
            measuredSizes = [:]
            invalidateIntrinsicContentSize()
        }
        redraw(fromCharacter: firstChangingCharacter)
    }

    /// Leaves out the lines above, because drawing a long message again and again takes a lot of work.
    private func redraw(fromCharacter character: Int) {
        guard let layoutManager, let textStorage, character < textStorage.length else {
            needsDisplay = true
            return
        }
        let glyph = layoutManager.glyphIndexForCharacter(at: character)
        let top = layoutManager.lineFragmentRect(forGlyphAt: glyph, effectiveRange: nil).minY
        setNeedsDisplay(NSRect(x: 0, y: top, width: bounds.width, height: max(bounds.height - top, 0)))
    }

    /// The height of the lines that are visible so far. There is always room for the first line.
    private func visibleTextHeight() -> CGFloat {
        guard let textContainer, let layoutManager else {
            return 0
        }
        let fullHeight = layoutManager.usedRect(for: textContainer).maxY
        if reveal.visibleLength == reveal.length {
            return fullHeight
        }
        let characters = NSRange(location: 0, length: max(reveal.visibleLength, 1))
        let glyphs = layoutManager.glyphRange(forCharacterRange: characters, actualCharacterRange: nil)
        return min(layoutManager.boundingRect(forGlyphRange: glyphs, in: textContainer).maxY, fullHeight)
    }

    // MARK: Size

    func sizeOfText(forWidth width: CGFloat) -> CGSize {
        if let size = measuredSizes[width] {
            return size
        }
        guard let textContainer, let layoutManager else {
            return .zero
        }
        let currentSize = textContainer.size
        let textWidth = max(width - 2 * Self.sideSpace, 1)
        if currentSize.width != textWidth {
            textContainer.size = NSSize(width: textWidth, height: currentSize.height)
        }
        layoutManager.ensureLayout(for: textContainer)
        let usedArea = layoutManager.usedRect(for: textContainer)
        let visibleHeight = visibleTextHeight()
        if currentSize.width != textWidth {
            textContainer.size = currentSize
        }
        // One extra point, because rounding could otherwise push the last word to a new line.
        let neededWidth = usedArea.maxX.rounded(.up) + 1 + 2 * Self.sideSpace
        let size = CGSize(width: min(neededWidth, width), height: visibleHeight.rounded(.up))
        measuredSizes[width] = size
        return size
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        needsDisplay = true
    }

    // MARK: Selection

    func showSelection(_ ranges: [NSRange]) {
        if isMouseDown {
            return
        }
        let textLength = textStorage?.length ?? 0
        var newRanges: [NSValue] = []
        for range in ranges {
            let visibleRange = NSIntersectionRange(range, NSRange(location: 0, length: textLength))
            if visibleRange.length > 0 {
                newRanges.append(NSValue(range: visibleRange))
            }
        }
        if newRanges.isEmpty {
            newRanges = [NSValue(range: NSRange(location: 0, length: 0))]
        }
        if newRanges != selectedRanges {
            isUpdating = true
            selectedRanges = newRanges
            isUpdating = false
        }
        placeSelectionBar()
    }

    override func mouseDown(with event: NSEvent) {
        isMouseDown = true
        // The options would be in the way while the user selects something else.
        moveSelectionBar(to: nil)
        // This only returns when the user lets go of the mouse.
        super.mouseDown(with: event)
        isMouseDown = false
        reportSelection()
        showLatestText()
    }

    /// Also called for selections that the user makes with the keyboard.
    func textViewDidChangeSelection(_ notification: Notification) {
        if !isUpdating && !isMouseDown {
            reportSelection()
        }
    }

    private func reportSelection() {
        let ranges = selectedRanges.map(\.rangeValue).filter { $0.length > 0 }
        onSelect?(ranges, plainText(in: ranges))
        placeSelectionBar()
    }

    /// The text gets other line breaks when its width changes, so the selection moves.
    override func setFrameSize(_ newSize: NSSize) {
        super.setFrameSize(newSize)
        placeSelectionBar()
    }

    // MARK: Options for the selected text

    private func placeSelectionBar() {
        if onMoveSelectionBar == nil || isMouseDown {
            return
        }
        let ranges = selectedRanges.map(\.rangeValue)
        let hasText = !plainText(in: ranges).trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        guard hasText, let firstRange = ranges.first, let lastRange = ranges.last else {
            moveSelectionBar(to: nil)
            return
        }
        let firstLine = areaOfLine(withCharacter: firstRange.location, in: firstRange)
        let lastLine = areaOfLine(withCharacter: NSMaxRange(lastRange) - 1, in: lastRange)
        moveSelectionBar(to: SelectionBar.place(
            firstLine: firstLine, lastLine: lastLine, visibleArea: visibleAreaOfChat()))
    }

    /// The selected part of one line.
    private func areaOfLine(withCharacter character: Int, in range: NSRange) -> CGRect {
        guard let layoutManager, let textContainer else {
            return .zero
        }
        var glyphsInLine = NSRange()
        let glyph = layoutManager.glyphIndexForCharacter(at: character)
        layoutManager.lineFragmentRect(forGlyphAt: glyph, effectiveRange: &glyphsInLine)
        let selectedGlyphs = layoutManager.glyphRange(forCharacterRange: range, actualCharacterRange: nil)
        let area = layoutManager.boundingRect(
            forGlyphRange: NSIntersectionRange(glyphsInLine, selectedGlyphs), in: textContainer)
        return area.offsetBy(dx: textContainerOrigin.x, dy: textContainerOrigin.y)
    }

    /// The part of the chat that is on screen. It also has the space around this message.
    private func visibleAreaOfChat() -> CGRect {
        guard let chat = enclosingScrollView?.contentView else {
            return visibleRect
        }
        return convert(chat.bounds, from: chat)
    }

    private func moveSelectionBar(to place: CGPoint?) {
        if place == selectionBarPlace {
            return
        }
        selectionBarPlace = place
        // SwiftUI may be in the middle of an update, and then it can't take a new place.
        DispatchQueue.main.async { [weak self] in
            self?.onMoveSelectionBar?(place)
        }
    }

    /// Otherwise dragging near the top could move the whole window.
    override var mouseDownCanMoveWindow: Bool { return false }

    // MARK: Copying

    /// Without this, the light text of the dark theme would be copied with its color.
    override var writablePasteboardTypes: [NSPasteboard.PasteboardType] { return [.string] }

    override func writeSelection(to pasteboard: NSPasteboard, type: NSPasteboard.PasteboardType) -> Bool {
        if type != .string {
            return false
        }
        return pasteboard.setString(plainText(in: selectedRanges.map(\.rangeValue)), forType: .string)
    }

    private func plainText(in ranges: [NSRange]) -> String {
        guard let textStorage else {
            return ""
        }
        var parts: [String] = []
        for range in ranges {
            var part = ""
            textStorage.enumerateAttribute(.copiedText, in: range) { copiedText, pieceRange, _ in
                if let copiedText = copiedText as? String {
                    part += copiedText
                } else {
                    part += textStorage.attributedSubstring(from: pieceRange).string
                }
            }
            parts.append(part.replacingOccurrences(of: MarkdownReader.lineBreak, with: "\n"))
        }
        return parts.joined(separator: "\n")
    }
}

/// Draws the rounded background of `code` inside a line, and text that is still appearing.
final class MarkdownLayoutManager: NSLayoutManager {
    /// How much wider the background is than the code, on each side.
    static let spaceBesideCode: CGFloat = 3
    private let cornerRadius: CGFloat = 5
    private let spaceAboveAndBelow: CGFloat = 2

    /// Set while text appears bit by bit. Nil means that all of it is visible.
    var visibleParts: [TextReveal.Part]?

    override func drawGlyphs(forGlyphRange glyphsToShow: NSRange, at origin: NSPoint) {
        guard let visibleParts, let context = NSGraphicsContext.current?.cgContext else {
            super.drawGlyphs(forGlyphRange: glyphsToShow, at: origin)
            return
        }
        for part in visibleParts {
            let glyphs = NSIntersectionRange(glyphsToShow, glyphRange(of: part.characters))
            if glyphs.length == 0 {
                continue
            }
            context.saveGState()
            context.setAlpha(part.opacity)
            super.drawGlyphs(forGlyphRange: glyphs, at: origin)
            context.restoreGState()
        }
    }

    private func glyphRange(of characters: Range<Int>) -> NSRange {
        return glyphRange(forCharacterRange: NSRange(characters), actualCharacterRange: nil)
    }

    override func drawBackground(forGlyphRange allGlyphs: NSRange, at origin: NSPoint) {
        var glyphsToShow = allGlyphs
        if let lastPart = visibleParts?.last {
            glyphsToShow = NSIntersectionRange(allGlyphs, glyphRange(of: 0..<lastPart.characters.upperBound))
            if glyphsToShow.length == 0 {
                return
            }
        }
        if let textStorage {
            let characters = characterRange(forGlyphRange: glyphsToShow, actualGlyphRange: nil)
            textStorage.enumerateAttribute(.inlineCode, in: characters) { isCode, range, _ in
                if isCode != nil {
                    drawCodeBackground(range, at: origin)
                }
            }
        }
        // The selection comes after this, so that it stays visible on top of the code.
        super.drawBackground(forGlyphRange: glyphsToShow, at: origin)
    }

    private func drawCodeBackground(_ characters: NSRange, at origin: NSPoint) {
        guard let font = textStorage?.attribute(.font, at: characters.location, effectiveRange: nil) as? NSFont else {
            return
        }
        let glyphs = glyphRange(forCharacterRange: characters, actualCharacterRange: nil)
        NSColor(Theme.bubble).setFill()
        // Code can continue on the next line. Each line gets its own background.
        enumerateLineFragments(forGlyphRange: glyphs) { lineArea, _, container, lineGlyphs, _ in
            let glyphsInLine = NSIntersectionRange(glyphs, lineGlyphs)
            if glyphsInLine.length == 0 {
                return
            }
            let textArea = self.boundingRect(forGlyphRange: glyphsInLine, in: container)
            let baseline = lineArea.minY + self.location(forGlyphAt: glyphsInLine.location).y
            let top = baseline - font.ascender - self.spaceAboveAndBelow
            let bottom = baseline - font.descender + self.spaceAboveAndBelow
            // The last character already has the space after it.
            let left = textArea.minX - Self.spaceBesideCode
            let background = NSRect(
                x: origin.x + left, y: origin.y + top, width: textArea.maxX - left, height: bottom - top)
            NSBezierPath(roundedRect: background, xRadius: self.cornerRadius, yRadius: self.cornerRadius).fill()
        }
    }
}

/// Plain output of a command, in a box that scrolls.
struct CodeBlock: View {
    var text: String
    private let maxHeight: CGFloat = 320

    var body: some View {
        ScrollView([.horizontal, .vertical]) {
            // One text for all lines, so that the user can select more than one of them.
            Text(text)
                .font(Theme.code(12.5))
                .foregroundStyle(Theme.ink)
                .lineSpacing(3)
                .fixedSize()
                .textSelection(.enabled)
                .padding(.horizontal, Layout.cardMargin)
                .padding(.vertical, 12)
        }
        // Otherwise short output sits in the middle of the box.
        .defaultScrollAnchor(.topLeading)
        .frame(maxWidth: .infinity, maxHeight: maxHeight, alignment: .leading)
        .fixedSize(horizontal: false, vertical: true)
        .background(Theme.codeBlock, in: RoundedRectangle(cornerRadius: Layout.cardCorner))
        .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.line) }
    }
}
