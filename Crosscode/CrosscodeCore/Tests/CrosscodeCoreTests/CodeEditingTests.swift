import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct CodeEditingTests {
    private func makeFolder(_ files: [String: Data]) throws -> (code: CodeFolder, url: URL) {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        for (path, data) in files {
            try data.write(to: url.appendingPathComponent(path))
        }
        return (CodeFolder(folder: url.path, usesGit: false), url)
    }

    // MARK: Saving

    @Test func savesExactlyWhatWasEdited() throws {
        let (code, url) = try makeFolder(["mac.txt": Data("one\ntwo\n".utf8), "windows.txt": Data("one\r\ntwo".utf8)])
        defer { try? FileManager.default.removeItem(at: url) }

        var macFile = try code.open("mac.txt")
        #expect(macFile.text == "one\ntwo\n" && macFile.readOnlyReason == nil)
        macFile.replaceText("one\n2\n\n")
        #expect(macFile.lines == ["one", "2", ""])
        try code.save(macFile)
        #expect(try Data(contentsOf: url.appendingPathComponent("mac.txt")) == Data("one\n2\n\n".utf8))
        #expect(try code.open("mac.txt") == macFile)

        var windowsFile = try code.open("windows.txt")
        windowsFile.replaceText("one\n2\r\n3")
        try code.save(windowsFile)
        #expect(try Data(contentsOf: url.appendingPathComponent("windows.txt")) == Data("one\r\n2\r\n3".utf8))
    }

    @Test func keepsPermissionsAndLinks() throws {
        let (code, url) = try makeFolder(["run.sh": Data("old\n".utf8)])
        defer { try? FileManager.default.removeItem(at: url) }
        let script = url.appendingPathComponent("run.sh").path
        let link = url.appendingPathComponent("link.sh").path
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: script)
        try FileManager.default.createSymbolicLink(atPath: link, withDestinationPath: "run.sh")

        var file = try code.open("link.sh")
        file.replaceText("new\n")
        try code.save(file)
        #expect(try String(contentsOfFile: script, encoding: .utf8) == "new\n")
        #expect(FileManager.default.isExecutableFile(atPath: script))
        #expect(try FileManager.default.destinationOfSymbolicLink(atPath: link) == "run.sh")
    }

    @Test func doesNotEditFilesItWouldDamage() throws {
        let (code, url) = try makeFolder([
            "latin.txt": Data([0x63, 0x61, 0x66, 0xE9]),
            "mixed.txt": Data("one\r\ntwo\nthree".utf8)
        ])
        defer { try? FileManager.default.removeItem(at: url) }
        for path in ["latin.txt", "mixed.txt", "/etc/hosts"] {
            let file = try code.open(path)
            #expect(file.readOnlyReason != nil)
            #expect(throws: CrosscodeError.self) { try code.save(file) }
        }
    }

    @Test func findsFilesThatOtherAppsChanged() throws {
        let (code, url) = try makeFolder(["same": Data(), "edited": Data(), "removed": Data()])
        defer { try? FileManager.default.removeItem(at: url) }
        let before = code.changeDates(of: ["same", "edited", "removed"])
        try FileManager.default.setAttributes(
            [.modificationDate: Date(timeIntervalSince1970: 1_000)], ofItemAtPath: url.path + "/edited")
        try Data().write(to: url.appendingPathComponent("new"))
        let after = code.changeDates(of: ["same", "edited", "new"])

        let changes = OutsideChange.find(from: before, to: after, in: "/p").sorted { $0.path < $1.path }
        #expect(changes == [
            OutsideChange(path: "/p/edited", kind: .changed),
            OutsideChange(path: "/p/new", kind: .created),
            OutsideChange(path: "/p/removed", kind: .deleted)
        ])
    }

    // MARK: Lines

    @Test func goesFromPlacesToLinesAndBack() {
        // The smiley counts as two characters.
        let lines = TextLines("ab\n\u{1F600}c\n")
        #expect(lines.count == 3)
        #expect([0, 2, 3, 6, 7].map { lines.lineNumber(at: $0) } == [1, 1, 2, 2, 3])
        #expect(lines.position(at: 5) == TextPosition(line: 1, character: 2))
        #expect(lines.place(of: TextPosition(line: 1, character: 2)) == 5)
        // Too far to the right, and too far down.
        #expect(lines.place(of: TextPosition(line: 0, character: 99)) == 2)
        #expect(lines.place(of: TextPosition(line: 99, character: 0)) == 7)
        #expect(lines.range(ofLine: 2) == NSRange(location: 3, length: 4))
        #expect(TextLines("").count == 1)
    }

    @Test func followsTheIndentationOfTheFile() {
        #expect(Indentation.unit(in: ["a {", "\tb"], path: "a.c") == "\t")
        #expect(Indentation.unit(in: ["/*", " * text", " */", "a {", "  b"], path: "a.ts") == "  ")
        #expect(Indentation.unit(in: [""], path: "a.go") == "\t")
        #expect(Indentation.unit(in: [""], path: "a.py") == "    ")
        #expect(Indentation.afterReturn(textBeforeCursor: "  if (a) {", unit: "  ") == "    ")
        #expect(Indentation.afterReturn(textBeforeCursor: "  b", unit: "  ") == "  ")
        #expect(Indentation.removingOneLevel(from: "      a", unit: "    ") == "  a")
        #expect(Indentation.removingOneLevel(from: " a", unit: "\t") == "a")
        #expect(Indentation.removingOneLevel(from: "\t\ta", unit: "\t") == "\ta")
    }
}
