import Foundation
import ImageIO
import UniformTypeIdentifiers

/// A picture that belongs to a message in a conversation.
public struct AttachedImage: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    /// The name of the file that the user added, such as "login page.png".
    public var name: String
    /// Crosscode's own copy, so the conversation stays complete when the user moves the original.
    public var path: String
    public var width: Int
    public var height: Int
}

/// A picture in the message box. It is only saved to disk when the user sends the message.
public struct DraftImage: Identifiable, Equatable, Sendable {
    /// Both agents refuse a request that is too large, so a message can't have more pictures than this.
    public static let maxImagesPerMessage = 8

    /// Agents make larger pictures smaller themselves, so sending more would only take longer.
    static let maxSidePixels = 2_000
    static let maxFileBytes = 2_500_000
    private static let photoQuality = 0.85

    public var id = UUID()
    public var name: String
    public var data: Data
    public var fileType: ImageFileType
    public var width: Int
    public var height: Int

    /// Reads a picture of any kind that macOS knows. Makes it smaller, or turns it into
    /// a common kind of file, when an agent could not use it as it is.
    public init(name: String, data originalData: Data) throws {
        guard let source = CGImageSourceCreateWithData(originalData as CFData, nil),
              let typeName = CGImageSourceGetType(source),
              let details = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let originalWidth = details[kCGImagePropertyPixelWidth] as? Int,
              let originalHeight = details[kCGImagePropertyPixelHeight] as? Int else {
            throw CrosscodeError("\"\(name)\" is not a picture that Crosscode can read.")
        }
        self.name = name

        let isSmallEnough = max(originalWidth, originalHeight) <= DraftImage.maxSidePixels
            && originalData.count <= DraftImage.maxFileBytes
        // Photos can be stored on their side, with a note that says how to turn them. Agents may not read that note.
        let orientation = details[kCGImagePropertyOrientation] as? Int ?? 1
        let isUpright = orientation == 1
        if let knownType = ImageFileType(typeName: typeName as String), isSmallEnough, isUpright {
            data = originalData
            fileType = knownType
            width = originalWidth
            height = originalHeight
            return
        }

        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: min(max(originalWidth, originalHeight), DraftImage.maxSidePixels)
        ]
        guard let picture = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else {
            throw CrosscodeError("\"\(name)\" is not a picture that Crosscode can read.")
        }
        width = picture.width
        height = picture.height

        // PNG keeps the text in a screenshot sharp. It gets too large for photos.
        if let pngData = DraftImage.encode(picture, as: .png), pngData.count <= DraftImage.maxFileBytes {
            data = pngData
            fileType = .png
        } else if let jpegData = DraftImage.encode(picture, as: .jpeg) {
            data = jpegData
            fileType = .jpeg
        } else {
            throw CrosscodeError("Crosscode could not prepare \"\(name)\" for the agent.")
        }
    }

    private static func encode(_ picture: CGImage, as fileType: ImageFileType) -> Data? {
        let data = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(data, fileType.typeName as CFString, 1, nil) else {
            return nil
        }
        let options = [kCGImageDestinationLossyCompressionQuality: photoQuality]
        CGImageDestinationAddImage(destination, picture, options as CFDictionary)
        return CGImageDestinationFinalize(destination) ? data as Data : nil
    }
}

/// The kinds of picture files that both agents accept.
public enum ImageFileType: String, CaseIterable, Sendable {
    case png
    case jpeg
    case gif
    case webp

    /// The name that macOS uses, such as "public.png".
    var typeName: String {
        switch self {
        case .png: return UTType.png.identifier
        case .jpeg: return UTType.jpeg.identifier
        case .gif: return UTType.gif.identifier
        case .webp: return UTType.webP.identifier
        }
    }

    /// The name that web services use.
    var mediaType: String { return "image/\(rawValue)" }

    init?(typeName: String) {
        guard let match = ImageFileType.allCases.first(where: { $0.typeName == typeName }) else {
            return nil
        }
        self = match
    }
}

extension Storage {
    /// Pictures that the user sent to an agent.
    var imagesFolder: URL {
        return folder.appendingPathComponent("images")
    }

    public func saveImages(_ drafts: [DraftImage]) throws -> [AttachedImage] {
        if drafts.isEmpty {
            return []
        }
        try FileManager.default.createDirectory(at: imagesFolder, withIntermediateDirectories: true)
        var images: [AttachedImage] = []
        for draft in drafts {
            let fileName = "\(draft.id.uuidString.lowercased()).\(draft.fileType.rawValue)"
            let file = imagesFolder.appendingPathComponent(fileName)
            try draft.data.write(to: file, options: .atomic)
            images.append(AttachedImage(
                id: draft.id, name: draft.name, path: file.path, width: draft.width, height: draft.height))
        }
        return images
    }

    /// Turns pictures that were sent back into pictures for the message box.
    /// Leaves out pictures whose file is gone.
    public func readImages(_ images: [AttachedImage]) -> [DraftImage] {
        var drafts: [DraftImage] = []
        for image in images {
            if let data = try? Data(contentsOf: URL(fileURLWithPath: image.path)),
               let draft = try? DraftImage(name: image.name, data: data) {
                drafts.append(draft)
            }
        }
        return drafts
    }

    /// Removes Crosscode's copies of the pictures in a conversation.
    public func removeImages(in items: [ChatItem]) {
        for item in items {
            guard case .images(let images) = item.content else {
                continue
            }
            for image in images {
                // A file that is already gone needs no more work.
                try? FileManager.default.removeItem(atPath: image.path)
            }
        }
    }
}
