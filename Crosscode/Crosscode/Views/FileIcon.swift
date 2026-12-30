import CrosscodeCore
import SwiftUI

/// The small picture in front of a file name. Programming languages get a tile with
/// one or two letters. Other files get a picture of what is in them.
struct FileIcon: View {
    var path: String

    var body: some View {
        let look = FileLook.of(FileTree.name(of: path))
        let color = Theme.colors[keyPath: look.color]
        Group {
            switch look.picture {
            case .letters(let letters):
                Text(letters)
                    .font(.system(size: letters.count == 1 ? 10 : 8.5, weight: .bold, design: .rounded))
                    .fixedSize()
                    .frame(width: 16, height: 16)
                    .background(color.opacity(0.17), in: RoundedRectangle(cornerRadius: 4))
            case .symbol(let name):
                Image(systemName: name).font(.system(size: 12))
            }
        }
        .foregroundStyle(color)
        .frame(width: FileIcon.width)
        .accessibilityHidden(true)
    }

    /// All icons are equally wide, so that the names line up.
    static let width: CGFloat = 18
}

struct FolderIcon: View {
    var body: some View {
        Image(systemName: "folder.fill")
            .font(.system(size: 12))
            .foregroundStyle(Theme.folderIcon)
            .frame(width: FileIcon.width)
            .accessibilityHidden(true)
    }
}

/// Which icon belongs to a file.
private struct FileLook {
    enum Picture {
        case letters(String)
        /// The name of one of Apple's symbols.
        case symbol(String)
    }

    var picture: Picture
    /// Which color of the color scheme to use. The user can choose another scheme at any time.
    var color: KeyPath<ThemeColors, Color>

    static func of(_ fileName: String) -> FileLook {
        let name = fileName.lowercased()
        if let look = looksByName[name] {
            return look
        }
        // Examples: ".env.local" and "Dockerfile.dev"
        if name.hasPrefix(".env") {
            return settings
        }
        if name.hasPrefix("dockerfile") {
            return container
        }
        let ending = (name as NSString).pathExtension
        return looksByEnding[ending] ?? FileLook(picture: .symbol("doc"), color: \.faint)
    }

    private static func letters(_ letters: String, _ color: KeyPath<ThemeColors, Color>) -> FileLook {
        return FileLook(picture: .letters(letters), color: color)
    }

    private static func symbol(_ name: String, _ color: KeyPath<ThemeColors, Color>) -> FileLook {
        return FileLook(picture: .symbol(name), color: color)
    }

    private static let settings = symbol("gearshape", \.soft)
    private static let container = symbol("shippingbox", \.blueIcon)
    private static let git = symbol("arrow.triangle.branch", \.orangeIcon)
    private static let lock = symbol("lock", \.faint)
    private static let license = symbol("checkmark.seal", \.yellowIcon)
    private static let commands = symbol("terminal", \.greenIcon)
    private static let image = symbol("photo", \.purpleIcon)
    private static let video = symbol("film", \.pinkIcon)
    private static let sound = symbol("waveform", \.pinkIcon)
    private static let font = symbol("textformat", \.redIcon)
    private static let archive = symbol("archivebox", \.yellowIcon)
    private static let table = symbol("tablecells", \.greenIcon)
    private static let database = symbol("cylinder.split.1x2", \.pinkIcon)
    private static let text = symbol("doc.text", \.soft)
    private static let markdown = symbol("text.alignleft", \.blueIcon)
    private static let json = symbol("curlybraces", \.yellowIcon)
    private static let markup = symbol("chevron.left.forwardslash.chevron.right", \.orangeIcon)
    private static let styles = symbol("paintbrush", \.blueIcon)

    /// Files that are known by their whole name. All in lowercase.
    private static let looksByName: [String: FileLook] = [
        "makefile": commands, "justfile": commands,
        "docker-compose.yml": container, "docker-compose.yaml": container, "compose.yml": container,
        "compose.yaml": container, ".dockerignore": container,
        ".gitignore": git, ".gitattributes": git, ".gitmodules": git,
        "license": license, "license.md": license, "license.txt": license,
        "go.mod": symbol("shippingbox", \.tealIcon), "go.sum": lock,
        "package.json": symbol("shippingbox", \.redIcon),
        "package-lock.json": lock, "yarn.lock": lock, "pnpm-lock.yaml": lock,
        ".editorconfig": settings, ".npmrc": settings, ".nvmrc": settings, ".prettierrc": settings, ".eslintrc": settings
    ]

    /// Files that are known by the end of their name.
    private static let looksByEnding: [String: FileLook] = [
        "go": letters("Go", \.tealIcon),
        "swift": symbol("swift", \.orangeIcon),
        "js": letters("JS", \.yellowIcon), "mjs": letters("JS", \.yellowIcon), "cjs": letters("JS", \.yellowIcon),
        "ts": letters("TS", \.blueIcon), "mts": letters("TS", \.blueIcon), "cts": letters("TS", \.blueIcon),
        "jsx": symbol("atom", \.yellowIcon), "tsx": symbol("atom", \.blueIcon),
        "vue": letters("V", \.greenIcon), "svelte": letters("S", \.redIcon), "astro": letters("A", \.purpleIcon),
        "py": letters("Py", \.blueIcon), "ipynb": letters("Py", \.orangeIcon),
        "rb": letters("Rb", \.redIcon), "rs": letters("Rs", \.orangeIcon), "php": letters("P", \.purpleIcon),
        "java": letters("J", \.redIcon), "kt": letters("K", \.purpleIcon), "kts": letters("K", \.purpleIcon),
        "scala": letters("Sc", \.redIcon), "dart": letters("D", \.tealIcon), "lua": letters("L", \.blueIcon),
        "ex": letters("Ex", \.purpleIcon), "exs": letters("Ex", \.purpleIcon), "zig": letters("Z", \.yellowIcon),
        "c": letters("C", \.blueIcon), "h": letters("H", \.purpleIcon), "hpp": letters("H", \.purpleIcon),
        "cpp": letters("C+", \.blueIcon), "cc": letters("C+", \.blueIcon), "cs": letters("C#", \.greenIcon),
        "m": letters("M", \.blueIcon), "mm": letters("M", \.blueIcon), "r": letters("R", \.blueIcon),
        "tf": letters("Tf", \.purpleIcon), "proto": letters("Pb", \.greenIcon), "graphql": letters("G", \.pinkIcon),
        "html": markup, "htm": markup, "xml": markup, "plist": markup,
        "css": styles, "scss": symbol("paintbrush", \.pinkIcon), "sass": symbol("paintbrush", \.pinkIcon),
        "less": symbol("paintbrush", \.purpleIcon),
        "json": json, "jsonc": json, "jsonl": json,
        "yaml": letters("Y", \.redIcon), "yml": letters("Y", \.redIcon), "toml": letters("T", \.orangeIcon),
        "ini": settings, "conf": settings, "cfg": settings, "xcconfig": settings, "properties": settings,
        "md": markdown, "mdx": markdown, "txt": text, "log": text, "rst": text,
        "pdf": symbol("doc.richtext", \.redIcon),
        "sh": commands, "bash": commands, "zsh": commands, "fish": commands, "ps1": commands, "bat": commands,
        "sql": database, "db": database, "sqlite": database, "prisma": database,
        "csv": table, "tsv": table, "xlsx": table,
        "png": image, "jpg": image, "jpeg": image, "gif": image, "webp": image, "heic": image, "ico": image,
        "svg": symbol("scribble", \.orangeIcon),
        "mp4": video, "mov": video, "webm": video, "mp3": sound, "wav": sound, "m4a": sound,
        "ttf": font, "otf": font, "woff": font, "woff2": font,
        "zip": archive, "gz": archive, "tar": archive, "tgz": archive,
        "lock": lock, "pem": symbol("key", \.yellowIcon), "key": symbol("key", \.yellowIcon)
    ]
}
