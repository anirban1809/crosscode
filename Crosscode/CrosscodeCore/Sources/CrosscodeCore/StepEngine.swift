import Foundation

/// Carries out the work on a task: planning, writing, checking and accepting steps.
///
/// Every function takes a task and returns the updated task. It never changes
/// what is on screen or on disk by itself, which keeps it easy to test.
public struct StepEngine: Sendable {
    public typealias AgentMaker = @Sendable (HarnessKind) throws -> Agent
    public typealias ActivityHandler = @Sendable (String) -> Void

    private let storage: Storage
    private let makeAgent: AgentMaker

    /// Longer output would make the saved task file very large.
    private static let maxCheckOutputCharacters = 20_000

    public init(storage: Storage, makeAgent: @escaping AgentMaker = { try AgentFactory.makeAgent(for: $0) }) {
        self.storage = storage
        self.makeAgent = makeAgent
    }

    // MARK: Planning

    public func plan(
        _ original: CodingTask, imagePaths: [String] = [], permissions: TurnPermissions = TurnPermissions(),
        onActivity: @escaping ActivityHandler
    ) async throws -> (CodingTask, [UsageLimit]) {
        var task = original
        let (answer, reply): (Prompts.PlanAnswer, AgentReply) = try await ask(
            task, prompt: Prompts.plan(for: task), schema: Prompts.planSchema, canEditFiles: false,
            imagePaths: imagePaths, permissions: permissions, onActivity: onActivity)

        if answer.steps.isEmpty {
            throw CrosscodeError("The agent returned an empty plan. Try describing the change in more detail.")
        }
        if !answer.title.isEmpty {
            task.title = answer.title
        }
        task.steps = answer.steps.map { Step(title: $0.title, goal: $0.goal) }
        task.sessionID = reply.sessionID
        task.contextUsage = reply.contextUsage
        return (task, reply.limits)
    }

    // MARK: Writing

    public func writeStep(
        _ original: CodingTask, stepIndex: Int, permissions: TurnPermissions = TurnPermissions(),
        onActivity: @escaping ActivityHandler
    ) async throws -> (CodingTask, [UsageLimit]) {
        if !original.workspace.isProjectFolder {
            // Start clean, in case an earlier try stopped halfway. Not in the user's own
            // folder, because that would also delete what the user changed there.
            let worktree = try Worktree(workspace: original.workspace, storage: storage)
            try await worktree.reset(to: "HEAD")
        }

        let prompt = Prompts.write(original, stepIndex: stepIndex)
        return try await editStep(
            original, stepIndex: stepIndex, prompt: prompt, permissions: permissions, onActivity: onActivity)
    }

    public func changeStep(
        _ original: CodingTask, stepIndex: Int, instructions: String, imagePaths: [String] = [],
        permissions: TurnPermissions = TurnPermissions(), onActivity: @escaping ActivityHandler
    ) async throws -> (CodingTask, [UsageLimit]) {
        let prompt = Prompts.change(original, stepIndex: stepIndex, instructions: instructions)
        return try await editStep(
            original, stepIndex: stepIndex, prompt: prompt, imagePaths: imagePaths, permissions: permissions,
            onActivity: onActivity)
    }

    private func editStep(
        _ original: CodingTask, stepIndex: Int, prompt: String, imagePaths: [String] = [],
        permissions: TurnPermissions, onActivity: @escaping ActivityHandler
    ) async throws -> (CodingTask, [UsageLimit]) {
        var task = original
        let (answer, reply): (Prompts.StepAnswer, AgentReply) = try await ask(
            task, prompt: prompt, schema: Prompts.stepSchema, canEditFiles: true,
            imagePaths: imagePaths, permissions: permissions, onActivity: onActivity)

        task.sessionID = reply.sessionID
        task.contextUsage = reply.contextUsage
        task.steps[stepIndex].summary = answer.summary
        task.steps[stepIndex].explanations = answer.explanations
        // Notes about the old version may no longer be true.
        task.steps[stepIndex].reviewNotes = []
        task.steps[stepIndex].reviewedBy = nil
        task.steps[stepIndex].problem = nil
        task.steps[stepIndex].status = .review

        if !task.checkCommand.isEmpty {
            onActivity("Running \(task.checkCommand)")
        }
        task.steps[stepIndex].check = try await runCheck(for: task)
        return (task, reply.limits)
    }

    private func runCheck(for task: CodingTask) async throws -> CheckResult? {
        return try await StepEngine.runCommand(
            task.checkCommand, folder: task.worktreePath, variables: task.variables)
    }

    /// Runs a command the user wrote, such as `go test ./...`.
    /// Returns nil when there is no command.
    public static func runCommand(
        _ command: String, folder: String, variables: [String: String]
    ) async throws -> CheckResult? {
        if command.isEmpty {
            return nil
        }
        let startTime = Date()
        // "2>&1" puts errors and normal output together, in the order they were printed.
        let request = CommandRequest(
            program: "/bin/zsh",
            arguments: ["-c", "{ \(command)\n} 2>&1"],
            folder: folder,
            extraEnvironment: variables
        )
        let result = try await CommandRunner.run(request)
        return CheckResult(
            command: command,
            passed: result.exitCode == 0,
            output: String(result.output.suffix(maxCheckOutputCharacters)),
            seconds: Date().timeIntervalSince(startTime)
        )
    }

    // MARK: Explaining and reviewing

    /// Asks the agent about the hunks it did not explain.
    public func explainMissing(
        _ original: CodingTask, stepIndex: Int, hunks: [(file: String, hunk: Hunk)], onActivity: @escaping ActivityHandler
    ) async throws -> (CodingTask, [UsageLimit]) {
        var task = original
        let places = hunks.map { place -> String in
            let lastLine = place.hunk.newStart + max(place.hunk.newCount, 1) - 1
            return "- \(place.file), lines \(place.hunk.newStart) to \(lastLine)"
        }
        let prompt = Prompts.explain(task, stepIndex: stepIndex, places: places)
        let (answer, reply): (Prompts.StepAnswer, AgentReply) = try await ask(
            task, prompt: prompt, schema: Prompts.stepSchema, canEditFiles: false, onActivity: onActivity)

        task.sessionID = reply.sessionID
        task.contextUsage = reply.contextUsage
        task.steps[stepIndex].explanations += answer.explanations
        return (task, reply.limits)
    }

    /// Asks a different agent to look for mistakes in a step.
    public func reviewStep(
        _ original: CodingTask, stepIndex: Int, reviewer: AgentChoice, onActivity: @escaping ActivityHandler
    ) async throws -> (CodingTask, [UsageLimit]) {
        var task = original
        let worktree = try Worktree(workspace: task.workspace, storage: storage)
        let files = try await worktree.uncommittedDiff()
        let prompt = Prompts.review(task, stepIndex: stepIndex, diffText: plainText(of: files))

        // The reviewer starts fresh, so the writer's reasoning does not sway it.
        var reviewTask = task
        reviewTask.agent = reviewer
        reviewTask.sessionID = nil
        let (answer, reply): (Prompts.ReviewAnswer, AgentReply) = try await ask(
            reviewTask, prompt: prompt, schema: Prompts.reviewSchema, canEditFiles: false, onActivity: onActivity)

        task.steps[stepIndex].reviewNotes = answer.findings.map { finding in
            ReviewNote(
                file: finding.file, line: finding.line, title: finding.title,
                detail: finding.detail, reviewer: reviewer.harness.name)
        }
        task.steps[stepIndex].reviewedBy = reviewer.harness.name
        return (task, reply.limits)
    }

    private func plainText(of files: [FileDiff]) -> String {
        var lines: [String] = []
        for file in files {
            lines.append("File: \(file.path)")
            for hunk in file.hunks {
                for line in hunk.lines {
                    var mark = " "
                    if line.kind == .added {
                        mark = "+"
                    } else if line.kind == .removed {
                        mark = "-"
                    }
                    lines.append("\(mark) \(line.number) \(line.text)")
                }
                lines.append("")
            }
        }
        return lines.joined(separator: "\n")
    }

    // MARK: Accepting and rewinding

    /// Saves the step as a commit on the task's own branch.
    public func acceptStep(_ original: CodingTask, stepIndex: Int) async throws -> CodingTask {
        var task = original
        let worktree = try Worktree(workspace: task.workspace, storage: storage)
        let step = task.steps[stepIndex]
        let message = "\(step.title)\n\n\(step.summary)\n\nStep-Id: \(step.id.uuidString.lowercased())"

        let beforeCommit = try await worktree.git.headCommit()
        let afterCommit = try await worktree.commitAll(message: message)
        task.steps[stepIndex].beforeCommit = beforeCommit
        task.steps[stepIndex].afterCommit = afterCommit
        task.steps[stepIndex].status = .accepted
        return task
    }

    /// Throws away the changes in a step that is not accepted yet.
    public func discardStep(_ original: CodingTask, stepIndex: Int) async throws -> CodingTask {
        var task = original
        let worktree = try Worktree(workspace: task.workspace, storage: storage)
        try await worktree.reset(to: "HEAD")
        task.steps[stepIndex].resetToPlanned()
        // The agent remembers writing this step, which would confuse it. Start a new conversation.
        task.sessionID = nil
        task.contextUsage = nil
        return task
    }

    /// Goes back to before an accepted step. Later steps are undone too,
    /// because they were built on top of it.
    public func rewind(_ original: CodingTask, toBefore stepIndex: Int) async throws -> CodingTask {
        var task = original
        guard let commit = task.steps[stepIndex].beforeCommit else {
            throw CrosscodeError("This step has no saved starting point, so it can't be undone.")
        }
        let worktree = try Worktree(workspace: task.workspace, storage: storage)
        try await worktree.reset(to: commit)
        for index in stepIndex..<task.steps.count {
            task.steps[index].resetToPlanned()
        }
        task.sessionID = nil
        task.contextUsage = nil
        return task
    }

    /// The changes to show for a step.
    public func diff(for task: CodingTask, stepIndex: Int) async throws -> [FileDiff] {
        let step = task.steps[stepIndex]
        let worktree = try Worktree(workspace: task.workspace, storage: storage)
        if let before = step.beforeCommit, let after = step.afterCommit {
            return try await worktree.diff(from: before, to: after)
        }
        if stepIndex == task.currentStepIndex {
            return try await worktree.uncommittedDiff()
        }
        return []
    }

    // MARK: Talking to agents

    private func ask<Answer: Decodable>(
        _ task: CodingTask, prompt: String, schema: String, canEditFiles: Bool, imagePaths: [String] = [],
        permissions: TurnPermissions = TurnPermissions(), onActivity: @escaping ActivityHandler
    ) async throws -> (Answer, AgentReply) {
        let agent = try makeAgent(task.agent.harness)
        let turn = AgentTurn(
            prompt: prompt,
            answerSchema: schema,
            canEditFiles: canEditFiles,
            folder: task.worktreePath,
            modelID: task.agent.modelID,
            effort: task.agent.effort,
            sessionID: task.sessionID,
            extraEnvironment: task.variables,
            imagePaths: imagePaths,
            permissions: permissions
        )
        let reply = try await agent.run(turn, onActivity: onActivity)
        do {
            let answer = try JSONDecoder().decode(Answer.self, from: reply.answer)
            return (answer, reply)
        } catch {
            throw CrosscodeError("\(task.agent.harness.name) answered in a form Crosscode could not read. Try again.")
        }
    }
}
