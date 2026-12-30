import AppKit
import CrosscodeCore
import SwiftUI

/// Small versions of the pictures in the message box. Each has a button to remove it.
struct DraftImageRow: View {
    var images: [DraftImage]
    var onRemove: (DraftImage) -> Void
    private let sideLength: CGFloat = 60

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 10) {
                ForEach(images) { image in
                    LoadedImage { NSImage(data: image.data) }
                        .frame(width: sideLength, height: sideLength)
                        .clipShape(RoundedRectangle(cornerRadius: 10))
                        .overlay { RoundedRectangle(cornerRadius: 10).strokeBorder(Theme.border) }
                        .tip(image.name)
                        .accessibilityLabel("Picture: \(image.name)")
                        .overlay(alignment: .topTrailing) { removeButton(image) }
                }
            }
            // Room for the buttons, which stick out a little.
            .padding([.top, .trailing], 6)
        }
        .scrollIndicators(.never)
        .padding(.horizontal, 14)
        .padding(.top, 8)
    }

    private func removeButton(_ image: DraftImage) -> some View {
        Button {
            onRemove(image)
        } label: {
            Image(systemName: "xmark")
                .font(.system(size: 8, weight: .bold))
                .foregroundStyle(Theme.onInk)
                .frame(width: 18, height: 18)
                .background(Theme.ink, in: Circle())
        }
        .buttonStyle(.plain)
        .offset(x: 6, y: -6)
        .tip("Remove the picture")
        .accessibilityLabel("Remove \(image.name)")
    }
}

/// The pictures that the user sent with a message. A click opens one in its own app.
struct SentImages: View {
    var images: [AttachedImage]
    private let largestSide: CGFloat = 280
    private let tileSide: CGFloat = 120
    private let spacing: CGFloat = 8

    var body: some View {
        Group {
            if images.count == 1 {
                let size = sizeOfSingleImage(images[0])
                button(images[0], width: size.width, height: size.height)
            } else {
                // The chat next to the code can be too narrow for the longer rows.
                ViewThatFits(in: .horizontal) {
                    rows(imagesPerRow: 4)
                    rows(imagesPerRow: 2)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .trailing)
    }

    private func rows(imagesPerRow: Int) -> some View {
        VStack(alignment: .trailing, spacing: spacing) {
            ForEach(Array(stride(from: 0, to: images.count, by: imagesPerRow)), id: \.self) { start in
                HStack(spacing: spacing) {
                    ForEach(images[start..<min(start + imagesPerRow, images.count)]) { image in
                        button(image, width: tileSide, height: tileSide)
                    }
                }
            }
        }
    }

    /// Small pictures keep their own size.
    private func sizeOfSingleImage(_ image: AttachedImage) -> CGSize {
        let longestSide = CGFloat(max(image.width, image.height, 1))
        let scale = min(largestSide / longestSide, 1)
        return CGSize(width: CGFloat(image.width) * scale, height: CGFloat(image.height) * scale)
    }

    private func button(_ image: AttachedImage, width: CGFloat, height: CGFloat) -> some View {
        Button {
            NSWorkspace.shared.open(URL(fileURLWithPath: image.path))
        } label: {
            LoadedImage { NSImage(contentsOfFile: image.path) }
                .frame(width: width, height: height)
                .clipShape(RoundedRectangle(cornerRadius: 12))
                .overlay { RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.border) }
        }
        .buttonStyle(.plain)
        .tip(image.name)
        .accessibilityLabel("Open picture: \(image.name)")
    }
}

/// Fills its frame with a picture. Loads the picture once, because the views around it
/// are drawn again for every word that an agent writes.
private struct LoadedImage: View {
    var load: () -> NSImage?
    @State private var picture: NSImage?

    var body: some View {
        // The empty color decides the size. A picture would otherwise push its frame wider.
        Theme.track
            .overlay {
                if let picture {
                    Image(nsImage: picture).resizable().scaledToFill()
                } else {
                    Image(systemName: "photo").foregroundStyle(Theme.faint)
                }
            }
            .contentShape(Rectangle())
            .onAppear { picture = load() }
    }
}
