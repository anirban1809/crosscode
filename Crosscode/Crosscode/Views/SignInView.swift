import CrosscodeCore
import SwiftUI

/// Follows the user while they sign in to an agent in their browser.
struct SignInView: View {
    @Environment(\.openURL) private var openURL
    var signIn: AgentSignIn
    var phase: AgentSignIn.Phase
    @State private var code = ""

    var body: some View {
        SheetLayout(title: title) {
            content
        } buttons: {
            if case .waitingForBrowser(let page) = phase {
                TextLink(signIn.harness.codeToCompare(on: page) == nil ? "Open the page again" : "Open the page") { openURL(page) }
                    .font(.system(size: 13))
            }
            Spacer()
            buttons
        }
    }

    private var title: String {
        switch phase {
        case .starting, .waitingForBrowser: return "Sign in to \(signIn.harness.name)"
        case .finished: return "You are signed in"
        case .failed: return "Signing in did not work"
        }
    }

    @ViewBuilder
    private var content: some View {
        switch phase {
        case .starting where !signIn.harness.saysLoginPage:
            progress("Sign in on the page that opens in your browser.")
        case .starting:
            progress("Running \(signIn.harness.loginCommand)")
        case .waitingForBrowser(let page):
            if let code = signIn.harness.codeToCompare(on: page) {
                // These agents do not always open the page themselves.
                progress("Sign in on the page in your browser. If it did not open, use the link below.")
                Text("Only continue if the page shows the code \(code)")
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                progress("Sign in on the page that opened in your browser.")
            }
            if signIn.harness.acceptsLoginCode {
                codeField
            }
        case .finished:
            Text("\(signIn.harness.name) is ready. If a message did not get an answer, send it again.")
                .fixedSize(horizontal: false, vertical: true)
        case .failed(let message):
            Text(message)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var codeField: some View {
        VStack(alignment: .leading, spacing: 9) {
            LabeledField(label: "Code", example: "Only if the page shows you one", text: $code)
                .onSubmit(sendCode)
            if !signIn.answerToCode.isEmpty {
                Text(signIn.answerToCode)
                    .foregroundStyle(Theme.soft)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func progress(_ text: String) -> some View {
        HStack(spacing: 10) {
            Spinner()
            Text(text).foregroundStyle(Theme.soft)
        }
    }

    @ViewBuilder
    private var buttons: some View {
        switch phase {
        case .starting:
            cancelButton
        case .waitingForBrowser:
            cancelButton
            if signIn.harness.acceptsLoginCode {
                Button("Use code", action: sendCode)
                    .buttonStyle(MainButtonStyle(isPrimary: true))
                    .disabled(trimmedCode.isEmpty)
            }
        case .finished:
            Button("Done") { signIn.close() }
                .buttonStyle(MainButtonStyle(isPrimary: true))
                .keyboardShortcut(.defaultAction)
        case .failed:
            Button("Close") { signIn.close() }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
            Button("Try again") {
                code = ""
                signIn.restart()
            }
            .buttonStyle(MainButtonStyle(isPrimary: true))
        }
    }

    private var cancelButton: some View {
        Button("Cancel") { signIn.close() }
            .buttonStyle(MainButtonStyle())
            .keyboardShortcut(.cancelAction)
    }

    private var trimmedCode: String { return code.trimmingCharacters(in: .whitespacesAndNewlines) }

    private func sendCode() {
        if !trimmedCode.isEmpty {
            signIn.send(code: trimmedCode)
        }
    }
}
