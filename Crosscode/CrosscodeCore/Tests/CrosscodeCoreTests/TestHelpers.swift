import CoreGraphics
import Foundation
import ImageIO
import Testing
@testable import CrosscodeCore

/// Stands in for a real agent: changes files and gives answers written in the test.
final class ScriptedAgent: Agent, @unchecked Sendable {
    struct Reply {
        var files: [String: String] = [:]
        var answer: String
    }

    private var replies: [Reply]
    private(set) var turns: [AgentTurn] = []

    init(replies: [Reply]) {
        self.replies = replies
    }

    func run(_ turn: AgentTurn, onActivity: @escaping @Sendable (String) -> Void) async throws -> AgentReply {
        turns.append(turn)
        if replies.isEmpty {
            throw CrosscodeError("The script has no more replies")
        }
        let reply = replies.removeFirst()
        for (path, content) in reply.files {
            let file = URL(fileURLWithPath: turn.folder).appendingPathComponent(path)
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try content.write(to: file, atomically: true, encoding: .utf8)
        }
        return AgentReply(answer: Data(reply.answer.utf8), sessionID: "session-1", limits: [])
    }
}

/// A temporary git project, plus a storage folder for Crosscode's own files.
struct TestProject {
    let folder: URL
    let projectPath: String
    let storage: Storage

    init() async throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        let project = folder.appendingPathComponent("project")
        try FileManager.default.createDirectory(at: project, withIntermediateDirectories: true)
        projectPath = project.path
        storage = Storage(folder: folder.appendingPathComponent("home"))

        try "one\ntwo\nthree\n".write(to: project.appendingPathComponent("notes.txt"), atomically: true, encoding: .utf8)
        let git = Git(folder: projectPath)
        try await git.run(["init", "--quiet", "--initial-branch", "main"])
        try await git.run(["config", "user.name", "Test"])
        try await git.run(["config", "user.email", "test@example.com"])
        try await git.run(["config", "commit.gpgsign", "false"])
        try await git.run(["add", "--all"])
        try await git.run(["commit", "--quiet", "--message", "Start"])
    }

    func makeTask(check: String = "true", variables: [String: String] = [:]) async throws -> CodingTask {
        let workspace = try await Workspace.create(name: "Change the notes!", projectFolder: projectPath, storage: storage)
        return CodingTask(
            title: "Change the notes", request: "Change the notes!",
            worktreePath: workspace.folder, branchName: workspace.branchName,
            agent: AgentChoice(harness: .claudeCode), checkCommand: check, variables: variables)
    }

    func remove() {
        try? FileManager.default.removeItem(at: folder)
    }
}

/// Draws a red rectangle.
enum TestPicture {
    static func make(width: Int, height: Int, typeName: String, orientation: Int = 1) throws -> Data {
        let context = try #require(CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(red: 1, green: 0, blue: 0, alpha: 1)
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        let picture = try #require(context.makeImage())
        let data = NSMutableData()
        let destination = try #require(CGImageDestinationCreateWithData(data, typeName as CFString, 1, nil))
        CGImageDestinationAddImage(destination, picture, [kCGImagePropertyOrientation: orientation] as CFDictionary)
        #expect(CGImageDestinationFinalize(destination))
        return data as Data
    }
}

let twoStepPlan = """
    {"title":"Change notes","steps":[{"title":"Edit two","goal":"Change line two"},{"title":"Add file","goal":"Add a file"}]}
    """

let explainedStep = """
    {"summary":"Changed line two.","explanations":[{"file":"notes.txt","line":2,"title":"New line two","why":"It was wrong.","notChosen":""}]}
    """
