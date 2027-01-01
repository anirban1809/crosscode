import CrosscodeCore
import SwiftUI

/// Asks the user whether the agent may do something. The agent waits for the answer.
struct PermissionCard: View {
    var request: PermissionRequest
    /// How many other requests come after this one.
    var waitingCount: Int
    var onAnswer: (PermissionAnswer) -> Void

    private let maxDetailsHeight: CGFloat = 180

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            VStack(alignment: .leading, spacing: 4) {
                Text(request.title).font(.system(size: 14, weight: .semibold))
                if !request.note.isEmpty {
                    Text(request.note)
                        .font(.system(size: 13))
                        .foregroundStyle(Theme.soft)
                        .textSelection(.enabled)
                }
            }
            if !request.details.isEmpty {
                details
            }
            HStack(spacing: 10) {
                if waitingCount > 0 {
                    Text("\(waitingCount) more after this")
                        .font(.system(size: 12.5))
                        .foregroundStyle(Theme.soft)
                }
                Spacer()
                Button(request.kind == .plan ? "Not yet" : "Deny") { onAnswer(.deny) }
                    .buttonStyle(MainButtonStyle())
                Button(request.kind == .plan ? "Start" : "Allow") { onAnswer(.allow) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            }
        }
        .padding(Layout.cardMargin)
        .background(Theme.raised, in: RoundedRectangle(cornerRadius: Layout.cardCorner))
        .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.border) }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("The agent asks for permission")
    }

    /// Short text gets a small box. Long text scrolls, so that the user can always read all of it.
    private var details: some View {
        ViewThatFits(in: .vertical) {
            detailsText
            ScrollView { detailsText }
        }
        .frame(maxHeight: maxDetailsHeight)
        .fixedSize(horizontal: false, vertical: true)
        .background(Theme.codeBlock, in: RoundedRectangle(cornerRadius: Layout.rowCorner))
    }

    private var detailsText: some View {
        Text(request.details)
            .font(Theme.code(12))
            .textSelection(.enabled)
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
    }
}
