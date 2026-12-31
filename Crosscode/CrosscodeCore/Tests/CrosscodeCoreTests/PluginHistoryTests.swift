import Foundation
import Testing
@testable import CrosscodeCore

struct PluginDetailsTests {
    private func read(_ extraValues: String) throws -> PluginManifest {
        let manifest = TestPlugin.manifest().replacingOccurrences(of: #"{"version": 1,"#, with: #"{"version": 1, \#(extraValues),"#)
        return try PluginManifest.read(Data(manifest.utf8))
    }

    @Test func readsWhoMadeThePlugin() throws {
        let manifest = try read("""
            "pluginVersion": "1.2.0", "homepage": "https://example.com/notes", "license": "MIT",
            "author": {"name": "Mira", "email": "mira@example.com", "website": "https://example.com"}
            """)
        #expect(manifest.pluginVersion == "1.2.0")
        #expect(manifest.homepage == "https://example.com/notes")
        #expect(manifest.license == "MIT")
        #expect(manifest.author == .init(name: "Mira", email: "mira@example.com", website: "https://example.com"))
        #expect(try read(#""author": "Mira""#).author == .init(name: "Mira"))
    }

    @Test func thesePartsCanBeMissing() throws {
        let manifest = try PluginManifest.read(Data(TestPlugin.manifest().utf8))
        #expect(manifest.pluginVersion == nil)
        #expect(manifest.author == nil)
    }

    @Test(arguments: [
        #""pluginVersion": "new""#, #""pluginVersion": """#, #""pluginVersion": "1 0""#,
        #""homepage": "file:///etc/hosts""#, #""homepage": "example.com""#, #""homepage": "https://""#,
        #""author": {"name": "Mira", "website": "javascript:alert(1)"}"#, #""author": {"email": "mira@example.com"}"#
    ])
    func refusesUnusableValues(values: String) {
        #expect(throws: CrosscodeError.self) { try read(values) }
    }
}

struct PluginHistoryTests {
    private let storage = Storage(
        folder: FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-versions-\(UUID().uuidString)"))
    private let id = "release-notes"

    private func makePackage(number: String?, script: String = TestPlugin.script, readme: String = "") throws -> PluginPackage {
        var manifest = TestPlugin.manifest()
        if let number {
            manifest = manifest.replacingOccurrences(of: #"{"version": 1,"#, with: #"{"version": 1, "pluginVersion": "\#(number)","#)
        }
        var files = ["plugin.json": manifest, "main.js": script]
        if !readme.isEmpty {
            files["README.md"] = readme
        }
        return try PluginPackage.read(files)
    }

    private func versions() async throws -> [PluginVersion] {
        return try await PluginHistory(pluginID: id, storage: storage).versions()
    }

    @Test func keepsEachVersionThatIsInstalled() async throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        #expect(try await versions().isEmpty)

        let first = try makePackage(
            number: "1.0.0", script: TestPlugin.script + "\n", readme: "Writes notes.\r\n\n# Not a comment\n")
        let second = try makePackage(number: "1.1.0", script: TestPlugin.script + "\n// ä\n")
        #expect(try await storage.installVersion(first) == nil)
        #expect(try await storage.installVersion(second, note: " Added\na search ") == nil)
        // The same files again are no new version.
        #expect(try await storage.installVersion(second) == nil)

        let kept = try await versions()
        #expect(kept.map(\.number) == ["1.1.0", "1.0.0"])
        #expect(kept.map(\.note) == ["Added a search", "First version"])
        #expect(abs(kept[0].date.timeIntervalSinceNow) < 60)

        let history = try PluginHistory(pluginID: id, storage: storage)
        #expect(try await history.package(of: kept[1]) == first)
        #expect(try await history.package(of: kept[0]) == second)
        #expect(try await history.changes(in: kept[1]).map(\.path) == ["README.md", "main.js", "plugin.json"])
        let changes = try await history.changes(in: kept[0])
        #expect(changes.map(\.path) == ["README.md", "main.js", "plugin.json"])
        #expect(changes[1].addedCount == 1)
        #expect(changes[1].removedCount == 0)
    }

    @Test func goesBackByInstallingAnEarlierVersion() async throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        let first = try makePackage(number: nil)
        _ = try await storage.installVersion(first)
        _ = try await storage.installVersion(try makePackage(number: "2.0.0"))

        let earlier = try #require(try await versions().last)
        #expect(earlier.nameInSentence == "an earlier version")
        let package = try await PluginHistory(pluginID: id, storage: storage).package(of: earlier)
        _ = try await storage.installVersion(package, note: "Went back")

        #expect(storage.installedPlugins().first?.package == first)
        #expect(try await versions().map(\.note) == ["Went back", "Updated", "First version"])
    }

    @Test func keepsAPluginFromBeforeThereWereVersions() async throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        let old = try makePackage(number: nil)
        try storage.install(old)
        let installDate = Date(timeIntervalSince1970: 1_700_000_000)
        for name in ["plugin.json", "main.js"] {
            try FileManager.default.setAttributes(
                [.modificationDate: installDate],
                ofItemAtPath: storage.pluginsFolder.appendingPathComponent("\(id)/\(name)").path)
        }
        #expect(try await storage.installVersion(try makePackage(number: "1.0.0")) == nil)
        #expect(try await versions().map(\.note) == ["Updated", "Was already installed"])
        #expect(try await versions().last?.date == installDate)

        // Someone changes a file with another program.
        let script = storage.pluginsFolder.appendingPathComponent("\(id)/main.js")
        try "plugin({ view: () => text(\"Hi\") });".write(to: script, atomically: true, encoding: .utf8)
        try await storage.keepInstalledVersion(of: id)
        try await storage.keepInstalledVersion(of: id)
        #expect(try await versions().map(\.note) == ["Changed outside Crosscode", "Updated", "Was already installed"])
    }

    @Test func removingAPluginRemovesItsVersions() async throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        _ = try await storage.installVersion(try makePackage(number: "1.0.0"))
        try storage.removePlugin(id)
        #expect(try await versions().isEmpty)
        #expect(throws: CrosscodeError.self) { try PluginHistory(pluginID: "../outside", storage: storage) }
    }

    @Test func installsEvenWhenTheVersionCanNotBeKept() async throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        try FileManager.default.createDirectory(at: storage.folder, withIntermediateDirectories: true)
        // A file in the place of the folder.
        try "".write(to: storage.pluginVersionsFolder, atomically: true, encoding: .utf8)
        let package = try makePackage(number: "1.0.0")
        #expect(try await storage.installVersion(package) != nil)
        #expect(storage.installedPlugins().first?.package == package)
    }

    @Test func givesADraftTheNewestGuide() throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        let draft = try storage.makePluginDraft(sessionID: UUID(), previewProjectID: nil)
        let guide = draft.folder.appendingPathComponent("PLUGIN_GUIDE.md")
        try "Old".write(to: guide, atomically: true, encoding: .utf8)
        try storage.updateGuide(of: draft)
        #expect(try String(contentsOf: guide, encoding: .utf8) == PluginGuide.text)
    }
}
