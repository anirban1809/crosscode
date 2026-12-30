import CrosscodeCore
import Foundation
import Observation

/// Runs the login command of an agent, and keeps what its dialog shows.
@MainActor
@Observable
final class AgentSignIn {
    enum Phase: Equatable {
        /// The command has not said yet which page it opens.
        case starting
        case waitingForBrowser(page: URL)
        case finished
        case failed(String)
    }

    /// The agent that the user signs in to.
    private(set) var harness = HarnessKind.claudeCode
    /// Nil while the dialog is closed.
    private(set) var phase: Phase?
    /// What the agent said about the code that the user pasted. Empty when it said nothing.
    private(set) var answerToCode = ""

    @ObservationIgnored private var login: AgentLogin?
    @ObservationIgnored private var work: Task<Void, Never>?
    @ObservationIgnored private var hasSentCode = false
    /// Kept for "Try again".
    @ObservationIgnored private var variables: [String: String] = [:]
    @ObservationIgnored private var onSuccess: () -> Void = {}

    func start(_ harness: HarnessKind, variables: [String: String], onSuccess: @escaping () -> Void) {
        self.harness = harness
        self.variables = variables
        self.onSuccess = onSuccess
        restart()
    }

    func restart() {
        close()
        let newLogin = AgentLogin(harness)
        login = newLogin
        phase = .starting
        work = Task {
            do {
                try await newLogin.run(variables: variables) { event in
                    Task { @MainActor in self.show(event, from: newLogin) }
                }
                // The user may have closed the dialog at the last moment.
                if newLogin === login {
                    finish(newLogin, as: .finished)
                    onSuccess()
                }
            } catch is CancellationError {
                // The user closed the dialog, so there is nothing left to show.
            } catch {
                finish(newLogin, as: .failed(error.localizedDescription))
            }
        }
    }

    func send(code: String) {
        answerToCode = ""
        hasSentCode = true
        login?.send(code: code)
    }

    /// Closes the dialog. Stops the command if it is still waiting.
    func close() {
        work?.cancel()
        work = nil
        login = nil
        phase = nil
        hasSentCode = false
        answerToCode = ""
    }

    private func show(_ event: AgentLogin.Event, from sender: AgentLogin) {
        // Late events must not change a newer dialog, or replace the final result.
        if sender !== login {
            return
        }
        switch event {
        case .page(let page):
            phase = .waitingForBrowser(page: page)
        case .message(let text):
            // Other messages only say to wait for the browser, which the dialog already does.
            if hasSentCode {
                answerToCode = text
            }
        }
    }

    private func finish(_ finishedLogin: AgentLogin, as result: Phase) {
        if finishedLogin === login {
            login = nil
            phase = result
        }
    }

    #if DEBUG
    /// Shows the dialog in screenshots, without running the command.
    func showSample(_ harness: HarnessKind, page: URL) {
        self.harness = harness
        phase = .waitingForBrowser(page: page)
    }
    #endif
}
