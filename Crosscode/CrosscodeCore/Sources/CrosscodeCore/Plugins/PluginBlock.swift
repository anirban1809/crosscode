import Foundation

/// One part of what a UI plugin shows. The script describes the blocks, and the app draws them.
/// PluginScriptLibrary.swift has the functions with which a script makes them.
public indirect enum PluginBlock: Equatable, Sendable {
    // Layout
    case column([PluginBlock])
    case row([PluginBlock])
    case card([PluginBlock])
    case section(title: String, [PluginBlock])
    case split(left: PluginBlock, right: PluginBlock)
    case line
    // Text
    case text(String, TextStyle)
    case markdown(String)
    case code(String)
    case diff(String)
    case note(String)
    case progress(Double)
    case loading(String)
    // Input
    case field(Input, example: String, isLong: Bool)
    case choice(Input, options: [String])
    case toggle(Input)
    case number(Input, smallest: Double, largest: Double, step: Double)
    case checkbox(label: String, isOn: Bool, Action)
    // Actions
    case button(title: String, Action, isMain: Bool, isEnabled: Bool)
    case link(title: String, Action)
    case menu(title: String, [MenuChoice])
    // Data
    case list(Input, [ListItem])
    case table(Input, columns: [String], [TableRow])

    public enum TextStyle: String, Decodable, Sendable {
        case normal, title, heading, soft, code, good, bad
    }

    /// Something that changes a value in the state of the script.
    public struct Input: Equatable, Sendable {
        public var label: String
        /// The name in the state. Empty for a list or table in which nothing can be chosen.
        public var name: String
        public var value: PluginValue
        /// The action to run after each change.
        public var changeAction: String?
    }

    public struct Action: Equatable, Sendable {
        public var name: String
        public var argument: PluginValue
    }

    public struct MenuChoice: Equatable, Sendable {
        public var title: String
        public var action: Action
    }

    public struct ListItem: Decodable, Equatable, Sendable {
        public var id: String
        public var title: String
        public var details: String?
        public var note: String?
        public var color: Color?
    }

    public struct TableRow: Decodable, Equatable, Sendable {
        public var id: String
        public var cells: [String]
    }

    public enum Color: String, Decodable, Sendable {
        case green, yellow, orange, red, blue, purple, gray
    }
}

extension PluginBlock: Decodable {
    private enum Key: String, CodingKey {
        case block, children, title, left, right, text, style, value, label, name, example, options
        case smallest, largest, step, isOn, action, argument, isMain, isEnabled, choices, items, columns, rows
        case changeAction, isLong
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Key.self)

        func text(_ key: Key) throws -> String {
            return try values.decode(String.self, forKey: key)
        }
        func children() throws -> [PluginBlock] {
            return try values.decode([PluginBlock].self, forKey: .children)
        }
        func input() throws -> Input {
            return Input(
                label: try values.decodeIfPresent(String.self, forKey: .label) ?? "",
                name: try values.decodeIfPresent(String.self, forKey: .name) ?? "",
                value: try values.decodeIfPresent(PluginValue.self, forKey: .value) ?? .nothing,
                changeAction: try values.decodeIfPresent(String.self, forKey: .changeAction))
        }

        let kind = try text(.block)
        switch kind {
        case "column": self = .column(try children())
        case "row": self = .row(try children())
        case "card": self = .card(try children())
        case "section": self = .section(title: try text(.title), try children())
        case "split":
            self = .split(
                left: try values.decode(PluginBlock.self, forKey: .left),
                right: try values.decode(PluginBlock.self, forKey: .right))
        case "line": self = .line
        case "text": self = .text(try text(.text), try values.decode(TextStyle.self, forKey: .style))
        case "markdown": self = .markdown(try text(.text))
        case "code": self = .code(try text(.text))
        case "diff": self = .diff(try text(.text))
        case "note": self = .note(try text(.text))
        case "loading": self = .loading(try text(.text))
        case "progress": self = .progress(try values.decode(Double.self, forKey: .value))
        case "field":
            self = .field(
                try input(), example: try text(.example), isLong: try values.decode(Bool.self, forKey: .isLong))
        case "choice":
            self = .choice(try input(), options: try values.decode([String].self, forKey: .options))
        case "toggle": self = .toggle(try input())
        case "number":
            self = .number(
                try input(), smallest: try values.decode(Double.self, forKey: .smallest),
                largest: try values.decode(Double.self, forKey: .largest),
                step: try values.decode(Double.self, forKey: .step))
        case "checkbox":
            self = .checkbox(
                label: try text(.label), isOn: try values.decode(Bool.self, forKey: .isOn), try Action(from: decoder))
        case "button":
            self = .button(
                title: try text(.title), try Action(from: decoder),
                isMain: try values.decode(Bool.self, forKey: .isMain),
                isEnabled: try values.decode(Bool.self, forKey: .isEnabled))
        case "link": self = .link(title: try text(.title), try Action(from: decoder))
        case "menu":
            self = .menu(title: try text(.title), try values.decode([MenuChoice].self, forKey: .choices))
        case "list": self = .list(try input(), try values.decode([ListItem].self, forKey: .items))
        case "table":
            self = .table(
                try input(), columns: try values.decode([String].self, forKey: .columns),
                try values.decode([TableRow].self, forKey: .rows))
        default:
            throw CrosscodeError("Crosscode has no block with the name \"\(kind)\".")
        }
    }
}

extension PluginBlock.Action: Decodable {
    private enum Key: String, CodingKey {
        case action, argument
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Key.self)
        name = try values.decode(String.self, forKey: .action)
        argument = try values.decodeIfPresent(PluginValue.self, forKey: .argument) ?? .nothing
    }
}

extension PluginBlock.MenuChoice: Decodable {
    private enum Key: String, CodingKey {
        case title
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Key.self)
        title = try values.decode(String.self, forKey: .title)
        action = try PluginBlock.Action(from: decoder)
    }
}
