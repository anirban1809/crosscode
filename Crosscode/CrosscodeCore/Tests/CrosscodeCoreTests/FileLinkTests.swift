import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct FileLinkTests {
    private let names = FileNames(folder: "/not/on/disk", files: [
        "README.md", "Makefile", "frontend/README.md", "docs/api-contract.md", "src/app.ts",
        "web/index.ts", "server/index.ts", ".gitignore"
    ])

    /// The linked parts of a text, and the first file that each one opens.
    private func links(in text: String) -> [String] {
        return names.links(in: text).map { "\(text[$0.range]) -> \($0.link.paths[0])" }
    }

    @Test func findsFilesByPathOrName() {
        #expect(names.link(for: "docs/api-contract.md") == FileLink(paths: ["docs/api-contract.md"]))
        #expect(names.link(for: "./docs/api-contract.md") == FileLink(paths: ["docs/api-contract.md"]))
        #expect(names.link(for: "/not/on/disk/src/app.ts") == FileLink(paths: ["src/app.ts"]))
        #expect(names.link(for: "api-contract.md") == FileLink(paths: ["docs/api-contract.md"]))
        #expect(names.link(for: "Makefile") == FileLink(paths: ["Makefile"]))
        // The file at the top of the project goes before others with the same name.
        #expect(names.link(for: "README.md") == FileLink(paths: ["README.md"]))
        #expect(names.link(for: "index.ts") == FileLink(paths: ["web/index.ts", "server/index.ts"]))
    }

    @Test func leavesOtherTextAlone() {
        for text in ["", "docs", "docs/", "missing.ts", "contract.md", "../README.md", "corepack pnpm dev", "/"] {
            #expect(names.link(for: text) == nil, "\(text)")
        }
    }

    @Test func readsLineNumbers() {
        #expect(names.link(for: "src/app.ts:12") == FileLink(paths: ["src/app.ts"], lines: 12...12))
        #expect(names.link(for: "src/app.ts:12:5") == FileLink(paths: ["src/app.ts"], lines: 12...12))
        #expect(names.link(for: "app.ts:12-20") == FileLink(paths: ["src/app.ts"], lines: 12...20))
        #expect(names.link(for: "app.ts:20-12") == FileLink(paths: ["src/app.ts"], lines: 20...20))
        #expect(names.link(for: "app.ts#L12-L20") == FileLink(paths: ["src/app.ts"], lines: 12...20))
        #expect(names.link(for: "app.ts:0") == nil)
        #expect(names.link(for: "app.ts:99999999999999999999") == nil)
    }

    @Test func findsFilesInSentences() {
        #expect(links(in: "See README.md, (src/app.ts:3) and \u{201C}.gitignore\u{201D}.") == [
            "README.md -> README.md", "src/app.ts:3 -> src/app.ts", ".gitignore -> .gitignore"
        ])
        #expect(links(in: "Is it in app.ts? Look:\u{2028}docs/api-contract.md:") == [
            "app.ts -> src/app.ts", "docs/api-contract.md -> docs/api-contract.md"
        ])
        // Only code says "Makefile" without anything that makes it look like a file.
        #expect(links(in: "A Makefile, e.g. 1.5 or https://example.com/README.md ...").isEmpty)
    }

    @Test func readsAddresses() throws {
        let file = try #require(URL(string: "src/app.ts:7"))
        #expect(names.link(for: file) == FileLink(paths: ["src/app.ts"], lines: 7...7))
        let website = try #require(URL(string: "https://example.com/README.md"))
        #expect(names.link(for: website) == nil)
    }

    @Test func findsFilesThatAreNotListed() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        let data = folder.appendingPathComponent("backend/.data")
        try FileManager.default.createDirectory(at: data, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        try "{}".write(to: data.appendingPathComponent("my db.json"), atomically: true, encoding: .utf8)

        let names = FileNames(folder: folder.path, files: [])
        #expect(names.link(for: "backend/.data/my db.json") == FileLink(paths: ["backend/.data/my db.json"]))
        #expect(names.link(for: "backend/.data") == nil)
        let outside = FileNames(folder: "/not/on/disk", files: [])
        let fullPath = data.path + "/my db.json"
        #expect(outside.link(for: fullPath) == FileLink(paths: [fullPath]))
        #expect(outside.link(for: URL(fileURLWithPath: fullPath)) == FileLink(paths: [fullPath]))
    }
}
