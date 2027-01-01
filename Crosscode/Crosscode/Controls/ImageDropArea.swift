import AppKit
import CrosscodeCore
import SwiftUI
import UniformTypeIdentifiers

/// A picture that the user dropped, before Crosscode has read it.
struct DroppedImage: Sendable {
    enum Content: Sendable {
        case file(URL)
        case data(Data)
    }

    var name: String
    var content: Content

    /// Can take a moment for a large picture, so call it away from the main thread.
    func makeDraft() throws -> DraftImage {
        switch content {
        case .file(let url): return try DraftImage(name: name, data: Data(contentsOf: url))
        case .data(let data): return try DraftImage(name: name, data: data)
        }
    }
}

/// Files that the user wants to add to a message. Pictures are sent along, and of others only the path.
struct AddedFiles {
    var images: [DroppedImage] = []
    var otherPaths: [String] = []

    init(_ files: [URL]) {
        for file in files {
            if Self.isImage(file) {
                images.append(DroppedImage(name: file.lastPathComponent, content: .file(file)))
            } else {
                otherPaths.append(file.path)
            }
        }
    }

    private static func isImage(_ file: URL) -> Bool {
        guard let type = UTType(filenameExtension: file.pathExtension) else {
            return false
        }
        // An SVG file is a drawing written as text. Agents read it like code.
        return type.conforms(to: .image) && !type.conforms(to: .svg)
    }
}

/// Lies on top of the message box and accepts files that the user drags onto it.
///
/// The drop support of SwiftUI does not work here. While the user types, macOS puts its own
/// text view in the box, and that would take the file and type its path into the message.
struct ImageDropArea: NSViewRepresentable {
    var onHover: (Bool) -> Void
    var onDropImages: ([DroppedImage]) -> Void
    /// Gets the paths of files that are not pictures.
    var onDropOtherFiles: ([String]) -> Void

    func makeNSView(context: Context) -> ImageDropView {
        return ImageDropView()
    }

    func updateNSView(_ view: ImageDropView, context: Context) {
        view.onHover = onHover
        view.onDropImages = onDropImages
        view.onDropOtherFiles = onDropOtherFiles
    }
}

final class ImageDropView: NSView {
    var onHover: (Bool) -> Void = { _ in }
    var onDropImages: ([DroppedImage]) -> Void = { _ in }
    var onDropOtherFiles: ([String]) -> Void = { _ in }

    /// Pictures from a web page or another app come without a file.
    private static let imageDataTypes: [NSPasteboard.PasteboardType] = [.png, .tiff]
    private static let nameOfImageWithoutFile = "Picture"

    init() {
        super.init(frame: .zero)
        // Some apps, such as Photos, only promise a file and make it after the drop.
        let promisedFileTypes = NSFilePromiseReceiver.readableDraggedTypes.map { NSPasteboard.PasteboardType($0) }
        registerForDraggedTypes([.fileURL] + Self.imageDataTypes + promisedFileTypes)
    }

    required init?(coder: NSCoder) {
        fatalError("This view is only made in code.")
    }

    /// Lets all clicks through to the message box. Dragged files still arrive here.
    override func hitTest(_ point: NSPoint) -> NSView? {
        return nil
    }

    // MARK: Dragging

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        onHover(true)
        return .copy
    }

    override func draggingExited(_ sender: NSDraggingInfo?) {
        onHover(false)
    }

    override func draggingEnded(_ sender: NSDraggingInfo) {
        onHover(false)
    }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        onHover(false)
        return accept(sender.draggingPasteboard)
    }

    /// Returns false when there is nothing that Crosscode can use.
    func accept(_ pasteboard: NSPasteboard) -> Bool {
        let options: [NSPasteboard.ReadingOptionKey: Any] = [.urlReadingFileURLsOnly: true]
        let files = pasteboard.readObjects(forClasses: [NSURL.self], options: options) as? [URL] ?? []
        if !files.isEmpty {
            acceptFiles(files)
            return true
        }

        for type in Self.imageDataTypes {
            if let data = pasteboard.data(forType: type) {
                onDropImages([DroppedImage(name: Self.nameOfImageWithoutFile, content: .data(data))])
                return true
            }
        }

        let promises = pasteboard.readObjects(forClasses: [NSFilePromiseReceiver.self]) as? [NSFilePromiseReceiver] ?? []
        for promise in promises {
            receive(promise)
        }
        return !promises.isEmpty
    }

    private func acceptFiles(_ files: [URL]) {
        let addedFiles = AddedFiles(files)
        if !addedFiles.images.isEmpty {
            onDropImages(addedFiles.images)
        }
        if !addedFiles.otherPaths.isEmpty {
            onDropOtherFiles(addedFiles.otherPaths)
        }
    }

    /// Waits for the other app to make the file, then reads it.
    private func receive(_ promise: NSFilePromiseReceiver) {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-drop-\(UUID().uuidString)")
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        } catch {
            NSSound.beep()
            return
        }
        let onDropImages = onDropImages
        promise.receivePromisedFiles(atDestination: folder, options: [:], operationQueue: OperationQueue()) { file, error in
            let data = try? Data(contentsOf: file)
            // The picture is in memory now, so the file is not needed any more.
            try? FileManager.default.removeItem(at: folder)
            DispatchQueue.main.async {
                guard error == nil, let data else {
                    NSSound.beep()
                    return
                }
                onDropImages([DroppedImage(name: file.lastPathComponent, content: .data(data))])
            }
        }
    }
}
