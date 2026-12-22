import Foundation
import Combine

/// last.fm Pro members can pick a preferred cover per album. album.getInfo always returns the
/// default cover, but the account's own lists (user.getTopAlbums, user.getRecentTracks) carry
/// the preferred one, so scrap reads the library once and uses those covers everywhere.
@MainActor
final class PreferredCovers: ObservableObject {
    static let shared = PreferredCovers()

    private struct Store: Codable {
        var fetched: Date
        var covers: [String: URL]
    }

    private static let maxPages = 10
    private static let refreshInterval: TimeInterval = 6 * 60 * 60

    @Published private(set) var revision = 0
    private var username: String?
    private var covers: [String: URL] = [:]
    private var loading = false

    nonisolated static func key(artist: String, album: String) -> String {
        album.lowercased() + "\n" + artist.lowercased()
    }

    func cover(artist: String, album: String, for user: String?) -> URL? {
        guard let user, user.lowercased() == username, !album.isEmpty else { return nil }
        return covers[Self.key(artist: artist, album: album)]
    }

    func load(lastFM: LastFMClient, force: Bool = false) async {
        guard let user = lastFM.username?.lowercased(), !loading else { return }
        if username != user {
            username = user
            covers = Self.read(user)?.covers ?? [:]
            revision += 1
        }
        if !force, let stored = Self.read(user), Date().timeIntervalSince(stored.fetched) < Self.refreshInterval { return }
        loading = true
        defer { loading = false }
        do {
            let fresh = try await fetch(lastFM: lastFM, user: user)
            guard lastFM.username?.lowercased() == user else { return }
            covers = fresh
            Self.write(Store(fetched: .now, covers: fresh), for: user)
            revision += 1
        } catch {}
    }

    private func fetch(lastFM: LastFMClient, user: String) async throws -> [String: URL] {
        let info = try await lastFM.request(["method": "user.getInfo", "user": user])
        let subscriber = (info["user"] as? [String: Any])?["subscriber"]
        guard LastFMClient.count(subscriber) == 1 else { return [:] }
        var result: [String: URL] = [:]
        var page = 1
        var totalPages = 1
        repeat {
            let json = try await lastFM.request(["method": "user.getTopAlbums", "user": user, "period": "overall",
                                                 "limit": "1000", "page": String(page)])
            let root = json["topalbums"] as? [String: Any]
            totalPages = LastFMClient.count((root?["@attr"] as? [String: Any])?["totalPages"]) ?? 1
            let rows = root?["album"] as? [[String: Any]] ?? []
            for row in rows {
                guard let album = row["name"] as? String,
                      let artist = (row["artist"] as? [String: Any])?["name"] as? String,
                      let url = ArtworkCandidates.urls(row["image"]).first else { continue }
                result[Self.key(artist: artist, album: album)] = url
            }
            page += 1
            try Task.checkCancellation()
        } while page <= min(totalPages, Self.maxPages)
        return result
    }

    private static func fileURL(for user: String) -> URL {
        let safe = user.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? user
        return directory.appending(path: "PreferredCovers-\(safe).json")
    }

    private static var directory: URL {
        URL.cachesDirectory.appending(path: "scrap", directoryHint: .isDirectory)
    }

    private static func read(_ user: String) -> Store? {
        guard let data = try? Data(contentsOf: fileURL(for: user)) else { return nil }
        return try? JSONDecoder().decode(Store.self, from: data)
    }

    private static func write(_ store: Store, for user: String) {
        guard let data = try? JSONEncoder().encode(store) else { return }
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try? data.write(to: fileURL(for: user), options: .atomic)
    }
}

extension LastFMClient {
    /// The account's preferred cover for an album, if it's a Pro account that has one.
    func preferredCover(artist: String, album: String) -> URL? {
        PreferredCovers.shared.cover(artist: artist, album: album, for: username)
    }
}
