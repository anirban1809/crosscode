import CrosscodeCore
import SwiftUI

/// The page for one environment of a project: its commands and variables.
struct EnvironmentView: View {
    @Environment(AppModel.self) private var model
    var projectID: UUID
    private let isNew: Bool
    @State private var environment: WorkEnvironment
    private let fieldWidth: CGFloat = 400

    init(projectID: UUID, environment: WorkEnvironment?) {
        self.projectID = projectID
        self.isNew = environment == nil
        _environment = State(initialValue: environment ?? WorkEnvironment(name: ""))
    }

    var body: some View {
        PageLayout(title: isNew ? "New environment" : "Edit environment", onBack: model.closeEnvironment) {
            Text(model.project(projectID)?.name ?? "")
                .font(.system(size: 14))
                .foregroundStyle(Theme.soft)
        } content: {
            general
            variables
            buttons
        }
    }

    private var general: some View {
        SettingsSection(title: "General") {
            SettingsRow(title: "Name") {
                BorderedField(label: "Name", example: "With test database", text: $environment.name)
                    .frame(width: fieldWidth)
            }
            SettingsRow(title: "Check command", details: "Runs after each change") {
                BorderedField(
                    label: "Check command", example: "npm test", text: $environment.checkCommand, usesCodeFont: true)
                    .frame(width: fieldWidth)
            }
        }
    }

    private var variables: some View {
        SettingsSection(title: "Variables") {
            VStack(alignment: .leading, spacing: 12) {
                Text("Saved as plain text, so leave out passwords and keys.")
                    .foregroundStyle(Theme.soft)
                ForEach($environment.variables) { $variable in
                    HStack(spacing: 10) {
                        BorderedField(label: "Variable name", example: "NAME", text: $variable.name, usesCodeFont: true)
                            .frame(width: 240)
                        BorderedField(label: "Variable value", example: "value", text: $variable.value, usesCodeFont: true)
                        Button {
                            environment.variables.removeAll { $0.id == variable.id }
                        } label: {
                            Image(systemName: "xmark").font(.system(size: 11))
                        }
                        .buttonStyle(QuietButtonStyle())
                        .tip("Remove this variable")
                        .accessibilityLabel("Remove \(variable.name)")
                    }
                }
                AddButton(title: "New variable") {
                    environment.variables.append(WorkEnvironment.Variable(name: "", value: ""))
                }
            }
            .padding(.top, 18)
        }
    }

    private var buttons: some View {
        VStack(spacing: 20) {
            HorizontalLine()
            HStack(spacing: 10) {
                if !isNew {
                    Button("Remove environment") {
                        model.removeEnvironment(environment.id, from: projectID)
                        model.closeEnvironment()
                    }
                    .buttonStyle(MainButtonStyle())
                }
                Spacer()
                Button("Cancel", action: model.closeEnvironment)
                    .buttonStyle(MainButtonStyle())
                    .keyboardShortcut(.cancelAction)
                Button("Save", action: save)
                    .buttonStyle(MainButtonStyle(isPrimary: true))
                    .keyboardShortcut(.defaultAction)
                    .disabled(environment.name.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
    }

    private func save() {
        model.saveEnvironment(environment, in: projectID)
        if isNew && model.newSession.projectID == projectID {
            model.newSession.environmentID = environment.id
        }
        model.closeEnvironment()
    }
}
