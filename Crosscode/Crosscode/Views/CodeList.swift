import CrosscodeCore
import SwiftUI

/// The sidebar of the code view: all files of a project, or what a search found.
struct CodeList: View {
    @Environment(AppModel.self) private var model
    @Bindable var code: CodeBrowser
    @FocusState private var isSearchFocused: Bool

    /// When one of these changes, the search has to run again.
    private struct SearchKey: Equatable {
        var place: CodeBrowser.Place?
        var text: String
        var matchesCase: Bool
    }

    /// When one of these changes, the files have to be read again.
    private struct ReloadKey: Equatable {
        var place: CodeBrowser.Place?
        var isAgentWorking: Bool
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            searchField
            HStack(spacing: 8) {
                projectMenu
                Spacer(minLength: 0)
                Text(summary)
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.faint)
                    .padding(.trailing, 8)
            }
            .lineLimit(1)
            .padding(.top, 14)

            ScrollView {
                LazyVStack(alignment: .leading, spacing: 1) {
                    if code.searchedText == nil {
                        tree
                    } else {
                        searchResults
                    }
                }
                .padding(.top, 4)
                .padding(.bottom, 12)
            }
        }
        .task(id: ReloadKey(place: model.codePlace, isAgentWorking: isAgentWorking)) {
            code.show(model.codePlace)
            await code.reload()
        }
        .task(id: SearchKey(place: code.place, text: code.searchText, matchesCase: code.matchesCase)) {
            await code.search()
        }
        .task(id: code.isSearchRequested) {
            await focusSearchIfRequested()
        }
    }

    private func focusSearchIfRequested() async {
        if !code.isSearchRequested {
            return
        }
        // When this view has only now appeared, its field can't take the keyboard yet.
        try? await Task.sleep(for: .milliseconds(100))
        isSearchFocused = true
        code.isSearchRequested = false
    }

    private var isAgentWorking: Bool {
        guard let session = model.selectedSession else {
            return false
        }
        return model.isWorking(session.id)
    }

    private var searchField: some View {
        HStack(spacing: 8) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.soft)
            TextField("Search code", text: $code.searchText, prompt: Text(verbatim: ""))
                .textFieldStyle(.plain)
                .font(.system(size: 13.5))
                .focused($isSearchFocused)
                .onExitCommand { code.searchText = "" }
                .background(alignment: .leading) {
                    // The text field draws its own example text as dark as typed text.
                    if code.searchText.isEmpty {
                        Text("Search code")
                            .font(.system(size: 13.5))
                            .foregroundStyle(Theme.faint)
                            .accessibilityHidden(true)
                    }
                }
                .accessibilityHint("Finds lines of code and file names")
            if !code.searchText.isEmpty {
                fieldButton("Clear the search", isOn: false) {
                    code.searchText = ""
                } label: {
                    Image(systemName: "xmark").font(.system(size: 10, weight: .semibold))
                }
            }
            fieldButton("Match case", isOn: code.matchesCase) {
                code.matchesCase.toggle()
            } label: {
                Text("Aa").font(.system(size: 12, weight: .medium))
            }
            .accessibilityAddTraits(code.matchesCase ? .isSelected : [])
        }
        .lineLimit(1)
        .padding(.leading, 10)
        .padding(.trailing, 5)
        .frame(height: 36)
        .overlay {
            RoundedRectangle(cornerRadius: Layout.rowCorner).strokeBorder(isSearchFocused ? Theme.faint : Theme.border)
        }
    }

    private func fieldButton<Label: View>(
        _ name: String, isOn: Bool, action: @escaping () -> Void, @ViewBuilder label: () -> Label
    ) -> some View {
        Button(action: action) {
            label()
                .foregroundStyle(isOn ? Theme.ink : Theme.soft)
                .frame(width: 26, height: 26)
                .background(isOn ? Theme.selected : Color.clear, in: RoundedRectangle(cornerRadius: 6))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .tip(name)
        .accessibilityLabel(name)
    }

    private var projectMenu: some View {
        MenuButton(name: "Project", width: 260) {
            var items: [MenuItem] = []
            for project in model.library.projects {
                items.append(MenuItem(title: project.name, isChosen: project.id == code.place?.projectID) {
                    model.showCode(of: project.id)
                })
            }
            if !items.isEmpty {
                items.append(.line())
            }
            items.append(MenuItem(title: "All projects") { model.page = .projects })
            items.append(MenuItem(title: "New project...") { model.sheet = .newProject })
            return items
        } label: {
            HStack(spacing: 6) {
                Text(model.project(code.place?.projectID)?.name ?? "Choose a project")
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(Theme.ink)
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold))
            }
        }
    }

    private var summary: String {
        if let problem = code.listProblem {
            return problem
        }
        if code.isLoadingFiles {
            return "Reading the files"
        }
        if code.searchedText == nil {
            return code.files.count == 1 ? "1 file" : "\(code.files.count) files"
        }
        guard let results = code.results else {
            return "Searching"
        }
        let lineCount = results.reduce(0) { $0 + $1.matches.count }
        if lineCount == 0 {
            return "No lines"
        }
        if lineCount == CodeFolder.maxMatches {
            return "First \(lineCount.formatted()) lines"
        }
        let lines = lineCount == 1 ? "1 line" : "\(lineCount) lines"
        let files = results.count == 1 ? "1 file" : "\(results.count) files"
        return "\(lines) in \(files)"
    }

    // MARK: Files

    private var tree: some View {
        ForEach(code.tree.rows(openFolders: code.openFolders)) { row in
            let isOpen = code.openFolders.contains(row.path)
            let change = row.isFolder ? code.changes.insideFolder(row.path) : code.changes.ofFile(row.path)
            CodeListRow(
                isSelected: row.path == code.openPath, indent: row.depth, change: change, isFolder: row.isFolder
            ) {
                if !row.isFolder {
                    model.openFile(row.path)
                } else if isOpen {
                    code.openFolders.remove(row.path)
                } else {
                    code.openFolders.insert(row.path)
                }
            } content: {
                Image(systemName: isOpen ? "chevron.down" : "chevron.right")
                    .font(.system(size: 9, weight: .semibold))
                    .foregroundStyle(Theme.faint)
                    .frame(width: 10)
                    .opacity(row.isFolder ? 1 : 0)
                if row.isFolder {
                    FolderIcon()
                } else {
                    FileIcon(path: row.path)
                }
                Text(row.name)
                    .font(.system(size: 13))
                    .strikethrough(change == .deleted && !row.isFolder)
            }
        }
    }

    // MARK: Search results

    @ViewBuilder
    private var searchResults: some View {
        let nameMatches = code.nameMatches
        if !nameMatches.isEmpty {
            heading("Files")
            ForEach(nameMatches, id: \.self) { path in
                CodeListRow(
                    isSelected: path == code.openPath && code.selectedLines == nil, change: code.changes.ofFile(path)
                ) {
                    model.openFile(path)
                } content: {
                    fileName(path)
                }
            }
        }
        if let results = code.results {
            if !results.isEmpty && !nameMatches.isEmpty {
                heading("Code").padding(.top, 14)
            }
            ForEach(rows(for: results)) { row in
                switch row.content {
                case .file(let path):
                    CodeListRow(isSelected: false, change: code.changes.ofFile(path)) {
                        model.openFile(path)
                    } content: {
                        fileName(path)
                    }
                case .match(let path, let match):
                    CodeListRow(isSelected: isShown(match, in: path)) {
                        model.openFile(path, lines: match.lineNumber...match.lineNumber)
                    } content: {
                        Text("\(match.lineNumber)")
                            .foregroundStyle(Theme.lineNumber)
                            .frame(width: 34, alignment: .trailing)
                        Text(highlighted(match.text))
                    }
                    .font(Theme.code(12))
                }
            }
            if results.isEmpty && nameMatches.isEmpty {
                Text("Nothing found.")
                    .font(.system(size: 13))
                    .foregroundStyle(Theme.soft)
                    .padding(8)
            }
        }
    }

    /// One flat list of rows, so that only the rows on screen get drawn.
    private struct ResultRow: Identifiable {
        enum Content {
            case file(String)
            case match(String, FileMatches.Match)
        }

        var content: Content
        var id: String {
            switch content {
            case .file(let path): return path
            case .match(let path, let match): return "\(path):\(match.lineNumber)"
            }
        }
    }

    private func rows(for results: [FileMatches]) -> [ResultRow] {
        var rows: [ResultRow] = []
        for file in results {
            rows.append(ResultRow(content: .file(file.path)))
            for match in file.matches {
                rows.append(ResultRow(content: .match(file.path, match)))
            }
        }
        return rows
    }

    private func isShown(_ match: FileMatches.Match, in path: String) -> Bool {
        return path == code.openPath && code.selectedLines == match.lineNumber...match.lineNumber
    }

    private func heading(_ title: String) -> some View {
        Text(title)
            .font(.system(size: 12.5))
            .foregroundStyle(Theme.faint)
            .padding(.leading, 8)
            .frame(height: 28)
    }

    /// The name first, because the end of a long path gets cut.
    @ViewBuilder
    private func fileName(_ path: String) -> some View {
        FileIcon(path: path)
        Text(FileTree.name(of: path)).font(.system(size: 13, weight: .medium)).layoutPriority(1)
        Text(FileTree.folderPath(of: path))
            .font(.system(size: 12))
            .foregroundStyle(Theme.faint)
            .truncationMode(.head)
    }

    private func highlighted(_ text: String) -> AttributedString {
        var result = AttributedString(text)
        result.foregroundColor = Theme.soft
        let options: String.CompareOptions = code.matchesCase ? [] : [.caseInsensitive]
        if let searchedText = code.searchedText, let range = result.range(of: searchedText, options: options) {
            result[range].foregroundColor = Theme.ink
            result[range].backgroundColor = Theme.selectedCode
        }
        return result
    }
}

private struct CodeListRow<Content: View>: View {
    var isSelected: Bool
    /// How many folders this row is in.
    var indent = 0
    var change: FileChange?
    var isFolder = false
    var action: () -> Void
    @ViewBuilder var content: Content
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 6) {
                content
                Spacer(minLength: 0)
                if let change {
                    ChangeMark(change: change, isFolder: isFolder)
                }
            }
            .lineLimit(1)
            .padding(.leading, 8 + CGFloat(indent) * 16)
            .padding(.trailing, 8)
            .frame(height: 30)
            .background(background, in: RoundedRectangle(cornerRadius: Layout.rowCorner))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }

    private var background: Color {
        if isSelected {
            return Theme.selected
        }
        return isHovered ? Theme.hover : Color.clear
    }
}

/// Shows that a file differs from the last commit. A folder gets a dot when it has such files inside.
private struct ChangeMark: View {
    var change: FileChange
    var isFolder: Bool

    var body: some View {
        Group {
            if isFolder {
                Circle().frame(width: 6, height: 6)
            } else {
                Text(letter).font(.system(size: 11, weight: .semibold))
            }
        }
        .foregroundStyle(color)
        // Equally wide, so that dots and letters line up.
        .frame(width: 14, height: 20)
        .contentShape(Rectangle())
        .tip(explanation)
        .accessibilityElement()
        .accessibilityLabel(explanation)
    }

    /// The same letters that git uses, except for a conflict.
    private var letter: String {
        switch change {
        case .added: return "A"
        case .edited: return "M"
        case .deleted: return "D"
        case .conflicted: return "!"
        }
    }

    private var color: Color {
        switch change {
        case .added: return Theme.good
        case .edited: return Theme.yellowIcon
        case .deleted, .conflicted: return Theme.bad
        }
    }

    private var explanation: String {
        switch change {
        case .added: return isFolder ? "Has new files" : "New file"
        case .edited: return isFolder ? "Has changed files" : "Edited"
        case .deleted: return isFolder ? "Has deleted files" : "Deleted"
        case .conflicted: return isFolder ? "Has files with a merge conflict" : "Merge conflict"
        }
    }
}
