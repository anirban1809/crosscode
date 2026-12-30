import Foundation

/// Any value that a plugin's script can hold. The names follow the everyday words for them.
public enum PluginValue: Codable, Equatable, Hashable, Sendable {
    case nothing
    case yesOrNo(Bool)
    case number(Double)
    case text(String)
    case list([PluginValue])
    case fields([String: PluginValue])

    public init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if container.decodeNil() {
            self = .nothing
        } else if let value = try? container.decode(Bool.self) {
            self = .yesOrNo(value)
        } else if let value = try? container.decode(Double.self) {
            self = .number(value)
        } else if let value = try? container.decode(String.self) {
            self = .text(value)
        } else if let value = try? container.decode([PluginValue].self) {
            self = .list(value)
        } else {
            self = .fields(try container.decode([String: PluginValue].self))
        }
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        switch self {
        case .nothing: try container.encodeNil()
        case .yesOrNo(let value): try container.encode(value)
        case .number(let value): try container.encode(value)
        case .text(let value): try container.encode(value)
        case .list(let values): try container.encode(values)
        case .fields(let values): try container.encode(values)
        }
    }

    /// Nil when this is not a text.
    public var text: String? {
        guard case .text(let value) = self else {
            return nil
        }
        return value
    }

    /// Reads the text that JavaScript makes with JSON.stringify.
    static func read(json: String) throws -> PluginValue {
        return try JSONDecoder().decode(PluginValue.self, from: Data(json.utf8))
    }

    func json() throws -> String {
        return String(decoding: try JSONEncoder().encode(self), as: UTF8.self)
    }
}
