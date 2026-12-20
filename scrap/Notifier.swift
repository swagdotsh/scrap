import Foundation
import UserNotifications

@MainActor
final class Notifier: NSObject, UNUserNotificationCenterDelegate {
    static let milestoneStep = 5000

    var onOpenPage: ((String) -> Void)?
    private let lastFM: LastFMClient
    private let defaults = UserDefaults.standard
    private var sessionPlays: [String: Int] = [:]
    private var checkedArtists = Set<String>()

    init(lastFM: LastFMClient) {
        self.lastFM = lastFM
        super.init()
        defaults.register(defaults: ["notifyMilestones": true, "notifyNewArtists": true, "notifyWeeklyReport": true,
                                     "notifyListensRefresh": true])
        UNUserNotificationCenter.current().delegate = self
    }

    static func requestAuthorization() async {
        _ = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound, .badge])
    }

    func refresh() async {
        await Self.scheduleWeeklyReports()
        await YourListens.scheduleReminder(username: lastFM.username)
        await checkMilestone()
    }

    static func scheduleWeeklyReports() async {
        let defaults = UserDefaults.standard
        let center = UNUserNotificationCenter.current()
        let pending = await center.pendingNotificationRequests().map(\.identifier).filter { $0.hasPrefix("weeklyReport-") }
        center.removePendingNotificationRequests(withIdentifiers: pending)
        guard defaults.bool(forKey: "notifyWeeklyReport") else { return }
        for date in Self.upcomingReportDates(count: 6) {
            let week = ReportPeriod.latest(.week, now: date)
            await schedule(id: "weeklyReport-\(Int(date.timeIntervalSince1970))", at: date,
                           title: "Your weekly report is ready",
                           body: "See your top artist, album and track for \(week.title).")
            for kind in [ReportKind.month, .year] {
                let period = ReportPeriod.latest(kind, now: date)
                guard abs(period.releaseDate.timeIntervalSince(date)) < 60 else { continue }
                await schedule(id: "weeklyReport-\(kind.rawValue)-\(Int(date.timeIntervalSince1970))", at: date,
                               title: "Your \(kind == .month ? "monthly" : "yearly") report is ready",
                               body: "See your listening clock, busiest day and top music for \(period.title).")
            }
        }
    }

    private static func schedule(id: String, at date: Date, title: String, body: String) async {
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = .default
        content.userInfo = ["page": "Reports"]
        let trigger = UNTimeIntervalNotificationTrigger(timeInterval: max(1, date.timeIntervalSinceNow), repeats: false)
        try? await UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: id, content: content, trigger: trigger))
    }

    nonisolated static func upcomingReportDates(count: Int, after now: Date = .now) -> [Date] {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Zurich")!
        var dates: [Date] = []
        var cursor = now
        while dates.count < count,
              let next = calendar.nextDate(after: cursor, matching: DateComponents(hour: 16, minute: 0, weekday: 6), matchingPolicy: .nextTime) {
            dates.append(next)
            cursor = next
        }
        return dates
    }

    static var reportTimeDescription: String {
        let zurich = TimeZone(identifier: "Europe/Zurich")!
        let next = upcomingReportDates(count: 1).first ?? .now
        let zone = zurich.isDaylightSavingTime(for: next) ? "Central European Summer Time" : "Central European Time"
        let time = next.formatted(date: .omitted, time: .shortened)
        let local = Calendar.current.component(.weekday, from: next) == 6 ? time : "\(next.formatted(.dateTime.weekday(.wide))) \(time)"
        return "Weekly reports every Friday at 16:00 \(zone), which is \(local) for you. Monthly and yearly reports arrive on the first Friday after the month or year ends."
    }

    func checkMilestone() async {
        guard let profile = try? await lastFM.profile(), let playCount = Int(profile.playCount) else { return }
        let reached = playCount / Self.milestoneStep * Self.milestoneStep
        let key = "lastMilestone-\(profile.name.lowercased())"
        guard defaults.object(forKey: key) != nil else {
            defaults.set(reached, forKey: key)
            return
        }
        guard reached > defaults.integer(forKey: key) else { return }
        defaults.set(reached, forKey: key)
        guard defaults.bool(forKey: "notifyMilestones"), reached > 0 else { return }
        post(id: "milestone-\(reached)", title: "\(reached.formatted()) scrobbles!",
             body: "You just passed \(reached.formatted()) scrobbles on last.fm.", page: "Profile")
    }

    func didScrobble(_ track: PlayingTrack) {
        guard let username = lastFM.username else { return }
        let artist = track.artist.lowercased()
        let accountArtist = "\(username.lowercased())|\(artist)"
        sessionPlays[accountArtist, default: 0] += 1
        if sessionPlays.values.reduce(0, +) % 10 == 0 { Task { await checkMilestone() } }
        guard defaults.bool(forKey: "notifyNewArtists"), checkedArtists.insert(accountArtist).inserted else { return }
        var notified = Set(defaults.stringArray(forKey: "notifiedNewArtists") ?? [])
        guard !notified.contains(artist), !notified.contains(accountArtist) else { return }
        Task {
            guard let json = try? await lastFM.request(["method": "artist.getInfo", "artist": track.artist, "username": username]),
                  let stats = (json["artist"] as? [String: Any])?["stats"] as? [String: Any],
                  let total = LastFMClient.count(stats["userplaycount"]),
                  total <= sessionPlays[accountArtist, default: 1] else { return }
            notified.insert(accountArtist)
            defaults.set(Array(notified), forKey: "notifiedNewArtists")
            post(id: "newArtist-\(artist)", title: "New artist discovered",
                 body: "You scrobbled \(track.artist) for the first time.", page: "Reports")
        }
    }

    private func post(id: String, title: String, body: String, page: String) {
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = .default
        content.userInfo = ["page": page]
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: id, content: content, trigger: nil))
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification) async -> UNNotificationPresentationOptions {
        [.banner, .sound]
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse) async {
        guard let page = response.notification.request.content.userInfo["page"] as? String else { return }
        await MainActor.run { onOpenPage?(page) }
    }
}
