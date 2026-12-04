import SafariServices
import SwiftUI

enum SafariExtension {
    static let identifier = "com.swagrelated.scrap.safari"
    static let scrobblingChanged = Notification.Name("SafariScrobblingChanged")

    enum Status: Equatable {
        case on, off, unavailable
    }

    static func status() async -> Status {
        await withCheckedContinuation { continuation in
            SFSafariExtensionManager.getStateOfSafariExtension(withIdentifier: identifier) { state, error in
                continuation.resume(returning: error != nil ? .unavailable : state?.isEnabled == true ? .on : .off)
            }
        }
    }

    static func openSettings() {
        SFSafariApplication.showPreferencesForExtension(withIdentifier: identifier) { _ in }
    }

    static func setScrobblingEnabled(_ enabled: Bool) {
        BrowserPlaybackStore.setEnabled(enabled)
        NotificationCenter.default.post(name: scrobblingChanged, object: nil)
    }

    static func latest() -> (PlaybackService, BrowserPlayback)? {
        let playbacks = BrowserPlaybackStore.load()
        let pairs = playbacks.compactMap { playback in PlaybackService(rawValue: playback.service).map { ($0, playback) } }
        return pairs.first { $0.1.isPlaying } ?? pairs.first
    }
}

struct SafariScrobblingSettingsView: View {
    @AppStorage("scrobbleSoundCloud") private var scrobbleSoundCloud = true
    @AppStorage("scrobbleYouTubeMusic") private var scrobbleYouTubeMusic = true
    @AppStorage("scrobbleYouTube") private var scrobbleYouTube = true
    @AppStorage("scrobbleAnyYouTubeVideo") private var scrobbleAnyYouTubeVideo = false
    @AppStorage("scrobbleSpotifyWeb") private var scrobbleSpotifyWeb = false
    @AppStorage("scrobbleAppleMusicWeb") private var scrobbleAppleMusicWeb = true
    @AppStorage("scrobbleUntitledWeb") private var scrobbleUntitledWeb = true
    @State private var enabled = BrowserPlaybackStore.isEnabled()

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                Toggle(isOn: Binding(get: { enabled }, set: { enabled = $0; SafariExtension.setScrobblingEnabled($0) })) {
                    Text("Scrobble from Safari").font(.headline)
                }
                Text("You can also turn this off from scrap's button in the Safari toolbar, or by right-clicking scrap in the menu bar.")
                    .font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                VStack(alignment: .leading, spacing: 8) {
                    Toggle("SoundCloud", isOn: $scrobbleSoundCloud)
                    Toggle("YouTube Music", isOn: $scrobbleYouTubeMusic)
                    Toggle("YouTube", isOn: $scrobbleYouTube)
                    VStack(alignment: .leading, spacing: 4) {
                        Toggle("Scrobble any video anyway", isOn: $scrobbleAnyYouTubeVideo)
                            .disabled(!scrobbleYouTube)
                        if scrobbleAnyYouTubeVideo {
                            Label("Every YouTube video you watch for long enough will be scrobbled, including podcasts, vlogs and other videos that aren't music. The channel name is used as the artist unless the title reads \"Artist - Title\".", systemImage: "exclamationmark.triangle.fill")
                                .font(.caption)
                                .foregroundStyle(.orange)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .padding(.leading, 20)
                    Toggle("Spotify (open.spotify.com)", isOn: $scrobbleSpotifyWeb)
                    Toggle("Apple Music (music.apple.com)", isOn: $scrobbleAppleMusicWeb)
                    Toggle("[untitled] (untitled.stream)", isOn: $scrobbleUntitledWeb)
                }
                .disabled(!enabled)
                SafariExtensionStatusView(enabled: enabled)
                Divider()
                Text("Set up")
                    .font(.headline)
                VStack(alignment: .leading, spacing: 6) {
                    Text("1. In Safari, open Settings > Extensions and turn on scrap.")
                    Text("2. Allow scrap on soundcloud.com, youtube.com, open.spotify.com, music.apple.com and untitled.stream.")
                    Text("3. Play something. Keep scrap running while you listen.")
                }
                .font(.callout)
                Text("Builds that aren't signed also need Safari → Settings → Advanced → Show features for web developers, then Settings > Developer > Allow unsigned extensions. Safari turns this off each time it quits.")
                    .font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                Divider()
                Text("Good to know")
                    .font(.headline)
                VStack(alignment: .leading, spacing: 6) {
                    Text("YouTube scrobbles auto-generated songs and videos from Official Artist Channels, using the channel as the artist. Other videos are only scrobbled when the title reads \"Artist - Title\", unless Scrobble any video anyway is on. Tags like (Official Video) and (Lyrics) are removed.")
                    Text("SoundCloud titles written as \"Artist - Title\" are split into artist and title. Other tracks use the uploader's name as the artist.")
                    Text("If Spotify is already connected to last.fm, it scrobbles the web player too, so Spotify is off here by default.")
                    Text("Ads are skipped on YouTube and YouTube Music. When several tabs are open, the one that's playing is scrobbled.")
                }
                .font(.caption).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(16)
        }
        .onReceive(NotificationCenter.default.publisher(for: SafariExtension.scrobblingChanged)) { _ in
            enabled = BrowserPlaybackStore.isEnabled()
        }
        .task {
            while !Task.isCancelled {
                enabled = BrowserPlaybackStore.isEnabled()
                try? await Task.sleep(for: .seconds(2))
            }
        }
    }
}

struct SafariExtensionStatusView: View {
    let enabled: Bool
    @State private var status: SafariExtension.Status?
    @State private var playing: (PlaybackService, BrowserPlayback)?

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Circle().fill(color).frame(width: 7, height: 7)
                Text(message).font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if status != .on {
                Button("Open Safari Extension Settings…") { SafariExtension.openSettings() }
                    .controlSize(.small)
            }
        }
        .task {
            while !Task.isCancelled {
                status = await SafariExtension.status()
                playing = SafariExtension.latest()
                try? await Task.sleep(for: .seconds(2))
            }
        }
    }

    private var message: String {
        if status == .on, !enabled { return "Scrobbling from Safari is off." }
        if let (service, playback) = playing {
            if playback.isMusic == false, !UserDefaults.standard.bool(forKey: "scrobbleAnyYouTubeVideo") {
                return "Not scrobbling this \(service.name) video because it doesn't look like music: \(playback.title)"
            }
            let state = !service.isEnabled ? "Not scrobbling \(service.name)" : playback.isPlaying ? "Reading \(service.name)" : "Paused in \(service.name)"
            return "\(state): \(playback.title) – \(playback.artist)"
        }
        switch status {
        case nil: return "Checking the Safari extension…"
        case .on: return "The Safari extension is on. Play something on a supported site in Safari."
        case .off: return "Turn on scrap in Safari > Settings > Extensions, and allow it on the sites you want to scrobble."
        case .unavailable: return "Safari can't find scrap's extension. Move scrap to Applications and open it again. Unsigned builds also need Safari > Settings > Developer > Allow unsigned extensions."
        }
    }

    private var color: Color {
        if status == .on, !enabled { return .secondary }
        if let (service, playback) = playing { return playback.isPlaying && service.isEnabled ? .green : .secondary }
        switch status {
        case .on: return .green
        case .off: return .orange
        case .unavailable: return .red
        case nil: return .secondary
        }
    }
}
