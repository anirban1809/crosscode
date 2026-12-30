import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct StepEngineTests {
    @Test func goesFromRequestToAcceptedCommits() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let agent = ScriptedAgent(replies: [
            .init(answer: twoStepPlan),
            .init(files: ["notes.txt": "one\nTWO\nthree\n"], answer: explainedStep),
            .init(files: ["docs/new.txt": "hello\n"], answer: #"{"summary":"Added a file.","explanations":[]}"#)
        ])
        let engine = StepEngine(storage: project.storage, makeAgent: { _ in agent })

        var task = try await project.makeTask()
        #expect(task.branchName.hasPrefix("crosscode/change-the-notes-"))
        (task, _) = try await engine.plan(task, onActivity: { _ in })
        #expect(task.title == "Change notes")
        #expect(task.steps.count == 2)
        #expect(agent.turns[0].canEditFiles == false)

        (task, _) = try await engine.writeStep(task, stepIndex: 0, onActivity: { _ in })
        #expect(task.steps[0].status == .review)
        #expect(task.steps[0].check?.passed == true)
        #expect(agent.turns[1].sessionID == "session-1")
        var files = try await engine.diff(for: task, stepIndex: 0)
        #expect(files.map(\.path) == ["notes.txt"])
        #expect(NoteMatcher.hasUnexplainedChange(step: task.steps[0], files: files) == false)

        task = try await engine.acceptStep(task, stepIndex: 0)
        #expect(task.currentStepIndex == 1)

        (task, _) = try await engine.writeStep(task, stepIndex: 1, onActivity: { _ in })
        files = try await engine.diff(for: task, stepIndex: 1)
        #expect(files.map(\.path) == ["docs/new.txt"])
        #expect(NoteMatcher.hasUnexplainedChange(step: task.steps[1], files: files))
        task = try await engine.acceptStep(task, stepIndex: 1)
        #expect(task.isFinished)

        // An accepted step still shows only its own change.
        files = try await engine.diff(for: task, stepIndex: 0)
        #expect(files.map(\.path) == ["notes.txt"])

        let log = try await Git(folder: task.worktreePath).run(["log", "--format=%B"])
        #expect(log.contains("Step-Id: \(task.steps[0].id.uuidString.lowercased())"))

        // The user's own folder has not changed.
        let original = try String(contentsOfFile: project.projectPath + "/notes.txt", encoding: .utf8)
        #expect(original == "one\ntwo\nthree\n")
        #expect(try await Git(folder: project.projectPath).hasUncommittedChanges() == false)
    }

    @Test func discardAndRewindRestoreFiles() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let agent = ScriptedAgent(replies: [
            .init(answer: twoStepPlan),
            .init(files: ["notes.txt": "changed\n", "extra.txt": "x\n"], answer: explainedStep),
            .init(files: ["notes.txt": "one\nTWO\nthree\n"], answer: explainedStep)
        ])
        let engine = StepEngine(storage: project.storage, makeAgent: { _ in agent })
        var task = try await project.makeTask()
        (task, _) = try await engine.plan(task, onActivity: { _ in })
        let notes = task.worktreePath + "/notes.txt"

        (task, _) = try await engine.writeStep(task, stepIndex: 0, onActivity: { _ in })
        task = try await engine.discardStep(task, stepIndex: 0)
        #expect(try String(contentsOfFile: notes, encoding: .utf8) == "one\ntwo\nthree\n")
        #expect(FileManager.default.fileExists(atPath: task.worktreePath + "/extra.txt") == false)
        #expect(task.steps[0].status == .planned)
        #expect(task.sessionID == nil)

        (task, _) = try await engine.writeStep(task, stepIndex: 0, onActivity: { _ in })
        task = try await engine.acceptStep(task, stepIndex: 0)
        task = try await engine.rewind(task, toBefore: 0)
        #expect(try String(contentsOfFile: notes, encoding: .utf8) == "one\ntwo\nthree\n")
        #expect(task.currentStepIndex == 0)
    }

    @Test func refusesToResetTheUsersOwnProject() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        #expect(throws: CrosscodeError.self) {
            _ = try Worktree(workspace: Workspace(folder: project.projectPath, branchName: ""), storage: project.storage)
        }
        #expect(throws: CrosscodeError.self) {
            _ = try Worktree(
                workspace: Workspace(folder: project.storage.worktreesFolder.path + "/../../project", branchName: ""),
                storage: project.storage)
        }
    }

    @Test func reportsAFailedCheckWithItsOutput() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let task = try await project.makeTask(check: "echo $WORD; exit 3", variables: ["WORD": "broken"])
        let check = try await StepEngine.runCommand(
            task.checkCommand, folder: task.worktreePath, variables: task.variables)
        #expect(check?.passed == false)
        #expect(check?.output == "broken\n")
    }

    @Test func rejectsAFolderThatIsNotAGitProject() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        await #expect(throws: CrosscodeError.self) {
            _ = try await Workspace.create(name: "x", projectFolder: NSTemporaryDirectory(), storage: project.storage)
        }
    }

    @Test(arguments: [
        ("crosscode", "crosscode/fix-login-1"), ("", "fix-login-1"), ("my work//a..b/", "mywork/ab/fix-login-1"),
        ("--force", "force/fix-login-1"), ("~^:", "fix-login-1")
    ])
    func makesSafeBranchNames(prefix: String, expected: String) {
        #expect(Workspace.makeBranchName(prefix: prefix, name: "Fix login!", shortID: "1") == expected)
    }

    @Test func averagesUsageOfAgentsThatReportedIt() {
        let harnesses = [
            HarnessInfo(kind: .claudeCode, status: .ready, limits: [UsageLimit(lengthMinutes: 300, usedPercent: 34), UsageLimit(lengthMinutes: 10_080, usedPercent: 21)]),
            HarnessInfo(kind: .codex, status: .ready, limits: [UsageLimit(lengthMinutes: 300, usedPercent: 12)]),
            HarnessInfo(kind: .antigravity, status: .notInstalled)
        ]
        #expect(HarnessInfo.overallUsedPercent(of: harnesses) == 23)
        #expect(HarnessInfo.overallUsedPercent(of: [harnesses[2]]) == nil)
    }

    @Test func savesAndLoadsEverything() async throws {
        let test = try await TestProject()
        defer { test.remove() }
        #expect(try test.storage.load() == Library())

        let project = try await ProjectMaker.openExisting(folder: test.projectPath, usesGit: true)
        let group = SessionGroup(name: "This week")
        var session = ChatSession(
            title: "Hello", projectID: project.id, environmentID: project.environments[0].id,
            agent: AgentChoice(harness: .codex, modelID: "m"), mode: .steps)
        session.groupID = group.id
        session.items = [ChatItem(.user("Hi")), ChatItem(.tools([ToolUse(id: "1", kind: .read, title: "Read a.go")]))]
        session.plans = [try await test.makeTask()]
        let library = Library(projects: [project], groups: [group], sessions: [session])
        try test.storage.save(library)
        let loaded = try test.storage.load()
        #expect(loaded.projects == [project])
        #expect(loaded.groups == [group])
        #expect(loaded.sessions[0].items == session.items)
        #expect(loaded.sessions[0].plans == session.plans)
    }

    @Test func makesANewProjectThatIsReadyForWork() async throws {
        let test = try await TestProject()
        defer { test.remove() }
        let project = try await ProjectMaker.createNew(name: "hello", inside: test.folder.path, usesGit: true)
        #expect(project.name == "hello")
        #expect(project.environments.count == 1)
        _ = try await Workspace.create(name: "First", projectFolder: project.folder, storage: test.storage)

        await #expect(throws: CrosscodeError.self) {
            _ = try await ProjectMaker.createNew(name: "hello", inside: test.folder.path, usesGit: true)
        }
        await #expect(throws: CrosscodeError.self) {
            _ = try await ProjectMaker.createNew(name: "../outside", inside: test.folder.path, usesGit: true)
        }
    }
}
