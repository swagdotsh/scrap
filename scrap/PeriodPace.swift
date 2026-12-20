import SwiftUI

/// Scrobbles so far in this week, month or year, compared per day with the whole previous one.
struct PeriodPace: Equatable {
    let period: ChartPeriod
    let current: DateInterval
    let previous: DateInterval
    let currentCount: Int
    let previousCount: Int

    var currentDays: Int { Self.dayCount(from: current.start, through: current.end) }
    var previousDays: Int { Self.dayCount(from: previous.start, through: previous.end.addingTimeInterval(-1)) }
    var currentAverage: Double { Double(currentCount) / Double(max(1, currentDays)) }
    var previousAverage: Double { Double(previousCount) / Double(max(1, previousDays)) }

    enum Trend { case more, less, same }

    /// Within 10% either way counts as "around the same".
    var trend: Trend {
        guard previousAverage > 0 else { return currentAverage > 0 ? .more : .same }
        let ratio = currentAverage / previousAverage
        if ratio > 1.1 { return .more }
        if ratio < 0.9 { return .less }
        return .same
    }

    var summary: String {
        guard let noun = period.paceNoun else { return "" }
        let comparison = switch trend {
        case .more: "more scrobbles per day than"
        case .less: "fewer scrobbles per day than"
        case .same: "around the same scrobbles per day as"
        }
        return "So far this \(noun), you're averaging \(comparison) you did last \(noun)."
    }

    var currentLabel: String {
        guard let noun = period.paceNoun else { return "" }
        let calendar = Calendar.autoupdatingCurrent
        if calendar.isDateInToday(current.start) { return "This \(noun) (Today)" }
        return "This \(noun) (\(current.start.formatted(.dateTime.day().month(.abbreviated))) – Today)"
    }

    var previousLabel: String {
        guard let noun = period.paceNoun else { return "" }
        if period == .thisYear {
            return "Last year (\(previous.start.formatted(.dateTime.year())))"
        }
        let last = previous.end.addingTimeInterval(-1)
        return "Last \(noun) (\(previous.start.formatted(.dateTime.day().month(.abbreviated))) – \(last.formatted(.dateTime.day().month(.abbreviated))))"
    }

    /// Calendar days touched from `start` through `end`, counting both.
    static func dayCount(from start: Date, through end: Date) -> Int {
        let calendar = Calendar.autoupdatingCurrent
        let days = calendar.dateComponents([.day], from: calendar.startOfDay(for: start), to: calendar.startOfDay(for: end)).day ?? 0
        return max(1, days + 1)
    }

    static func intervals(for period: ChartPeriod, now: Date = .now) -> (current: DateInterval, previous: DateInterval)? {
        guard let component = period.paceComponent else { return nil }
        let calendar = Calendar.autoupdatingCurrent
        guard let thisPeriod = calendar.dateInterval(of: component, for: now),
              let previousDay = calendar.date(byAdding: .day, value: -1, to: thisPeriod.start),
              let lastPeriod = calendar.dateInterval(of: component, for: previousDay) else { return nil }
        return (DateInterval(start: thisPeriod.start, end: now), lastPeriod)
    }
}

extension ChartPeriod {
    var paceComponent: Calendar.Component? {
        switch self {
        case .thisWeek: .weekOfYear
        case .thisMonth: .month
        case .thisYear: .year
        default: nil
        }
    }

    var paceNoun: String? {
        switch self {
        case .thisWeek: "week"
        case .thisMonth: "month"
        case .thisYear: "year"
        default: nil
        }
    }
}

extension LastFMClient {
    func scrobbleCount(from start: Date, to end: Date) async throws -> Int {
        guard let username else { return 0 }
        let json = try await request(["method": "user.getRecentTracks", "user": username, "limit": "1",
                                      "from": String(Int(start.timeIntervalSince1970)),
                                      "to": String(Int(end.timeIntervalSince1970))])
        let attributes = (json["recenttracks"] as? [String: Any])?["@attr"] as? [String: Any]
        return Self.count(attributes?["total"]) ?? 0
    }

    func periodPace(_ period: ChartPeriod) async throws -> PeriodPace? {
        guard let ranges = PeriodPace.intervals(for: period) else { return nil }
        async let current = scrobbleCount(from: ranges.current.start, to: ranges.current.end)
        async let previous = scrobbleCount(from: ranges.previous.start, to: ranges.previous.end.addingTimeInterval(-1))
        return try await PeriodPace(period: period, current: ranges.current, previous: ranges.previous,
                                    currentCount: current, previousCount: previous)
    }
}

/// Card under the period picker on the profile page.
struct PeriodPaceCard: View {
    let pace: PeriodPace?
    let failed: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if let pace {
                VStack(alignment: .leading, spacing: 2) {
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text(pace.currentCount.formatted())
                            .font(.system(size: 36, weight: .bold, design: .rounded))
                            .monospacedDigit()
                            .contentTransition(.numericText())
                        Text("scrobbles").font(.callout.weight(.semibold)).foregroundStyle(.secondary)
                    }
                    Text(pace.summary).font(.callout)
                }

                VStack(alignment: .leading, spacing: 10) {
                    Text("Avg. scrobbles per day").font(.caption.weight(.semibold)).foregroundStyle(.secondary)
                    let top = max(pace.currentAverage, pace.previousAverage, 0.1)
                    PaceBar(label: pace.currentLabel, value: pace.currentAverage, fraction: pace.currentAverage / top, highlighted: true)
                    PaceBar(label: pace.previousLabel, value: pace.previousAverage, fraction: pace.previousAverage / top, highlighted: false)
                }
            } else if failed {
                Text("Couldn't load your scrobbles for this period.").font(.callout).foregroundStyle(.secondary)
            } else {
                ProgressView().controlSize(.small).frame(maxWidth: .infinity)
            }
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 8))
    }
}

private struct PaceBar: View {
    let label: String
    let value: Double
    let fraction: Double
    let highlighted: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 5) {
            Text(label)
                .font(.subheadline.weight(highlighted ? .semibold : .regular))
                .foregroundStyle(highlighted ? .primary : .secondary)
            HStack(spacing: 10) {
                GeometryReader { proxy in
                    Capsule()
                        .fill(highlighted ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.tertiary))
                        .frame(width: max(6, proxy.size.width * min(1, fraction)))
                }
                .frame(height: 12)
                Text(value.formatted(.number.precision(.fractionLength(0...1))))
                    .font(.subheadline.weight(.semibold)).monospacedDigit()
                    .foregroundStyle(highlighted ? .primary : .secondary)
                    .frame(minWidth: 36, alignment: .trailing)
            }
        }
        .accessibilityElement(children: .combine)
        .accessibilityLabel("\(label), \(value.formatted(.number.precision(.fractionLength(0...1)))) scrobbles per day")
    }
}
