import Foundation

/// One limit of a plan, for example how much can be used in 5 hours or in a week.
public struct UsageLimit: Equatable, Sendable {
    public var lengthMinutes: Int
    /// From 0 to 100.
    public var usedPercent: Double
    public var resetsAt: Date?

    static let minutesPerHour = 60
    static let minutesPerDay = 24 * minutesPerHour
    static let fiveHours = 5 * minutesPerHour
    static let week = 7 * minutesPerDay

    public init(lengthMinutes: Int, usedPercent: Double, resetsAt: Date? = nil) {
        self.lengthMinutes = lengthMinutes
        self.usedPercent = usedPercent
        self.resetsAt = resetsAt
    }

    /// Plans differ in the length of their limits, so the name comes from the length.
    public var name: String {
        if lengthMinutes == UsageLimit.week {
            return "Weekly"
        }
        if lengthMinutes >= UsageLimit.minutesPerDay {
            let days = lengthMinutes / UsageLimit.minutesPerDay
            return days == 1 ? "Daily" : "\(days) days"
        }
        let hours = lengthMinutes / UsageLimit.minutesPerHour
        return hours == 1 ? "1 hour" : "\(hours) hours"
    }

    // MARK: Reading what the agents report

    /// Claude Code reports the used share as a fraction: 0.62 means 62%.
    static func readClaudeCode(_ event: [String: Any]) -> [UsageLimit] {
        let info = event["rate_limit_info"] as? [String: Any]
        let windows = info?["unifiedWindows"] as? [String: Any]
        let lengths = [("five_hour", fiveHours), ("seven_day", week)]
        var limits: [UsageLimit] = []
        for (name, length) in lengths {
            guard let window = windows?[name] as? [String: Any],
                  let fraction = window["utilization"] as? Double else {
                continue
            }
            limits.append(UsageLimit(
                lengthMinutes: length, usedPercent: fraction * 100, resetsAt: readDate(window["resetsAt"])))
        }
        return limits
    }

    /// Codex reports one or two limits, and how long each of them is.
    static func readCodex(_ line: String) -> [UsageLimit] {
        let result = readJSONObject(line)?["result"] as? [String: Any]
        let windows = result?["rateLimits"] as? [String: Any]
        var limits: [UsageLimit] = []
        for name in ["primary", "secondary"] {
            guard let window = windows?[name] as? [String: Any],
                  let usedPercent = window["usedPercent"] as? Double,
                  let length = window["windowDurationMins"] as? Int else {
                continue
            }
            limits.append(UsageLimit(
                lengthMinutes: length, usedPercent: usedPercent, resetsAt: readDate(window["resetsAt"])))
        }
        return limits
    }

    /// Antigravity reports what is left as a fraction: 0.9 means that 10% is used.
    /// Some accounts have separate limits for groups of models. The fullest one of each length counts.
    static func readAntigravity(_ line: String) -> [UsageLimit] {
        let command = readJSONObject(line)?["command"] as? [String: Any]
        let data = command?["data"] as? [String: Any]
        // Only "weekly" was seen in real output. The other names are a guess, and unknown ones are left out.
        let lengths = ["5h": fiveHours, "daily": minutesPerDay, "weekly": week]
        var limits: [UsageLimit] = []
        for group in data?["groups"] as? [[String: Any]] ?? [] {
            for bucket in group["buckets"] as? [[String: Any]] ?? [] {
                guard let length = lengths[bucket["window"] as? String ?? ""],
                      let fractionLeft = bucket["remaining_fraction"] as? Double else {
                    continue
                }
                let resetTime = bucket["reset_time"] as? String ?? ""
                let limit = UsageLimit(
                    lengthMinutes: length, usedPercent: (1 - fractionLeft) * 100,
                    resetsAt: ISO8601DateFormatter().date(from: resetTime))
                if let index = limits.firstIndex(where: { $0.lengthMinutes == length }) {
                    if limit.usedPercent > limits[index].usedPercent {
                        limits[index] = limit
                    }
                } else {
                    limits.append(limit)
                }
            }
        }
        return limits.sorted { $0.lengthMinutes < $1.lengthMinutes }
    }

    private static func readDate(_ secondsSince1970: Any?) -> Date? {
        guard let seconds = secondsSince1970 as? Double else {
            return nil
        }
        return Date(timeIntervalSince1970: seconds)
    }
}
