import Foundation
import AppKit

struct ListeningDetails {
    var coverImage: NSImage?
    var coverURL: URL?
    var coverAlternatives: [URL] = []
    var artistCount: Int?
    var trackCount: Int?
    var trackTags: [MusicLink] = []
    var artist = ArtistDetails()

    func summary(for track: PlayingTrack) -> String {
        guard let artistCount, let trackCount else { return "Listening history unavailable." }
        if artistCount == 0 { return "You've never scrobbled \(track.artist) before." }
        if trackCount == 0 { return "You've scrobbled \(track.artist) \(Self.times(artistCount)), but not this track." }
        return "You've scrobbled \(track.artist) \(Self.times(artistCount)) and \(track.title) \(Self.times(trackCount))."
    }

    static func times(_ count: Int) -> String {
        switch count {
        case 1: "once"
        case 2: "twice"
        default: "\(count) times"
        }
    }
}

struct RecentScrobble: Identifiable {
    let id: String
    let title: String
    let artist: String
    let date: Date
    var coverURL: URL? = nil
    var coverAlternatives: [URL] = []
    var trackURL: URL? = nil
    var album = ""

    var destination: URL {
        if let trackURL { return trackURL }
        return URL(string: "https://www.last.fm/music")!
            .appendingPathComponent(artist).appendingPathComponent("_").appendingPathComponent(title)
    }
}

struct ListenerProfile {
    let name: String
    let realName: String
    let playCount: String
    let url: URL?
    var avatarURL: URL? = nil
    var registered: Date? = nil
    var artistCount: Int? = nil
    var albumCount: Int? = nil
    var trackCount: Int? = nil
    var isPro = false
}

extension LastFMClient {
    func listeningDetails(for track: PlayingTrack, preferAnimatedCovers: Bool = false, onUpdate: ((ListeningDetails) -> Void)? = nil) async -> ListeningDetails {
        var details = ListeningDetails()
        guard let username, isConfigured else { return details }
        if !track.album.isEmpty, !Task.isCancelled {
            if let json = try? await request(["method": "album.getInfo", "artist": track.artist, "album": track.album]),
               let album = json["album"] as? [String: Any] {
                details.coverAlternatives = ArtworkCandidates.urls(album["image"])
                if let preferred = preferredCover(artist: track.artist, album: track.album) {
                    details.coverAlternatives.insert(preferred, at: 0)
                }
                details.coverURL = details.coverAlternatives.first
            }
        }
        if !Task.isCancelled {
            details.coverImage = await ArtworkCandidates.loadNowPlaying(urls: details.coverAlternatives, preferAnimated: preferAnimatedCovers) { url in
                var request = URLRequest(url: url, cachePolicy: .returnCacheDataElseLoad)
                request.timeoutInterval = 10
                guard let (data, response) = try? await URLSession.shared.data(for: request),
                      (response as? HTTPURLResponse)?.statusCode == 200 else { return nil }
                return data
            }
        }
        guard !Task.isCancelled else { return details }
        onUpdate?(details)
        do {
            let json = try await request(["method": "track.getInfo", "artist": track.artist, "track": track.title, "username": username])
            if let info = json["track"] as? [String: Any] {
                details.trackCount = Self.count(info["userplaycount"])
            }
        } catch {}
        let artist = await artistDetails(for: track.artist)
        details.artistCount = artist.userPlays
        details.artist = artist.details
        if !Task.isCancelled,
           let json = try? await request(["method": "track.getTopTags", "artist": track.artist, "track": track.title]),
           let tags = json["toptags"] as? [String: Any] {
            details.trackTags = MusicLink.parse(tags["tag"], limit: 5)
        }
        return details
    }

    func artistDetails(for name: String) async -> (details: ArtistDetails, userPlays: Int?) {
        var details = ArtistDetails()
        var userPlays: Int?
        var params = ["method": "artist.getInfo", "artist": name]
        if let username { params["username"] = username }
        if let json = try? await request(params) {
            let info = json["artist"] as? [String: Any]
            let stats = info?["stats"] as? [String: Any]
            userPlays = Self.count(stats?["userplaycount"])
            details.totalPlays = Self.count(stats?["playcount"] ?? stats?["plays"])
            details.url = MusicLink.parse(info).first?.url
            let bio = info?["bio"] as? [String: Any]
            details.biography = ArtistDetails.plainBiography(bio?["summary"] as? String ?? "")
            let tags = info?["tags"] as? [String: Any]
            details.tags = MusicLink.parse(tags?["tag"], limit: 5)
            let similar = info?["similar"] as? [String: Any]
            details.similar = MusicLink.parse(similar?["artist"])
        }
        guard !Task.isCancelled else { return (details, userPlays) }
        if let json = try? await request(["method": "artist.getTopTracks", "artist": name, "limit": "3"]),
           let root = json["toptracks"] as? [String: Any] {
            details.topTracks = MusicLink.parse(root["track"], limit: 3)
            for index in details.topTracks.indices where details.topTracks[index].imageURL == nil {
                guard !Task.isCancelled else { return (details, userPlays) }
                if let json = try? await request(["method": "track.getInfo", "artist": name, "track": details.topTracks[index].name]),
                   let info = json["track"] as? [String: Any], let album = info["album"] as? [String: Any] {
                    details.topTracks[index].imageAlternatives = ArtworkCandidates.urls(album["image"])
                    if let title = album["title"] as? String,
                       let preferred = preferredCover(artist: album["artist"] as? String ?? name, album: title) {
                        details.topTracks[index].imageAlternatives.insert(preferred, at: 0)
                    }
                    details.topTracks[index].imageURL = details.topTracks[index].imageAlternatives.first
                }
            }
        }
        if !Task.isCancelled,
           let json = try? await request(["method": "artist.getTopAlbums", "artist": name, "limit": "10"]),
           let root = json["topalbums"] as? [String: Any] {
            details.topAlbums = Array(ArtistDetails.distinctAlbums(MusicLink.parse(root["album"]), artist: name).prefix(3))
                .map { album in
                    var album = album
                    if let preferred = preferredCover(artist: name, album: album.name) {
                        album.imageURL = preferred
                        album.imageAlternatives.insert(preferred, at: 0)
                    }
                    return album
                }
            for index in details.topAlbums.indices where details.topAlbums[index].imageURL == nil {
                guard !Task.isCancelled else { return (details, userPlays) }
                let urls = await albumArtwork(artist: name, album: details.topAlbums[index].name)
                details.topAlbums[index].imageAlternatives = urls
                details.topAlbums[index].imageURL = urls.first
            }
        }
        return (details, userPlays)
    }

    func recentScrobbles(limit: Int = 50) async throws -> (nowPlaying: RecentScrobble?, scrobbles: [RecentScrobble]) {
        guard let username else { return (nil, []) }
        let json = try await request(["method": "user.getRecentTracks", "user": username, "limit": String(limit)])
        guard let root = json["recenttracks"] as? [String: Any] else { return (nil, []) }
        let rows = root["track"] as? [[String: Any]] ?? (root["track"] as? [String: Any]).map { [$0] } ?? []
        var nowPlaying: RecentScrobble?
        let scrobbles = rows.enumerated().compactMap { index, row -> RecentScrobble? in
            guard let title = row["name"] as? String else { return nil }
            let artist = (row["artist"] as? [String: Any])?["#text"] as? String ?? ""
            let coverURL = Self.cover(row["image"])
            let alternatives = ArtworkCandidates.urls(row["image"])
            let trackURL = MusicLink.parse(row).first?.url
            let album = (row["album"] as? [String: Any])?["#text"] as? String ?? ""
            if (row["@attr"] as? [String: Any])?["nowplaying"] as? String == "true" {
                nowPlaying = RecentScrobble(id: "now-playing", title: title, artist: artist, date: Date(), coverURL: coverURL,
                                            coverAlternatives: alternatives, trackURL: trackURL, album: album)
                return nil
            }
            guard let timestamp = Self.count((row["date"] as? [String: Any])?["uts"]) else { return nil }
            return RecentScrobble(id: "\(timestamp)-\(index)", title: title, artist: artist, date: Date(timeIntervalSince1970: Double(timestamp)),
                                  coverURL: coverURL, coverAlternatives: alternatives, trackURL: trackURL, album: album)
        }
        return (nowPlaying, scrobbles)
    }

    func profile() async throws -> ListenerProfile? {
        guard let username else { return nil }
        let json = try await request(["method": "user.getInfo", "user": username])
        guard let info = json["user"] as? [String: Any] else { return nil }
        let registered = Self.count((info["registered"] as? [String: Any])?["unixtime"]).map { Date(timeIntervalSince1970: TimeInterval($0)) }
        return ListenerProfile(name: info["name"] as? String ?? username, realName: info["realname"] as? String ?? "", playCount: String(Self.count(info["playcount"]) ?? 0), url: (info["url"] as? String).flatMap(URL.init(string:)), avatarURL: Self.cover(info["image"]), registered: registered,
                               artistCount: Self.count(info["artist_count"]), albumCount: Self.count(info["album_count"]),
                               trackCount: Self.count(info["track_count"]),
                               isPro: Self.count(info["subscriber"]) == 1)
    }

    nonisolated static func count(_ value: Any?) -> Int? {
        if let value = value as? String { return Int(value) }
        return value as? Int
    }

    private static func cover(_ value: Any?) -> URL? {
        let images = value as? [[String: Any]] ?? []
        return images.reversed().compactMap { ($0["#text"] as? String).flatMap(URL.init(string:)) }.first { $0.scheme == "https" }
    }
}
