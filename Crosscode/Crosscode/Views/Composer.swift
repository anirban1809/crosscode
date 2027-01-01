import CrosscodeCore
import SwiftUI

/// The box where the user writes to the agent, with the model below it.
struct Composer: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    @Binding var message: String
    @Binding var images: [DraftImage]
    var placeholder: String
    var agent: AgentChoice?
    /// Nil where the user can't choose what the agent may do.
    var permissions: PermissionChoice?
    /// Lines of code that the message is about.
    var attachedCode: CodeSelection?
    /// Text from the conversation that the message is about.
    var attachedText: QuotedText?
    /// True when the user can start typing right away.
    var takesFocus = true
    var isWorking = false
    var canSend = true
    var minLines = 1
    /// False when there is more room below the box.
    var opensListsAbove = true
    var onChooseAgent: (AgentChoice) -> Void
    var onSend: () -> Void
    /// Shows a plugin in the chat. Nil where there is no chat for it.
    var onOpenPlugin: ((PluginMention) -> Void)?
    var onStop: () -> Void = {}
    var onDetachCode: () -> Void = {}
    var onDetachText: () -> Void = {}

    @FocusState private var isFocused: Bool
    @State private var isDraggingOver = false
    @State private var isReadingImages = false
    @State private var place = CGRect.zero
    @State private var commandListID = UUID()
    private let commandListWidth: CGFloat = 460
    private let commandListHeight: CGFloat = 330

    var body: some View {
        VStack(spacing: 14) {
            if let attachedCode {
                attachment(attachedCode)
            }
            if let attachedText {
                textPill(attachedText)
            }
            if !images.isEmpty {
                DraftImageRow(images: images) { image in
                    images.removeAll { $0.id == image.id }
                }
            }
            TextField("", text: $message, axis: .vertical)
                .textFieldStyle(.plain)
                .font(.system(size: 14.5))
                .lineLimit(minLines...10)
                .focused($isFocused)
                .wrapsLinesAtNewWidth()
                .onSubmit(send)
                .background(alignment: .topLeading) {
                    // The text field draws its own placeholder as dark as typed text.
                    if message.isEmpty {
                        Text(placeholder)
                            .font(.system(size: 14.5))
                            .foregroundStyle(Theme.faint)
                            .lineLimit(1)
                            .accessibilityHidden(true)
                    }
                }
                .accessibilityLabel("Message")
                .accessibilityHint(placeholder)
                .padding(.horizontal, Layout.cardMargin)
                .padding(.top, hasAttachment ? 2 : 16)

            // Next to an open side panel, the box can be too narrow for all the names.
            ViewThatFits(in: .horizontal) {
                buttons(showsModel: true, showsEffort: true, showsPermission: true)
                buttons(showsModel: true, showsEffort: false, showsPermission: true)
                buttons(showsModel: true, showsEffort: false, showsPermission: false)
                buttons(showsModel: false, showsEffort: false, showsPermission: false)
            }
            // The plus sign lines up with the text, and the round button with the corner of the box.
            .padding(.horizontal, 8)
            .padding(.bottom, 8)
        }
        .background {
            box.fill(Theme.raised).shadow(color: .black.opacity(0.07), radius: 12, y: 4)
        }
        .overlay { box.strokeBorder(Theme.border) }
        .overlay {
            if isDraggingOver {
                dropHint
            }
        }
        .overlay {
            ImageDropArea(
                onHover: { isDraggingOver = $0 }, onDropImages: addImages, onDropOtherFiles: addPaths)
        }
        .onGeometryChange(for: CGRect.self) { $0.frame(in: .named(Overlays.windowSpace)) } action: { place = $0 }
        .onAppear { isFocused = takesFocus }
        .onDisappear(perform: closeCommandList)
        .onChange(of: attachedText) {
            if attachedText != nil {
                startTyping()
            }
        }
        .onChange(of: message) { oldMessage, _ in
            // The user did not type this. It comes from a suggestion or a dropped file.
            if !isFocused && !message.isEmpty {
                startTyping()
            }
            showMatchingCommands()
            if message.hasPrefix("/") && !oldMessage.hasPrefix("/") {
                findSkills()
            }
        }
    }

    private var box: RoundedRectangle { return RoundedRectangle(cornerRadius: Layout.messageBoxCorner) }

    // MARK: Commands

    /// Lists the commands and skills that start with what the user typed.
    /// Closes the list when there are none.
    private func showMatchingCommands() {
        var items = SlashCommand.suggestions(for: message).map { command in
            MenuItem(title: command.typedText, details: command.explanation) { run(command) }
        }
        items += model.pluginSuggestions(for: message).map { plugin in
            MenuItem(title: plugin.typedText, details: plugin.description) { open(plugin) }
        }
        if onOpenPlugin != nil {
            items += model.mentionSuggestions(for: message).map { plugin in
                MenuItem(title: plugin.mentionText, details: plugin.description) { mention(plugin) }
            }
        }
        if let agent {
            let skills = SkillUse.suggestions(for: message, from: model.usableSkills(for: agent.harness))
            items += skills.map { skill in
                MenuItem(title: skill.typedText, details: skill.details) { startMessage(with: skill) }
            }
        }
        if items.isEmpty {
            closeCommandList()
            return
        }
        overlays.openMenu(
            items, id: commandListID, anchor: place, width: commandListWidth, opensAbove: opensListsAbove,
            allowsTyping: true, maxHeight: commandListHeight)
    }

    /// Finding the skills takes a moment, so the commands are shown first.
    private func findSkills() {
        Task {
            let messageBefore = message
            await model.reloadSkills()
            // Does not open the list again after the user closed it.
            let isListOpen = overlays.popup?.id == commandListID
            let hasTypedMore = message != messageBefore
            if isListOpen || hasTypedMore {
                showMatchingCommands()
            }
        }
    }

    /// The user can still say what the skill is for.
    private func startMessage(with skill: Skill) {
        message = skill.typedText + " "
        startTyping()
    }

    /// The user can still say what the plugin is for. Once the whole name is there, Return uses it right away.
    private func mention(_ plugin: PluginManifest) {
        if message.lowercased() == plugin.mentionText {
            send()
            return
        }
        message = plugin.mentionText + " "
        startTyping()
    }

    /// The plugin to show in the chat for this message. Nil when the message is for the agent.
    private var pluginToShow: PluginMention? {
        guard onOpenPlugin != nil, let mention = model.pluginMention(in: message), mention.opensInChat else {
            return nil
        }
        return mention
    }

    private func open(_ plugin: PluginManifest) {
        message = ""
        model.openPlugin(plugin.id)
    }

    private func closeCommandList() {
        if overlays.popup?.id == commandListID {
            overlays.closePopup()
        }
    }

    /// Pictures and selected text stay, because they are for the next message to the agent.
    private func run(_ command: SlashCommand) {
        message = ""
        model.runCommand(command)
    }

    // MARK: Writing

    private func startTyping() {
        isFocused = true
        Task {
            // macOS selects all text in a box that gets the keyboard, and typing would then replace it.
            NSApp.sendAction(#selector(NSResponder.moveToEndOfDocument(_:)), to: nil, from: nil)
        }
    }

    private var dropHint: some View {
        Text("Drop to add to your message")
            .font(.system(size: 14, weight: .medium))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Theme.raised.opacity(0.92), in: box)
            .overlay { box.strokeBorder(Theme.accent, lineWidth: 2) }
            .allowsHitTesting(false)
    }

    private func addImages(_ droppedImages: [DroppedImage]) {
        isReadingImages = true
        Task {
            for droppedImage in droppedImages {
                if images.count >= DraftImage.maxImagesPerMessage {
                    model.errorMessage = "A message can have at most \(DraftImage.maxImagesPerMessage) pictures."
                    break
                }
                do {
                    // Making a large picture smaller must not hold up the window.
                    images.append(try await Task.detached { try droppedImage.makeDraft() }.value)
                } catch {
                    model.errorMessage = error.localizedDescription
                }
            }
            isReadingImages = false
        }
    }

    /// An agent can open other files itself, so it only needs to know where they are.
    private func addPaths(_ paths: [String]) {
        if !message.isEmpty && message.last?.isWhitespace == false {
            message += " "
        }
        message += paths.joined(separator: " ") + " "
    }

    // MARK: Buttons

    static let addMenuName = "Add to your message"

    private var addMenu: some View {
        MenuButton(name: Self.addMenuName, width: 270, opensAbove: opensListsAbove) {
            // These two only work at the start of a message.
            let canStartWithName = message.isEmpty
            var items = [
                MenuItem(title: "Pictures or files...", details: "You can also drop them here", action: chooseFiles),
                MenuItem(
                    title: "Command or skill", details: "The same as typing /", isEnabled: canStartWithName
                ) { message = "/" }
            ]
            if onOpenPlugin != nil && !model.mentionSuggestions(for: "@").isEmpty {
                items.append(MenuItem(
                    title: "Plugin", details: "The same as typing @", isEnabled: canStartWithName
                ) { message = "@" })
            }
            return items
        } label: {
            Image(systemName: "plus").font(.system(size: 14))
        }
        .tip(Self.addMenuName)
    }

    /// This window belongs to macOS. It also gives Crosscode permission to read the files.
    private func chooseFiles() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = true
        panel.prompt = "Add"
        guard panel.runModal() == .OK else {
            return
        }
        let files = AddedFiles(panel.urls)
        if !files.images.isEmpty {
            addImages(files.images)
        }
        if !files.otherPaths.isEmpty {
            addPaths(files.otherPaths)
        }
        startTyping()
    }

    private func buttons(showsModel: Bool, showsEffort: Bool, showsPermission: Bool) -> some View {
        HStack(spacing: 2) {
            addMenu
            if let permissions {
                PermissionMenu(
                    agent: agent, choice: permissions, showsName: showsPermission, opensAbove: opensListsAbove)
                    // The agent already works with the mode it started with.
                    .disabled(isWorking)
            }
            Spacer(minLength: 8)
            ModelButton(
                agent: agent, showsModel: showsModel, opensAbove: opensListsAbove, onChoose: onChooseAgent,
                // The search field of the list took the keyboard away from the message.
                onClose: startTyping)
                .disabled(isWorking)
            EffortMenu(
                agent: agent, showsName: showsEffort, opensAbove: opensListsAbove, onChoose: onChooseAgent)
                .disabled(isWorking)
            sendButton
                .padding(.leading, 8)
        }
        .lineLimit(1)
    }

    private func attachment(_ selection: CodeSelection) -> some View {
        ViewThatFits(in: .horizontal) {
            attachment(selection, showsFileName: true)
            attachment(selection, showsFileName: false)
        }
        .frame(height: 36)
        .background(Theme.selectedCode, in: RoundedRectangle(cornerRadius: 10))
        .padding([.horizontal, .top], 10)
    }

    private func attachment(_ selection: CodeSelection, showsFileName: Bool) -> some View {
        HStack(spacing: 8) {
            Image(systemName: "text.alignleft").font(.system(size: 11)).foregroundStyle(Theme.soft)
            if showsFileName {
                Text(FileTree.name(of: selection.path)).fontWeight(.medium)
            }
            Text(selection.place).foregroundStyle(Theme.soft).layoutPriority(1)
            Spacer(minLength: 8)
            clearButton(action: onDetachCode)
        }
        .font(.system(size: 13))
        .lineLimit(1)
        .padding(.leading, 12)
        .padding(.trailing, 6)
    }

    private var hasAttachment: Bool { return attachedCode != nil || attachedText != nil || !images.isEmpty }

    /// The start of the selected text, in a pill that is as wide as the text.
    private func textPill(_ quote: QuotedText) -> some View {
        HStack(spacing: 7) {
            Image(systemName: "text.quote").font(.system(size: 11)).foregroundStyle(Theme.soft)
            Text(quote.excerpt(maxCharacters: 60))
                .accessibilityLabel("Selected text: \(quote.text)")
            clearButton(action: onDetachText)
        }
        .font(.system(size: 13))
        .lineLimit(1)
        .padding(.leading, 12)
        .padding(.trailing, 4)
        .frame(height: 30)
        .background(Theme.selectedCode, in: Capsule())
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding([.horizontal, .top], 12)
    }

    private func clearButton(action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: "xmark").font(.system(size: 10, weight: .semibold)).frame(width: 24, height: 24)
        }
        .buttonStyle(.plain)
        .foregroundStyle(Theme.soft)
        .tip("Remove from this message")
        .accessibilityLabel("Remove from this message")
    }

    @ViewBuilder
    private var sendButton: some View {
        if isWorking {
            Button(action: onStop) {
                Image(systemName: "stop.fill")
                    .font(.system(size: 11))
                    .frame(width: 32, height: 32)
                    .foregroundStyle(Theme.onInk)
                    .background(Theme.ink, in: Circle())
            }
            .buttonStyle(.plain)
            .tip("Stop")
            .accessibilityLabel("Stop")
        } else {
            Button(action: send) {
                Image(systemName: "arrow.up")
                    .font(.system(size: 14, weight: .semibold))
                    .frame(width: 32, height: 32)
                    .foregroundStyle(isReady ? Theme.onInk : Theme.faint)
                    .background(isReady ? Theme.ink : Theme.track, in: Circle())
            }
            .buttonStyle(.plain)
            .disabled(!isReady)
            .tip("Send")
            .accessibilityLabel("Send")
        }
    }

    private var isReady: Bool {
        if SlashCommand.find(in: message) != nil {
            // Crosscode does this itself, so it does not matter what the agent is doing.
            return true
        }
        if model.plugin(typedAs: message) != nil || pluginToShow != nil {
            return true
        }
        let hasText = !message.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        return hasText && canSend && !isWorking && !isReadingImages
    }

    private func send() {
        if let command = SlashCommand.find(in: message) {
            closeCommandList()
            run(command)
        } else if let plugin = model.plugin(typedAs: message) {
            closeCommandList()
            open(plugin)
        } else if let mention = pluginToShow {
            closeCommandList()
            message = ""
            onOpenPlugin?(mention)
        } else if isReady {
            onSend()
        }
    }
}

/// Shows the chosen agent and model. Opens the list of all of them.
struct ModelButton: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    var agent: AgentChoice?
    var showsModel = true
    var hasBorder = false
    var opensAbove = false
    var onChoose: (AgentChoice) -> Void
    var onClose: () -> Void = {}

    static let name = "Agent and model"
    private let listWidth: CGFloat = 440
    private let listHeight: CGFloat = 640

    var body: some View {
        PopupButton(name: Self.name, hasBorder: hasBorder) { id, place in
            overlays.open(Overlays.Popup(
                id: id, anchor: place, width: listWidth, opensAbove: opensAbove, alignsRight: true,
                maxHeight: listHeight, hasSearchField: true, onClose: onClose, content: AnyView(list)))
        } label: {
            HStack(spacing: 6) {
                Text(agent?.harness.name ?? "Choose an agent").foregroundStyle(Theme.ink)
                if let modelName, showsModel {
                    Text(modelName)
                }
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold))
            }
        }
        .accessibilityValue("\(agent?.harness.name ?? "None") \(modelName ?? "")")
    }

    private var list: some View {
        ModelPicker(agent: agent) { choice in
            overlays.closePopup()
            onChoose(choice)
        } onInstall: { kind in
            overlays.closePopup()
            model.offerInstallation(of: kind)
        } onSignIn: { kind in
            overlays.closePopup()
            model.signIn(to: kind)
        }
    }

    private var modelName: String? {
        guard let agent else {
            return nil
        }
        return model.harness(agent.harness)?.model(withID: agent.modelID)?.shortName
    }
}

/// The models on this account, grouped by the company that makes them.
struct ModelPicker: View {
    @Environment(AppModel.self) private var model
    var agent: AgentChoice?
    var onChoose: (AgentChoice) -> Void
    var onInstall: (HarnessKind) -> Void
    var onSignIn: (HarnessKind) -> Void
    @State private var showsOlderModels = false
    @State private var searchText = ""
    @FocusState private var isSearchFocused: Bool

    var body: some View {
        VStack(spacing: 0) {
            searchField
            ScrollView {
                // OpenRouter has hundreds of models, so only the rows on screen are made.
                LazyVStack(alignment: .leading, spacing: 10) {
                    ForEach(shownHarnesses) { harness in
                        providerGroup(harness)
                    }
                    if shownHarnesses.isEmpty {
                        message("No model matches.")
                    }
                }
                .padding([.horizontal, .bottom], 12)
            }
            // A new identity makes the list start at its top again after each change of the search.
            .id(search)
        }
    }

    private var searchField: some View {
        BorderedField(label: "Search models", example: "Search by model or company", text: $searchText)
            .focused($isSearchFocused)
            .onSubmit(chooseFirstMatch)
            .padding(12)
            .task { isSearchFocused = true }
    }

    private var search: String { return searchText.trimmingCharacters(in: .whitespaces) }

    /// While the user searches, only the agents with a model that matches.
    private var shownHarnesses: [HarnessInfo] {
        if search.isEmpty {
            return model.harnesses
        }
        return model.harnesses.filter { !matchingModels(of: $0).isEmpty }
    }

    private func matchingModels(of harness: HarnessInfo) -> [AgentModel] {
        if !harness.isReady {
            return []
        }
        return harness.models.filter { agentModel in
            // The models of most agents don't say which company they are from.
            let isFromCompany = agentModel.company == nil
                && harness.kind.provider.localizedCaseInsensitiveContains(search)
            return isFromCompany || agentModel.matches(search: search)
        }
    }

    private func chooseFirstMatch() {
        guard !search.isEmpty, let harness = shownHarnesses.first,
              let firstModel = matchingModels(of: harness).first else {
            return
        }
        choose(firstModel, of: harness)
    }

    private func choose(_ agentModel: AgentModel, of harness: HarnessInfo) {
        let currentChoice = agent ?? AgentChoice(harness: harness.kind)
        onChoose(currentChoice.switched(to: agentModel, of: harness.kind))
    }

    private func providerGroup(_ harness: HarnessInfo) -> some View {
        LazyVStack(alignment: .leading, spacing: 0) {
            HStack {
                Text(harness.kind.provider).font(.system(size: 13.5, weight: .semibold))
                Spacer()
                Text(note(about: harness.kind))
                    .font(.system(size: 12.5))
                    .foregroundStyle(Theme.soft)
            }
            .padding(.horizontal, 10)
            .frame(height: 34)
            choices(for: harness)
        }
        .padding(6)
        .overlay { RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.line) }
    }

    /// Stands next to the name of the company.
    private func note(about kind: HarnessKind) -> String {
        if kind == .openRouter {
            return "Prices per million tokens"
        }
        // OpenCode has the same name as its company, and saying it twice looks like a mistake.
        return kind.name == kind.provider ? "" : kind.name
    }

    @ViewBuilder
    private func choices(for harness: HarnessInfo) -> some View {
        switch harness.status {
        case .loading:
            message("Loading models...")
        case .unavailable(let reason):
            message(reason)
        case .notInstalled:
            missingAgent(harness.kind, reason: "Not installed") {
                Button("Install") { onInstall(harness.kind) }
                    .accessibilityLabel("Install \(harness.kind.name)")
            }
        case .signInNeeded:
            missingAgent(harness.kind, reason: harness.kind.usesAPIKey ? "Needs an API key" : "Not signed in") {
                Button(harness.kind.shortSignInTitle) { onSignIn(harness.kind) }
                    .accessibilityLabel(harness.kind.signInTitle)
            }
        case .ready where !search.isEmpty:
            ForEach(matchingModels(of: harness)) { row(harness, $0) }
        case .ready:
            ForEach(harness.models.filter { !$0.isOlder }) { row(harness, $0) }
            if harness.models.contains(where: { $0.isOlder }) {
                olderModels(harness)
            }
        }
    }

    /// Says why an agent has no models, next to the button that solves it.
    private func missingAgent(
        _ kind: HarnessKind, reason: String, @ViewBuilder button: () -> some View
    ) -> some View {
        HStack {
            ProviderLogo(harness: kind)
            Text(reason).foregroundStyle(Theme.soft).padding(.leading, 4)
            Spacer()
            button().buttonStyle(MainButtonStyle())
        }
        .font(.system(size: 13.5))
        .padding(.horizontal, 10)
        .padding(.bottom, 8)
    }

    @ViewBuilder
    private func olderModels(_ harness: HarnessInfo) -> some View {
        let older = harness.models.filter { $0.isOlder }
        PickerRow(
            title: showsOlderModels ? "Hide older models" : "\(older.count) older models", details: "", isChosen: false
        ) {
            showsOlderModels.toggle()
        } icon: {
            IconTile { Image(systemName: "clock.arrow.circlepath").font(.system(size: 14)) }
        }
        if showsOlderModels {
            ForEach(older) { row(harness, $0) }
        }
    }

    private func row(_ harness: HarnessInfo, _ agentModel: AgentModel) -> some View {
        let isCurrentHarness = agent?.harness == harness.kind
        let isChosen = isCurrentHarness && harness.model(withID: agent?.modelID)?.id == agentModel.id
        return PickerRow(title: agentModel.name, details: agentModel.details, isChosen: isChosen) {
            choose(agentModel, of: harness)
        } icon: {
            ModelLogo(model: agentModel, harness: harness.kind)
        }
    }

    private func message(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 13))
            .foregroundStyle(Theme.soft)
            .padding(.horizontal, 10)
            .padding(.bottom, 8)
    }
}

private struct PickerRow<Icon: View>: View {
    var title: String
    var details: String
    var isChosen: Bool
    var action: () -> Void
    @ViewBuilder var icon: Icon
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                icon
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.system(size: 13.5, weight: .medium))
                    if !details.isEmpty {
                        Text(details)
                            .font(.system(size: 12.5))
                            .foregroundStyle(Theme.soft)
                    }
                }
                .lineLimit(1)
                Spacer(minLength: 8)
                if isChosen {
                    Image(systemName: "checkmark").font(.system(size: 12, weight: .semibold))
                }
            }
            .padding(.horizontal, 10)
            .frame(height: 46)
            .background(isHovered ? Theme.hover : Color.clear, in: RoundedRectangle(cornerRadius: 9))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .accessibilityAddTraits(isChosen ? .isSelected : [])
    }
}
