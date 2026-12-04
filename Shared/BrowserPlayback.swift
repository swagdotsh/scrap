import Foundation

nonisolated struct BrowserPlayback: Codable, Equatable {
    static let services = ["soundCloud", "youTubeMusic", "youTube", "spotifyWeb", "appleMusicWeb", "untitledWeb"]

    let service: String
    let title: String
    let artist: String
    let album: String
    let duration: TimeInterval?
    let position: TimeInterval
    let isPlaying: Bool
    let id: String?
    let artwork: String?
    var isMusic: Bool? = nil

    var track: PlayingTrack { PlayingTrack(title: title, artist: artist, album: album, duration: duration) }

    var artworkURL: URL? {
        guard let artwork, let url = URL(string: artwork), url.scheme == "https" else { return nil }
        return url
    }

    init(service: String, title: String, artist: String, album: String, duration: TimeInterval?,
         position: TimeInterval, isPlaying: Bool, id: String?, artwork: String?, isMusic: Bool? = nil) {
        self.service = service
        self.title = title
        self.artist = artist
        self.album = album
        self.duration = duration
        self.position = position
        self.isPlaying = isPlaying
        self.id = id
        self.artwork = artwork
        self.isMusic = isMusic
    }

    init?(message: [String: Any]) {
        func clean(_ key: String) -> String {
            ((message[key] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        }
        func seconds(_ key: String) -> TimeInterval? {
            guard let value = (message[key] as? NSNumber)?.doubleValue, value.isFinite, value >= 0 else { return nil }
            return value
        }
        let service = clean("service")
        let title = clean("title")
        let artist = clean("artist")
        guard Self.services.contains(service), !title.isEmpty, !artist.isEmpty else { return nil }
        let duration = seconds("duration").flatMap { $0 > 0 ? $0 : nil }
        let id = clean("id")
        let artwork = clean("artwork")
        self.init(service: service, title: title, artist: artist, album: clean("album"), duration: duration,
                  position: seconds("position") ?? 0, isPlaying: (message["isPlaying"] as? Bool) ?? false,
                  id: id.isEmpty ? nil : id, artwork: artwork.isEmpty ? nil : artwork,
                  isMusic: message["isMusic"] as? Bool)
    }
}

nonisolated enum BrowserPlaybackStore {
    static let lifetime: TimeInterval = 8
    static let directoryName = "com.swagrelated.scrap.browser"

    private struct Snapshot: Codable {
        let updatedAt: Date
        let playbacks: [BrowserPlayback]
    }

    private struct Settings: Codable {
        let enabled: Bool
    }

    static var directoryURL: URL {
        let home = getpwuid(getuid()).flatMap { String(validatingCString: $0.pointee.pw_dir) } ?? NSHomeDirectory()
        return URL(fileURLWithPath: home, isDirectory: true)
            .appendingPathComponent("Library/Application Support", isDirectory: true)
            .appendingPathComponent(directoryName, isDirectory: true)
    }

    static var fileURL: URL { directoryURL.appendingPathComponent("playback.json") }
    static var settingsURL: URL { directoryURL.appendingPathComponent("settings.json") }

    static func isEnabled(at url: URL = settingsURL) -> Bool {
        guard let data = try? Data(contentsOf: url), let settings = try? JSONDecoder().decode(Settings.self, from: data) else { return true }
        return settings.enabled
    }

    static func setEnabled(_ enabled: Bool, at url: URL = settingsURL) {
        guard let data = try? JSONEncoder().encode(Settings(enabled: enabled)) else { return }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: url, options: .atomic)
    }

    static func save(_ playbacks: [BrowserPlayback], now: Date = Date(), to url: URL = fileURL) {
        guard let data = try? JSONEncoder().encode(Snapshot(updatedAt: now, playbacks: playbacks)) else { return }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: url, options: .atomic)
    }

    static func load(now: Date = Date(), from url: URL = fileURL) -> [BrowserPlayback] {
        guard let data = try? Data(contentsOf: url),
              let snapshot = try? JSONDecoder().decode(Snapshot.self, from: data),
              abs(now.timeIntervalSince(snapshot.updatedAt)) < lifetime else { return [] }
        return snapshot.playbacks
    }
}
