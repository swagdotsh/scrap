import SwiftUI
import Combine
import UserNotifications

/// Matching rules for "Your listens": every scrobble that credits an artist, whether as the
/// main artist, in a collaboration ("A & B"), or as a feature ("Song (feat. B)").
nonisolated enum ListensMatching {
    static func normalized(_ name: String) -> String {
        name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
    }

    static func normalizedAlbum(_ name: String) -> String {
        var album = normalized(name)
        for suffix in [" - single", " - ep"] where album.hasSuffix(suffix) {
            album.removeLast(suffix.count)
            break
        }
        return album
    }

    // "(feat. X)", "[with X]", or an unbracketed "feat. X" at the end. A bare "with" is left
    // alone so titles like "Dance with Me" don't credit "Me".
    private static let featurePattern = #"(?:[(\[](?:feat\.?|ft\.?|featuring|with)|\s(?:feat\.?|ft\.?|featuring))\s+([^)\]]+)"#

    /// Names an artist field or a featured list could be credited under: the whole string plus
    /// each name split on ", " and " & " (keeping duos from the Exceptions list in Settings together).
    static func names(in list: String, splittingAnd: Bool = false) -> Set<String> {
        var result: Set<String> = [normalized(list)]
        let preserved = UserDefaults.standard.string(forKey: "preservedArtistNames") ?? LastFMClient.defaultPreservedArtistNames
        var pieces = [list]
        if splittingAnd { pieces = list.components(separatedBy: " and ") }
        for piece in pieces {
            result.insert(normalized(piece))
            for name in LastFMClient.creditedArtists(in: piece, preservedArtistNames: preserved) {
                result.insert(normalized(name))
            }
        }
        result.remove("")
        return result
    }

    /// Everyone credited on a track: the artist field (also split on "feat.") and any
    /// artists featured in the title.
    static func creditedNames(artist: String, title: String) -> Set<String> {
        var result = Set<String>()
        var artistField = artist
        if let match = artist.range(of: #"\s(?:feat\.?|ft\.?|featuring)\s"#, options: [.regularExpression, .caseInsensitive]) {
            result.formUnion(names(in: String(artist[match.upperBound...]), splittingAnd: true))
            artistField = String(artist[..<match.lowerBound])
        }
        result.formUnion(names(in: artistField))
        for featured in featuredLists(in: title) { result.formUnion(names(in: featured, splittingAnd: true)) }
        return result
    }

    static func featuredLists(in title: String) -> [String] {
        guard let regex = try? NSRegularExpression(pattern: featurePattern, options: .caseInsensitive) else { return [] }
        let range = NSRange(title.startIndex..., in: title)
        return regex.matches(in: title, range: range).compactMap { match in
            Range(match.range(at: 1), in: title).map { String(title[$0]).trimmingCharacters(in: .whitespaces) }
        }
    }

    static func albumKey(album: String, artist: String) -> String {
        normalizedAlbum(album) + "|" + normalized(artist)
    }

    /// The title without its featured artists, so "One Dance (feat. Wizkid & Kyla)" from
    /// Apple Music and plain "One Dance" from Spotify count as the same song.
    static func baseTitle(_ title: String) -> String {
        var base = LastFMClient.removingFeaturedArtists(from: title)
        if let match = base.range(of: #"\s(?:feat\.?|ft\.?|featuring)\s.*$"#, options: [.regularExpression, .caseInsensitive]),
           match.lowerBound > base.startIndex {
            base = String(base[..<match.lowerBound])
        }
        return normalized(base)
    }

    static func trackKey(title: String, artist: String) -> String {
        baseTitle(title) + "|" + normalized(artist)
    }

    /// Main artists in an artist field, leaving out anyone after "feat.".
    static func mainArtists(_ artist: String) -> Set<String> {
        var field = artist
        if let match = artist.range(of: #"\s(?:feat\.?|ft\.?|featuring)\s"#, options: [.regularExpression, .caseInsensitive]) {
            field = String(artist[..<match.lowerBound])
        }
        return names(in: field)
    }
}

nonisolated struct ListensIndex: Codable {
    var scannedAt: Date
    var artists: [String: Int] = [:]
    var albums: [String: Int] = [:]
    /// Missing in scans from before track pages were supported; those need a rescan.
    var tracks: [String: Int]?

    mutating func addTrack(artist: String, title: String, plays: Int) {
        for name in ListensMatching.creditedNames(artist: artist, title: title) {
            artists[name, default: 0] += plays
        }
        var tracks = self.tracks ?? [:]
        for name in ListensMatching.mainArtists(artist) {
            tracks[ListensMatching.trackKey(title: title, artist: name), default: 0] += plays
        }
        self.tracks = tracks
    }

    mutating func addAlbum(artist: String, album: String, plays: Int) {
        for name in ListensMatching.creditedNames(artist: artist, title: "") {
            albums[ListensMatching.albumKey(album: album, artist: name), default: 0] += plays
        }
    }

    func listens(forArtist artist: String) -> Int {
        artists[ListensMatching.normalized(artist)] ?? 0
    }

    func listens(forTrack title: String, by artist: String) -> Int? {
        guard let tracks else { return nil }
        let primary = LastFMClient.primaryArtist(in: artist)
        return tracks[ListensMatching.trackKey(title: title, artist: primary)] ?? 0
    }

    func listens(forAlbum album: String, by artist: String) -> Int {
        let primary = LastFMClient.primaryArtist(in: artist)
        return albums[ListensMatching.albumKey(album: album, artist: primary)] ?? 0
    }
}

@MainActor
final class YourListens: ObservableObject {
    static let shared = YourListens()
    static let reminderInterval: TimeInterval = 14 * 24 * 60 * 60
    private static let reminderID = "listensRefresh"

    enum Banner: Equatable {
        case scanning(Double), done, failed
    }

    @Published private(set) var banner: Banner?
    @Published private(set) var isScanning = false
    @Published private var indexes: [String: ListensIndex] = [:]
    private var scanTask: Task<Void, Never>?

    func index(for username: String?) -> ListensIndex? {
        guard let username else { return nil }
        let id = username.lowercased()
        if let index = indexes[id] { return index }
        guard let data = try? Data(contentsOf: Self.fileURL(for: id)),
              let index = try? JSONDecoder().decode(ListensIndex.self, from: data) else { return nil }
        DispatchQueue.main.async { self.indexes[id] = index }
        return index
    }

    func scan(lastFM: LastFMClient) {
        guard !isScanning, let username = lastFM.username else { return }
        isScanning = true
        withAnimation { banner = .scanning(0) }
        scanTask = Task {
            defer { isScanning = false }
            do {
                let index = try await Self.buildIndex(lastFM: lastFM, username: username) { progress in
                    self.banner = .scanning(progress)
                }
                let id = username.lowercased()
                let data = try JSONEncoder().encode(index)
                try FileManager.default.createDirectory(at: Self.directory, withIntermediateDirectories: true)
                try data.write(to: Self.fileURL(for: id), options: .atomic)
                indexes[id] = index
                await Self.scheduleReminder(username: username)
                await show(.done)
            } catch {
                await show(.failed)
            }
        }
    }

    private func show(_ result: Banner) async {
        withAnimation { banner = result }
        try? await Task.sleep(for: .seconds(2.5))
        guard banner == result else { return }
        withAnimation { banner = nil }
    }

    private static func buildIndex(lastFM: LastFMClient, username: String,
                                   progress: @escaping (Double) -> Void) async throws -> ListensIndex {
        var index = ListensIndex(scannedAt: .now)
        let sources: [(method: String, root: String, key: String)] = [
            ("user.getTopTracks", "toptracks", "track"),
            ("user.getTopAlbums", "topalbums", "album")
        ]
        var totals = [1, 1]
        var done = [0, 0]
        for (position, source) in sources.enumerated() {
            var page = 1
            repeat {
                let json = try await fetch(lastFM: lastFM, ["method": source.method, "user": username,
                                                           "period": "overall", "limit": "1000", "page": String(page)])
                guard let root = json[source.root] as? [String: Any] else {
                    throw NSError(domain: "YourListens", code: 0)
                }
                let attributes = root["@attr"] as? [String: Any]
                totals[position] = max(1, LastFMClient.count(attributes?["totalPages"]) ?? 1)
                let rows = root[source.key] as? [[String: Any]] ?? (root[source.key] as? [String: Any]).map { [$0] } ?? []
                for row in rows {
                    guard let name = row["name"] as? String,
                          let artist = (row["artist"] as? [String: Any])?["name"] as? String,
                          let plays = LastFMClient.count(row["playcount"]), plays > 0 else { continue }
                    if position == 0 {
                        index.addTrack(artist: artist, title: name, plays: plays)
                    } else {
                        index.addAlbum(artist: artist, album: name, plays: plays)
                    }
                }
                done[position] = page
                // Albums are usually far fewer pages than tracks, so weight the bar by tracks.
                let trackShare = Double(done[0]) / Double(totals[0])
                let albumShare = Double(done[1]) / Double(totals[1])
                progress(min(0.99, trackShare * 0.8 + albumShare * 0.2))
                page += 1
                try Task.checkCancellation()
            } while page <= totals[position]
        }
        index.scannedAt = .now
        return index
    }

    private static func fetch(lastFM: LastFMClient, _ params: [String: String]) async throws -> [String: Any] {
        var attempt = 0
        while true {
            do { return try await lastFM.request(params) } catch {
                attempt += 1
                if attempt >= 4 { throw error }
                try await Task.sleep(for: .seconds(Double(attempt) * 2))
            }
        }
    }

    private static var directory: URL {
        URL.applicationSupportDirectory.appending(path: "scrap", directoryHint: .isDirectory)
            .appending(path: "YourListens", directoryHint: .isDirectory)
    }

    private static func fileURL(for id: String) -> URL {
        let safe = id.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? id
        return directory.appending(path: "\(safe).json")
    }

    /// Schedules the "refresh your listens" reminder two weeks after the last scan of this account.
    static func scheduleReminder(username: String?) async {
        let center = UNUserNotificationCenter.current()
        center.removePendingNotificationRequests(withIdentifiers: [reminderID])
        guard UserDefaults.standard.bool(forKey: "notifyListensRefresh"),
              let index = shared.index(for: username) else { return }
        let due = index.scannedAt.addingTimeInterval(reminderInterval)
        guard due > .now else { return }
        let content = UNMutableNotificationContent()
        content.title = "Time to refresh your listens"
        content.body = "It's been 2 weeks. Rescan your library in scrap's settings so Your listens includes your latest scrobbles."
        content.sound = .default
        let trigger = UNTimeIntervalNotificationTrigger(timeInterval: max(1, due.timeIntervalSinceNow), repeats: false)
        try? await center.add(UNNotificationRequest(identifier: reminderID, content: content, trigger: trigger))
    }
}

struct ListensBannerView: View {
    let banner: YourListens.Banner

    var body: some View {
        HStack(spacing: 8) {
            switch banner {
            case .scanning(let progress):
                ProgressView(value: progress).progressViewStyle(.circular).controlSize(.small)
                Text("Scanning your library… \(Int(progress * 100))%").monospacedDigit()
            case .done:
                Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
                Text("Your listens are ready")
            case .failed:
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.secondary)
                Text("Couldn't scan your library")
            }
        }
        .font(.subheadline.weight(.semibold))
        .padding(.horizontal, 16).padding(.vertical, 10)
        .background(.regularMaterial, in: Capsule())
        .overlay(Capsule().strokeBorder(.quaternary))
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.updatesFrequently)
    }
}

private struct ListensBannerOverlay: ViewModifier {
    @ObservedObject private var listens = YourListens.shared

    func body(content: Content) -> some View {
        content.overlay(alignment: .top) {
            if let banner = listens.banner {
                ListensBannerView(banner: banner)
                    .padding(.top, 4)
                    .transition(.move(edge: .top).combined(with: .opacity))
            }
        }
    }
}

extension View {
    func listensScanBanner() -> some View { modifier(ListensBannerOverlay()) }
}
