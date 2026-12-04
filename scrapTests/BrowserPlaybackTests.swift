import Foundation
import Testing
@testable import scrap

struct BrowserPlaybackTests {
    @Test func messageIsTrimmedAndValidated() throws {
        let playback = try #require(BrowserPlayback(message: [
            "service": "youTubeMusic", "title": "  Windowlicker ", "artist": "Aphex Twin", "album": "",
            "duration": NSNumber(value: 366.2), "position": NSNumber(value: 12), "isPlaying": true,
            "id": "abc123", "artwork": "https://lh3.googleusercontent.com/cover"
        ]))
        #expect(playback.track == PlayingTrack(title: "Windowlicker", artist: "Aphex Twin", album: "", duration: 366.2))
        #expect(playback.isPlaying)
        #expect(playback.id == "abc123")
        #expect(playback.artworkURL?.host == "lh3.googleusercontent.com")
    }

    @Test func musicFlagIsOnlyFalseWhenTheExtensionSaysSo() throws {
        let unknown = try #require(BrowserPlayback(message: ["service": "youTube", "title": "A", "artist": "B"]))
        let vlog = try #require(BrowserPlayback(message: ["service": "youTube", "title": "A", "artist": "B", "isMusic": false]))
        #expect(unknown.isMusic == nil)
        #expect(vlog.isMusic == false)
    }

    @Test func messagesWithoutKnownServiceOrArtistAreRejected() {
        #expect(BrowserPlayback(message: ["service": "bandcamp", "title": "A", "artist": "B"]) == nil)
        #expect(BrowserPlayback(message: ["service": "soundCloud", "title": "A", "artist": " "]) == nil)
    }

    @Test func everyExtensionServiceIsABrowserService() {
        let services = BrowserPlayback.services.compactMap(PlaybackService.init(rawValue:))
        #expect(services.count == BrowserPlayback.services.count)
        #expect(Set(services) == Set(PlaybackService.browserServices))
    }

    @Test func untitledStreamPlaybackIsAccepted() throws {
        let playback = try #require(BrowserPlayback(message: ["service": "untitledWeb", "title": "A", "artist": "B", "isPlaying": true]))
        let service = try #require(PlaybackService(rawValue: playback.service))
        #expect(service.isBrowser)
        #expect(service.iconName == "ServiceUntitled")
    }

    @Test func missingDurationAndInsecureArtworkAreDropped() throws {
        let playback = try #require(BrowserPlayback(message: [
            "service": "soundCloud", "title": "A", "artist": "B", "duration": NSNumber(value: 0),
            "artwork": "http://example.com/a.jpg"
        ]))
        #expect(playback.duration == nil)
        #expect(playback.artworkURL == nil)
        #expect(!playback.isPlaying)
    }

    @Test func storeExpiresStaleSnapshots() throws {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString, isDirectory: true).appendingPathComponent("playback.json")
        defer { try? FileManager.default.removeItem(at: url.deletingLastPathComponent()) }
        let playback = try #require(BrowserPlayback(message: ["service": "soundCloud", "title": "A", "artist": "B", "isPlaying": true]))
        let saved = Date(timeIntervalSince1970: 1_000_000)
        BrowserPlaybackStore.save([playback], now: saved, to: url)
        #expect(BrowserPlaybackStore.load(now: saved.addingTimeInterval(2), from: url) == [playback])
        #expect(BrowserPlaybackStore.load(now: saved.addingTimeInterval(BrowserPlaybackStore.lifetime + 1), from: url).isEmpty)
    }
}

struct BrowserScrobblingSwitchTests {
    @Test func switchDefaultsOnAndPersists() {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString, isDirectory: true).appendingPathComponent("settings.json")
        defer { try? FileManager.default.removeItem(at: url.deletingLastPathComponent()) }
        #expect(BrowserPlaybackStore.isEnabled(at: url))
        BrowserPlaybackStore.setEnabled(false, at: url)
        #expect(!BrowserPlaybackStore.isEnabled(at: url))
        BrowserPlaybackStore.setEnabled(true, at: url)
        #expect(BrowserPlaybackStore.isEnabled(at: url))
    }

    @Test func everyBrowserServiceIsAcceptedFromTheExtension() {
        for service in PlaybackService.browserServices {
            #expect(BrowserPlayback(message: ["service": service.rawValue, "title": "A", "artist": "B"]) != nil)
        }
        #expect(Set(PlaybackService.browserServices.map(\.rawValue)) == Set(BrowserPlayback.services))
    }
}
