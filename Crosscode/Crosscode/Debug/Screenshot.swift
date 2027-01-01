#if DEBUG
import AppKit

/// Saves a picture of the app's own window, filled with sample data:
///
///     Crosscode --screenshot /path/to/file.png --scene steps -appearance dark
///
/// Add `--terminal right` or `--terminal below` to also show the terminal there.
/// Add `-colorScheme nord` for another color scheme.
/// See screenshots.sh, which takes all of them.
@MainActor
struct Screenshot {
    var file: URL
    var scene: SampleData.Scene
    var size = NSSize(width: 1440, height: 900)
    /// Nil means that the terminal stays hidden.
    var terminalPlace: TerminalPlace?

    static func requested() -> Screenshot? {
        guard let path = value(after: "--screenshot") else {
            return nil
        }
        let scene = SampleData.Scene(rawValue: value(after: "--scene") ?? "") ?? .chat
        var screenshot = Screenshot(file: URL(fileURLWithPath: path), scene: scene)
        screenshot.terminalPlace = TerminalPlace(rawValue: value(after: "--terminal") ?? "")
        if CommandLine.arguments.contains("--small") {
            screenshot.size = Layout.smallestWindow
        }
        return screenshot
    }

    private static func value(after name: String) -> String? {
        let arguments = CommandLine.arguments
        guard let index = arguments.firstIndex(of: name), index + 1 < arguments.count else {
            return nil
        }
        return arguments[index + 1]
    }

    func take(of model: AppModel, overlays: Overlays) {
        SampleData.fill(model, scene: scene)
        model.terminals.sampleOutput = SampleData.terminalOutput
        if let terminalPlace {
            model.terminals.move(to: terminalPlace)
        }
        Task {
            // Give the window time to appear, then to settle at its new size.
            try? await Task.sleep(for: .seconds(1))
            guard let window = NSApp.windows.first(where: { $0.isVisible && $0.toolbar != nil }) else {
                fail("The window did not open.")
            }
            window.setFrame(NSRect(origin: .zero, size: size), display: true)
            if scene == .models || scene == .openRouter {
                overlays.requestedPopup = ModelButton.name
            } else if scene == .workPlace {
                overlays.requestedPopup = WorkPlaceMenu.name
            } else if scene == .branches {
                overlays.requestedPopup = BranchMenu.name
            } else if scene == .context {
                overlays.requestedPopup = ContextMeter.name
            } else if scene == .effort {
                overlays.requestedPopup = EffortMenu.name
            } else if scene == .permissions {
                overlays.requestedPopup = PermissionMenu.name
            } else if scene == .addMenu {
                overlays.requestedPopup = Composer.addMenuName
            } else if scene == .rewind {
                overlays.question = SampleData.rewindQuestion(model)
            } else if scene == .pluginInstall, let package = model.plugins.preview.package {
                model.plugins.installation = PluginBrowser.Installation(package: package)
            } else if scene == .commands, let session = model.selectedSession {
                model.drafts[session.id] = "/"
            } else if scene == .pluginMentions, let session = model.selectedSession {
                model.drafts[session.id] = "@"
            }
            try? await Task.sleep(for: .seconds(2))
            // Otherwise the text in the message box is shown as selected.
            window.makeFirstResponder(nil)
            try? await Task.sleep(for: .milliseconds(300))
            save(window)
            exit(0)
        }
    }

    private func save(_ window: NSWindow) {
        let picture = NSImage(size: window.frame.size)
        let scale = 2.0
        guard let bitmap = NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: Int(window.frame.width * scale), pixelsHigh: Int(window.frame.height * scale),
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else {
            fail("Could not make the picture.")
        }
        bitmap.size = window.frame.size
        picture.addRepresentation(bitmap)

        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
        if let frameView = window.contentView?.superview {
            draw(frameView, relativeTo: window)
        }
        NSGraphicsContext.restoreGraphicsState()

        do {
            try bitmap.representation(using: .png, properties: [:])?.write(to: file)
        } catch {
            fail(error.localizedDescription)
        }
    }

    private func draw(_ view: NSView, relativeTo window: NSWindow) {
        guard let picture = view.bitmapImageRepForCachingDisplay(in: view.bounds) else {
            return
        }
        view.cacheDisplay(in: view.bounds, to: picture)
        picture.draw(
            in: place(of: view, in: window), from: .zero, operation: .sourceOver,
            fraction: 1, respectFlipped: false, hints: nil)
    }

    private func place(of view: NSView, in window: NSWindow) -> NSRect {
        guard let viewWindow = view.window else {
            return .zero
        }
        let onScreen = viewWindow.convertToScreen(view.convert(view.bounds, to: nil))
        return onScreen.offsetBy(dx: -window.frame.minX, dy: -window.frame.minY)
    }

    private func fail(_ message: String) -> Never {
        FileHandle.standardError.write(Data("Screenshot failed: \(message)\n".utf8))
        exit(1)
    }
}
#endif
