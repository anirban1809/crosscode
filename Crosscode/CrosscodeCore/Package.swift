// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "CrosscodeCore",
    platforms: [.macOS(.v14)],
    products: [
        .library(name: "CrosscodeCore", targets: ["CrosscodeCore"])
    ],
    targets: [
        // The terminal engine from the Ghostty project. It keeps track of what is
        // on a terminal's screen. Crosscode does the drawing itself.
        .binaryTarget(
            name: "GhosttyVt",
            url: "https://release.files.ghostty.org/libghostty-vt/1.1.0/ghostty-vt-1.1.0.xcframework.zip",
            checksum: "b5f38b438b152a9814ecb17b97b8303e61a56533613034f4486af4395def236a"
        ),
        // Starts the shell of a terminal. It is in C, and ShellStart.c explains why.
        .target(name: "ShellStart"),
        .target(name: "CrosscodeCore", dependencies: ["GhosttyVt", "ShellStart"]),
        // Runs a plugin's script in the tests. The app starts a second copy of itself for that.
        .executableTarget(name: "PluginTestHelper", dependencies: ["CrosscodeCore"]),
        .testTarget(name: "CrosscodeCoreTests", dependencies: ["CrosscodeCore", "PluginTestHelper"])
    ],
    swiftLanguageModes: [.v5]
)
