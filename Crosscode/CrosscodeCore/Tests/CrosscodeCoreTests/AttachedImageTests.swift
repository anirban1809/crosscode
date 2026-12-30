import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct AttachedImageTests {
    @Test func keepsASmallPictureAsItIs() throws {
        let data = try TestPicture.make(width: 30, height: 20, typeName: "public.png")
        let draft = try DraftImage(name: "a.png", data: data)
        #expect(draft.data == data)
        #expect(draft.fileType == .png)
        #expect(draft.width == 30 && draft.height == 20)
    }

    @Test func makesALargePictureSmaller() throws {
        let data = try TestPicture.make(width: 4_000, height: 1_000, typeName: "public.png")
        let draft = try DraftImage(name: "a.png", data: data)
        #expect(draft.width == 2_000 && draft.height == 500)
    }

    @Test func changesKindsThatAgentsCannotRead() throws {
        let data = try TestPicture.make(width: 30, height: 20, typeName: "public.tiff")
        #expect(try DraftImage(name: "a.tiff", data: data).fileType == .png)
    }

    @Test func turnsAPhotoUpright() throws {
        let quarterTurn = 6
        let data = try TestPicture.make(width: 30, height: 20, typeName: "public.jpeg", orientation: quarterTurn)
        let draft = try DraftImage(name: "a.jpg", data: data)
        #expect(draft.width == 20 && draft.height == 30)
    }

    @Test func refusesOtherFiles() {
        #expect(throws: CrosscodeError.self) {
            _ = try DraftImage(name: "notes.png", data: Data("hello".utf8))
        }
    }

    @Test func savesSendsAndRemovesPictures() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let storage = Storage(folder: folder)
        let data = try TestPicture.make(width: 30, height: 20, typeName: "public.png")
        let images = try storage.saveImages([try DraftImage(name: "login page.png", data: data)])
        let path = images[0].path
        #expect(images[0].name == "login page.png")

        let input = try ClaudeCodeAgent.makeInput("What is this?", imagePaths: [path])
        #expect(input.hasSuffix("}\n"))
        let message = try #require(readJSONObject(input)?["message"] as? [String: Any])
        let parts = try #require(message["content"] as? [[String: Any]])
        let source = try #require(parts[0]["source"] as? [String: String])
        #expect(source == ["type": "base64", "media_type": "image/png", "data": data.base64EncodedString()])
        #expect(parts[1]["text"] as? String == "What is this?")
        #expect(try ClaudeCodeAgent.makeInput("Plain", imagePaths: []) == "Plain")

        let items = [ChatItem(.images(images))]
        #expect(items.transcript(maxCharacters: 500).contains("login page.png"))
        #expect(try JSONDecoder().decode([ChatItem].self, from: JSONEncoder().encode(items)) == items)
        storage.removeImages(in: items)
        #expect(!FileManager.default.fileExists(atPath: path))
    }

    @Test func addsPicturesToTheCommand() throws {
        let turn = ChatTurn(
            message: "x", canEditFiles: true, folder: "/tmp", modelID: nil, sessionID: nil, imagePaths: ["/a.png", "/b.png"])
        let claude = ClaudeCodeAgent.chatArguments(for: turn)
        #expect(claude.contains("--input-format"))
        let codex = CodexAgent.chatArguments(for: turn)
        // The last picture must be followed by an option. Otherwise Codex takes the "-" at the end as a picture.
        #expect(Array(codex[2...6]) == ["--image", "/a.png", "--image", "/b.png", "--json"])
    }
}
