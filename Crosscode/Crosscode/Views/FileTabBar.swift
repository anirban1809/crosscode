import AppKit
import CrosscodeCore
import SwiftUI

/// The open files, above the code. Clicking one shows it.
struct FileTabBar: View {
    var code: CodeBrowser
    /// How much room all tabs need together.
    @State private var neededWidth: CGFloat = 0

    var body: some View {
        ScrollViewReader { scroller in
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 4) {
                    ForEach(code.tabs.paths, id: \.self) { path in
                        FileTab(code: code, path: path)
                    }
                }
                .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { neededWidth = $0 }
            }
            // Leaves the rest of the top bar free, so that dragging there moves the window.
            .frame(maxWidth: neededWidth)
            .onChange(of: code.openPath, initial: true) {
                if let openPath = code.openPath {
                    scroller.scrollTo(openPath)
                }
            }
        }
    }
}

private struct FileTab: View {
    var code: CodeBrowser
    var path: String
    @State private var isHovered = false

    private static let height: CGFloat = 32
    private static let closeButtonWidth: CGFloat = 20
    /// A very long file name must not push all other tabs out of sight.
    private static let largestTextWidth: CGFloat = 220

    private var isSelected: Bool { return path == code.openPath }
    private var hasUnsavedEdits: Bool { return isSelected && code.hasUnsavedEdits }

    var body: some View {
        ZStack(alignment: .trailing) {
            Button {
                code.open(path)
            } label: {
                label
            }
            .buttonStyle(.plain)
            .accessibilityLabel(path)
            .accessibilityValue(hasUnsavedEdits ? "Not saved yet" : "")
            .accessibilityAddTraits(isSelected ? .isSelected : [])
            closeButton
        }
        .background(background, in: RoundedRectangle(cornerRadius: 7))
        .onHover { isHovered = $0 }
        .tip(hasUnsavedEdits ? "\(path)\nNot saved yet. Press \u{2318}S to save." : path)
        .rightClickMenu { menu }
    }

    private var label: some View {
        HStack(spacing: 5) {
            FileIcon(path: path)
            HStack(spacing: 6) {
                Text(FileTree.name(of: path))
                    .font(.system(size: 13, weight: isSelected ? .medium : .regular))
                    .foregroundStyle(isSelected ? Theme.ink : Theme.soft)
                    .layoutPriority(1)
                if code.tabs.sharesItsName(path) {
                    Text(FileTree.folderPath(of: path))
                        .font(.system(size: 12))
                        .foregroundStyle(Theme.faint)
                        .truncationMode(.head)
                }
            }
            .frame(maxWidth: Self.largestTextWidth)
            .fixedSize(horizontal: true, vertical: false)
        }
        .lineLimit(1)
        .padding(.leading, 7)
        // The close button lies on top of this space.
        .padding(.trailing, Self.closeButtonWidth + 8)
        .frame(height: Self.height)
        .contentShape(Rectangle())
    }

    private var closeButton: some View {
        Button {
            code.close(path)
        } label: {
            Group {
                if hasUnsavedEdits && !isHovered {
                    Circle().frame(width: 7, height: 7)
                } else {
                    Image(systemName: "xmark").font(.system(size: 9, weight: .semibold))
                }
            }
            .foregroundStyle(Theme.soft)
            .frame(width: Self.closeButtonWidth, height: Self.closeButtonWidth)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .opacity(isSelected || isHovered ? 1 : 0)
        .padding(.trailing, 5)
        .accessibilityLabel("Close \(FileTree.name(of: path))")
    }

    private var background: Color {
        if isSelected {
            return Theme.selected
        }
        return isHovered ? Theme.hover : Color.clear
    }

    private var menu: [MenuItem] {
        var items = [MenuItem(title: "Close") { code.close(path) }]
        if code.tabs.paths.count > 1 {
            items.append(MenuItem(title: "Close other files") { code.closeOthers(path) })
        }
        items.append(.line())
        items.append(MenuItem(title: "Copy file path") {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(path, forType: .string)
        })
        return items
    }
}
