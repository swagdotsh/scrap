import AppKit
import ApplicationServices
import Combine

enum PlaybackService: String, CaseIterable {
    case appleMusic
    case spotify
    case untitled
    case soundCloud
    case youTubeMusic
    case youTube
    case spotifyWeb
    case appleMusicWeb
    case untitledWeb

    var bundleID: String {
        switch self {
        case .appleMusic: "com.apple.Music"
        case .spotify: "com.spotify.client"
        case .untitled: "com.untitledinbrackets.untitled-macos"
        case .soundCloud, .youTubeMusic, .youTube, .spotifyWeb, .appleMusicWeb, .untitledWeb: "com.apple.Safari"
        }
    }

    static let browserServices: [PlaybackService] = [.soundCloud, .youTubeMusic, .youTube, .spotifyWeb, .appleMusicWeb, .untitledWeb]

    var isBrowser: Bool { Self.browserServices.contains(self) }

    var name: String {
        switch self {
        case .appleMusic: "Apple Music"
        case .spotify: "Spotify"
        case .untitled: "[untitled]"
        case .soundCloud: "SoundCloud"
        case .youTubeMusic: "YouTube Music"
        case .youTube: "YouTube"
        case .spotifyWeb: "Spotify (web)"
        case .appleMusicWeb: "Apple Music (web)"
        case .untitledWeb: "[untitled] (web)"
        }
    }

    var iconName: String {
        switch self {
        case .appleMusic, .appleMusicWeb: "ServiceAppleMusic"
        case .spotify, .spotifyWeb: "ServiceSpotify"
        case .untitled, .untitledWeb: "ServiceUntitled"
        case .soundCloud: "ServiceSoundCloud"
        case .youTubeMusic: "ServiceYouTubeMusic"
        case .youTube: "ServiceYouTube"
        }
    }

    var isEnabled: Bool {
        switch self {
        case .appleMusic: UserDefaults.standard.object(forKey: "scrobbleAppleMusic") as? Bool ?? true
        case .spotify: UserDefaults.standard.bool(forKey: "scrobbleSpotify")
        case .untitled: UserDefaults.standard.bool(forKey: "scrobbleUntitled")
        case .soundCloud: UserDefaults.standard.object(forKey: "scrobbleSoundCloud") as? Bool ?? true
        case .youTubeMusic: UserDefaults.standard.object(forKey: "scrobbleYouTubeMusic") as? Bool ?? true
        case .youTube: UserDefaults.standard.object(forKey: "scrobbleYouTube") as? Bool ?? true
        case .spotifyWeb: UserDefaults.standard.bool(forKey: "scrobbleSpotifyWeb")
        case .appleMusicWeb: UserDefaults.standard.object(forKey: "scrobbleAppleMusicWeb") as? Bool ?? true
        case .untitledWeb: UserDefaults.standard.object(forKey: "scrobbleUntitledWeb") as? Bool ?? true
        }
    }
}

@MainActor
final class NowPlayingListener: ObservableObject {
    @Published private(set) var track: PlayingTrack?
    @Published private(set) var isPlaying = false
    @Published private(set) var isFavorited = false
    @Published private(set) var source: PlaybackService?
    @Published private(set) var errorMessage: String?
    private(set) var position: TimeInterval = 0
    private(set) var trackID: String?
    var onAppleMusicFavorite: ((PlayingTrack) -> Void)?
    var onUpdate: ((PlayingTrack?, Bool, Bool) -> Void)?
    private var timer: Timer?
    private var previousPosition: Double?
    private var previousID: String?

    private struct Snapshot {
        let source: PlaybackService
        let track: PlayingTrack
        let isPlaying: Bool
        let position: Double
        let id: String?
        var isFavorited = false
    }

    func start() {
        guard timer == nil else { return }
        refresh()
        timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in self?.refresh() }
        }
    }

    func refresh() {
        var snapshots: [Snapshot] = []
        var firstError: String?
        let browserPlaybacks = BrowserPlaybackStore.isEnabled() ? BrowserPlaybackStore.load() : []
        for service in PlaybackService.allCases where service.isEnabled {
            if service.isBrowser {
                if let playback = browserPlaybacks.first(where: { $0.service == service.rawValue }),
                   playback.isMusic != false || UserDefaults.standard.bool(forKey: "scrobbleAnyYouTubeVideo") {
                    snapshots.append(Snapshot(source: service, track: playback.track, isPlaying: playback.isPlaying,
                                              position: playback.position, id: playback.id))
                }
                continue
            }
            guard !NSRunningApplication.runningApplications(withBundleIdentifier: service.bundleID).isEmpty else { continue }
            let (snapshot, error) = read(service)
            if let snapshot { snapshots.append(snapshot) }
            if firstError == nil { firstError = error }
        }

        let playing = snapshots.filter(\.isPlaying)
        let selected: Snapshot?
        if playing.count > 1 {
            let frontmostID = NSWorkspace.shared.frontmostApplication?.bundleIdentifier
            selected = playing.first(where: { $0.source.bundleID == frontmostID })
                ?? playing.first(where: { $0.source == source })
                ?? playing.first
        } else {
            selected = playing.first
                ?? snapshots.first(where: { $0.source == source })
                ?? snapshots.first
        }

        guard let selected else {
            errorMessage = firstError
            position = 0
            trackID = nil
            publish(nil, source: nil, playing: false)
            return
        }
        errorMessage = nil
        if selected.source == .appleMusic, selected.isFavorited,
           UserDefaults.standard.bool(forKey: "loveAppleMusicFavorites") {
            onAppleMusicFavorite?(selected.track)
        }
        let duration = selected.track.duration ?? 0
        let repeated = selected.source == source && selected.id == previousID && duration > 0
            && (previousPosition ?? 0) >= duration - 3 && selected.position < 3
        let changed = selected.source != source || (previousID != nil && selected.id != previousID)
        previousID = selected.id
        previousPosition = selected.position
        position = selected.position
        trackID = selected.id
        publish(selected.track, source: selected.source, playing: selected.isPlaying, restarted: repeated || changed, favorited: selected.isFavorited)
    }

    private func read(_ service: PlaybackService) -> (Snapshot?, String?) {
        if service == .untitled {
            if !AXIsProcessTrusted() {
                return (nil, "Add & enable scrap in System Settings -> Privacy & Security -> Device Control and Data Access to scrobble [untitled].")
            }
            guard let playback = UntitledPlaybackReader.current() else { return (nil, nil) }
            return (Snapshot(source: service, track: playback.track, isPlaying: playback.isPlaying, position: playback.position, id: playback.id), nil)
        }
        let scriptSource: String
        switch service {
        case .appleMusic:
            scriptSource = """
            tell application id "com.apple.Music"
                if player state is stopped then return {"stopped"}
                set isFavorite to false
                try
                    set isFavorite to favorited of current track
                end try
                return {player state as text, name of current track, artist of current track, album of current track, duration of current track, player position, persistent ID of current track, isFavorite}
            end tell
            """
        case .spotify:
            scriptSource = """
            tell application id "com.spotify.client"
                if player state is stopped then return {"stopped"}
                return {player state as text, name of current track, artist of current track, album of current track, duration of current track, player position, id of current track}
            end tell
            """
        case .untitled, .soundCloud, .youTubeMusic, .youTube, .spotifyWeb, .appleMusicWeb, .untitledWeb:
            return (nil, nil)
        }
        var scriptError: NSDictionary?
        guard let script = NSAppleScript(source: scriptSource) else { return (nil, nil) }
        let result = script.executeAndReturnError(&scriptError)
        if let scriptError {
            let message = (scriptError[NSAppleScript.errorMessage] as? String)
                ?? "Allow scrap to read \(service.name) in System Settings -> Privacy & Security -> Automation."
            return (nil, message)
        }
        guard result.numberOfItems == (service == .appleMusic ? 8 : 7),
              let title = result.atIndex(2)?.stringValue,
              let artist = result.atIndex(3)?.stringValue,
              !title.isEmpty, !artist.isEmpty else { return (nil, nil) }
        let id = result.atIndex(7)?.stringValue
        if service == .spotify, let id, !id.hasPrefix("spotify:track:") && !id.hasPrefix("spotify:local:") {
            return (nil, nil)
        }
        let rawDuration = result.atIndex(5)?.doubleValue ?? 0
        let track = PlayingTrack(title: title, artist: artist, album: result.atIndex(4)?.stringValue ?? "", duration: Self.duration(rawDuration, from: service))
        return (Snapshot(source: service, track: track, isPlaying: result.atIndex(1)?.stringValue == "playing", position: result.atIndex(6)?.doubleValue ?? 0, id: id, isFavorited: service == .appleMusic && (result.atIndex(8)?.booleanValue ?? false)), nil)
    }

    static func duration(_ raw: Double, from service: PlaybackService) -> TimeInterval? {
        guard raw > 0 else { return nil }
        return service == .spotify ? raw / 1000 : raw
    }

    private func publish(_ track: PlayingTrack?, source: PlaybackService?, playing: Bool, restarted: Bool = false, favorited: Bool = false) {
        isFavorited = source == .appleMusic && track != nil && favorited
        self.track = track
        self.source = source
        isPlaying = playing
        if track == nil { previousPosition = nil; previousID = nil }
        onUpdate?(track, playing, restarted)
    }
}
