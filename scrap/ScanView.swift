import SwiftUI
import MediaPlayer

struct MissedPlay: Identifiable {
    let id: MPMediaEntityPersistentID
    let track: PlayingTrack
    let startedAt: Date
    let artwork: UIImage?

    /// The song plus the moment it was played, so a later play of the same song is new again.
    var handledKey: String { "\(id)-\(Int(startedAt.timeIntervalSince1970))" }
}

/// Plays you already scrobbled or swiped away from the missed list, so a scan doesn't keep
/// offering them (for example when last.fm quietly ignores a scrobble).
enum HandledMissedPlays {
    private static let key = "handledMissedPlays"

    static func contains(_ play: MissedPlay) -> Bool {
        stored()[play.handledKey] != nil
    }

    static func add(_ plays: [MissedPlay]) {
        guard !plays.isEmpty else { return }
        let cutoff = Date().addingTimeInterval(-MissedPlayScanner.window - 24 * 60 * 60).timeIntervalSince1970
        var entries = stored().filter { $0.value >= cutoff }
        for play in plays { entries[play.handledKey] = play.startedAt.timeIntervalSince1970 }
        UserDefaults.standard.set(entries, forKey: key)
    }

    private static func stored() -> [String: Double] {
        UserDefaults.standard.dictionary(forKey: key) as? [String: Double] ?? [:]
    }
}

/// One scan's results. A fresh id per scan makes the sheet build a new list each time instead
/// of keeping a stale (possibly empty) one.
struct MissedPlayBatch: Identifiable {
    let id = UUID()
    let plays: [MissedPlay]
}

enum MissedPlayScanner {
    static let window: TimeInterval = 14 * 24 * 60 * 60

    @MainActor
    static func scan(lastFM: LastFMClient, now: Date = .now) async throws -> [MissedPlay] {
        let cutoff = now.addingTimeInterval(-window)
        let songs = (MPMediaQuery.songs().items ?? []).filter {
            ($0.lastPlayedDate ?? .distantPast) >= cutoff && $0.playbackDuration > 30 && $0.title != nil && $0.artist != nil
        }
        guard !songs.isEmpty else { return [] }
        let scrobbled = try await lastFM.scrobbledPlays(from: cutoff.addingTimeInterval(-3600), to: now)
            .map { (artist: $0.artist.lowercased(), title: $0.title.lowercased(), date: $0.date) }
        let pending = lastFM.pendingPlays
            .map { (artist: $0.track.artist.lowercased(), title: $0.track.title.lowercased(), date: $0.startedAt) }
        let known = scrobbled + pending

        return songs.compactMap { song -> MissedPlay? in
            guard let title = song.title, let artist = song.artist, let lastPlayed = song.lastPlayedDate else { return nil }
            let startedAt = lastPlayed.addingTimeInterval(-song.playbackDuration)
            let tolerance = song.playbackDuration + 15 * 60
            let scrobbledTitle = lastFM.scrobbledNames(for: PlayingTrack(title: title, artist: artist, album: "", duration: nil)).title.lowercased()
            let matched = known.contains {
                ($0.title == title.lowercased() || $0.title == scrobbledTitle) && artist.lowercased().hasPrefix($0.artist)
                    && abs($0.date.timeIntervalSince(startedAt)) < tolerance
            }
            guard !matched, startedAt >= cutoff else { return nil }
            let track = PlayingTrack(title: title, artist: artist, album: song.albumTitle ?? "", duration: song.playbackDuration)
            let play = MissedPlay(id: song.persistentID, track: track, startedAt: startedAt, artwork: nil)
            guard !HandledMissedPlays.contains(play) else { return nil }
            return MissedPlay(id: song.persistentID, track: track, startedAt: startedAt,
                              artwork: song.artwork?.image(at: CGSize(width: 88, height: 88)))
        }
        .sorted { $0.startedAt > $1.startedAt }
    }

    @MainActor
    static func check(lastFM: LastFMClient, scrobbler: PlayCountScrobbler) async throws -> [MissedPlay] {
        await scrobbler.sync()
        await lastFM.retryPending()
        return try await scan(lastFM: lastFM)
    }
}

enum ScanBanner: Equatable {
    case checking, nothingMissed, noAccess, failed

    var text: String {
        switch self {
        case .checking: "Checking for missed plays…"
        case .nothingMissed: "Nothing found"
        case .noAccess: "No access to Apple Music"
        case .failed: "Couldn't check for missed plays"
        }
    }

    var symbol: String? {
        switch self {
        case .checking: nil
        case .nothingMissed: "xmark.circle.fill"
        case .noAccess: "lock.fill"
        case .failed: "exclamationmark.triangle.fill"
        }
    }
}

struct ScanBannerView: View {
    let banner: ScanBanner

    var body: some View {
        HStack(spacing: 8) {
            if let symbol = banner.symbol {
                Image(systemName: symbol).foregroundStyle(banner == .nothingMissed ? .red : .secondary)
            } else {
                ProgressView().controlSize(.small)
            }
            Text(banner.text).font(.subheadline.weight(.semibold))
        }
        .padding(.horizontal, 16).padding(.vertical, 10)
        .badgeBackground()
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.updatesFrequently)
    }
}

struct ScanView: View {
    @EnvironmentObject private var lastFM: LastFMClient
    @Environment(\.dismiss) private var dismiss
    @State private var plays: [MissedPlay]

    init(plays: [MissedPlay]) {
        _plays = State(initialValue: plays)
    }

    var body: some View {
        NavigationStack {
            List {
                ForEach(plays) { play in
                    Link(destination: play.track.trackURL) {
                        HStack(spacing: 12) {
                            Group {
                                if let artwork = play.artwork {
                                    Image(uiImage: artwork).resizable().scaledToFill()
                                } else {
                                    Image(systemName: "music.note").foregroundStyle(.secondary)
                                        .frame(maxWidth: .infinity, maxHeight: .infinity).background(.quaternary)
                                }
                            }
                            .frame(width: 44, height: 44)
                            .clipShape(.rect(cornerRadius: 7))
                            VStack(alignment: .leading, spacing: 2) {
                                Text(play.track.title).foregroundStyle(.primary).lineLimit(1)
                                Text(play.track.artist).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                            }
                            Spacer(minLength: 0)
                            Text(play.startedAt.formatted(.relative(presentation: .named, unitsStyle: .abbreviated)))
                                .font(.footnote).foregroundStyle(.secondary).monospacedDigit()
                        }
                    }
                }
                .onDelete { offsets in
                    HandledMissedPlays.add(offsets.map { plays[$0] })
                    plays.remove(atOffsets: offsets)
                }
            }
            .tint(.primary)
            .onChange(of: plays.isEmpty) { _, isEmpty in
                if isEmpty { dismiss() }
            }
            .bottomBar {
                if !plays.isEmpty {
                    VStack(spacing: 8) {
                        Button {
                            lastFM.scrobble(plays.map { ($0.track, $0.startedAt) })
                            HandledMissedPlays.add(plays)
                            dismiss()
                        } label: {
                            Text("Scrobble these?").frame(maxWidth: .infinity)
                        }
                        .prominentButtonStyle()
                        .controlSize(.large)
                        Text("Scrobbles older than 2 weeks will be rejected.")
                            .font(.footnote).foregroundStyle(.secondary)
                    }
                    .padding()
                }
            }
            .navigationTitle("\(plays.count) missed")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { dismiss() }
                }
            }
        }
        .musicPages()
    }
}
