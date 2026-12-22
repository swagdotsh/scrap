import Foundation
import AppKit
import ImageIO
import UniformTypeIdentifiers
import Testing
@testable import scrap

@MainActor
struct scrapTests {
    private func animatedArtworkData() throws -> Data {
        let data = NSMutableData()
        let destination = try #require(CGImageDestinationCreateWithData(data, UTType.gif.identifier as CFString, 2, nil))
        for red in [CGFloat(0), CGFloat(1)] {
            let context = try #require(CGContext(data: nil, width: 4, height: 2, bitsPerComponent: 8,
                                                 bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                                 bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
            context.setFillColor(red: red, green: 0, blue: 1 - red, alpha: 1)
            context.fill(CGRect(x: 0, y: 0, width: 4, height: 2))
            CGImageDestinationAddImage(destination, try #require(context.makeImage()),
                                       [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFDelayTime: 0.1]] as CFDictionary)
        }
        #expect(CGImageDestinationFinalize(destination))
        return data as Data
    }

    @Test func albumArtworkPreservesGIFFramesAndFillsItsBounds() throws {
        let image = try #require(AlbumArtwork.decode(animatedArtworkData()))
        let representation = try #require(image.representations.first as? NSBitmapImageRep)
        #expect((representation.value(forProperty: .frameCount) as? NSNumber)?.intValue == 2)

        let view = AlbumArtwork.ArtworkContainer(frame: NSRect(x: 0, y: 0, width: 44, height: 44))
        view.imageView.image = image
        view.layout()
        #expect(view.imageView.animates)
        #expect(view.imageView.frame == NSRect(x: -22, y: 0, width: 88, height: 44))
        #expect(view.hitTest(NSPoint(x: 22, y: 22)) == nil)
    }

    @Test func stillArtworkSkipsAnimatedAndBrokenCandidatesAndStopsAtStill() async throws {
        let gif = try animatedArtworkData()
        #expect(ArtworkCandidates.isAnimated(gif))
        let source = try #require(CGImageSourceCreateWithData(gif as CFData, nil))
        let frame = try #require(CGImageSourceCreateImageAtIndex(source, 1, nil))
        let png = try #require(NSBitmapImageRep(cgImage: frame).representation(using: .png, properties: [:]))
        #expect(!ArtworkCandidates.isAnimated(png))
        let urls = (1...4).map { URL(string: "https://example.com/cover-\($0)")! }
        var fetched: [URL] = []
        let image = await ArtworkCandidates.loadStill(urls: [urls[0], urls[0]] + Array(urls.dropFirst())) { url in
            fetched.append(url)
            if url == urls[0] { return gif }
            if url == urls[1] { return Data("invalid image".utf8) }
            return png
        }
        #expect(fetched == Array(urls.prefix(3)))
        let still = try #require(image)
        let bitmap = NSBitmapImageRep(cgImage: try #require(still.cgImage(forProposedRect: nil, context: nil, hints: nil)))
        let color = try #require(bitmap.colorAt(x: 0, y: 0)?.usingColorSpace(.deviceRGB))
        #expect(color.redComponent > 0.9)

        let fallback = try #require(await ArtworkCandidates.loadStill(urls: [urls[0]]) { _ in gif })
        let fallbackData = try #require(fallback.tiffRepresentation)
        #expect(!ArtworkCandidates.isAnimated(fallbackData))
        let missing = await ArtworkCandidates.loadStill(urls: urls) { _ in nil }
        #expect(missing == nil)
    }

    @Test func nowPlayingCanPreferAnimationAndFallsBackToStill() async throws {
        let gif = try animatedArtworkData()
        let still = try #require(ArtworkCandidates.stillImage(gif)?.tiffRepresentation)
        let urls = (1...3).map { URL(string: "https://example.com/cover-\($0)")! }
        var fetched: [URL] = []
        let preferred = try #require(await ArtworkCandidates.loadNowPlaying(urls: urls, preferAnimated: true) { url in
            fetched.append(url)
            return url == urls[0] ? still : gif
        })
        #expect(fetched == Array(urls.prefix(2)))
        let bitmap = try #require(preferred.representations.first as? NSBitmapImageRep)
        #expect((bitmap.value(forProperty: .frameCount) as? NSNumber)?.intValue == 2)

        fetched = []
        let ordinary = try #require(await ArtworkCandidates.loadNowPlaying(urls: urls, preferAnimated: false) { url in
            fetched.append(url)
            return url == urls[0] ? still : gif
        })
        #expect(fetched == [urls[0]])
        #expect(!ArtworkCandidates.isAnimated(try #require(ordinary.tiffRepresentation)))

        fetched = []
        let fallback = await ArtworkCandidates.loadNowPlaying(urls: urls, preferAnimated: true) { url in
            fetched.append(url)
            return url == urls[0] ? still : nil
        }
        #expect(fetched == urls)
        #expect(fallback != nil)
    }

    @Test func coverCandidatesKeepPreferredOrderAndRemoveDuplicates() {
        let rows = [
            ["#text": "https://example.com/small"],
            ["#text": "https://example.com/large"],
            ["#text": "https://example.com/large"],
            ["#text": "http://example.com/insecure"],
            ["#text": ""]
        ]
        #expect(ArtworkCandidates.urls(rows).map(\.absoluteString) == ["https://example.com/large", "https://example.com/small"])
        let link = MusicLink.parse(["name": "Album", "url": "https://last.fm/music/Artist/Album", "image": rows]).first
        #expect(link?.imageAlternatives == ArtworkCandidates.urls(rows))
    }

    private let track = PlayingTrack(title: "A&B + C", artist: "Artist", album: "Album", duration: 60)

    @Test func tagsTrimWhitespaceAndDeduplicateWithoutChangingSpelling() throws {
        #expect(try LastFMClient.parseTags(" hip hop, , Hip Hop, electronic & pop, 日本語 ") == ["hip hop", "electronic & pop", "日本語"])
    }

    @Test func tagsEnforceLastFMLimit() throws {
        #expect(throws: NSError.self) { try LastFMClient.parseTags(" , \n ") }
        #expect(try LastFMClient.parseTags((1...10).map { "tag\($0)" }.joined(separator: ",")).count == 10)
        #expect(throws: NSError.self) { try LastFMClient.parseTags((1...11).map { "tag\($0)" }.joined(separator: ",")) }
    }

    @Test func artistTagsNeverIncludeTrackParameter() {
        #expect(TagTarget.artist.parameters(for: track) == ["artist": "Artist"])
        #expect(TagTarget.track.parameters(for: track) == ["artist": "Artist", "track": "A&B + C"])
        let encoded = LastFMClient.formBody(["tags": "R&B, 日本語 + pop"])
        #expect(encoded == "tags=R%26B%2C%20%E6%97%A5%E6%9C%AC%E8%AA%9E%20%2B%20pop")
    }

    @Test func spotifyDurationUsesMilliseconds() {
        #expect(NowPlayingListener.duration(180_000, from: .spotify) == 180)
        #expect(NowPlayingListener.duration(180, from: .appleMusic) == 180)
        #expect(NowPlayingListener.duration(0, from: .spotify) == nil)
    }

    @Test func untitledPlaybackUsesProjectAsAlbumAndRequiresArtist() {
        let playing = UntitledPlayback.parse("Take Advantage (prod. andrzxz + Tenguzavr)\n 0:46  /  2:29 What's Left? · zekkie", isPlaying: true)
        #expect(playing?.track.title == "Take Advantage (prod. andrzxz + Tenguzavr)")
        #expect(playing?.track.artist == "zekkie")
        #expect(playing?.track.album == "What's Left?")
        #expect(playing?.track.duration == 149)
        #expect(playing?.position == 46)
        #expect(playing?.isPlaying == true)
        #expect(UntitledPlayback.parse("Song\n 0:46 / 2:29 Project · ", isPlaying: true) == nil)
    }

    @Test func untitledNoticeAppearsAfterAnUpdateRemovedAccessUntilFixedOrIgnored() {
        func decide(_ previous: String?, _ current: String = "2.0", enabled: Bool = true, granted: Bool? = true,
                    trusted: Bool = false, pending: Bool = false, ignored: Bool = false) -> UntitledAccessNotice.Decision {
            UntitledAccessNotice.decide(previousBuild: previous, currentBuild: current, enabled: enabled, wasGranted: granted,
                                        trusted: trusted, pending: pending, ignoredForever: ignored)
        }
        let shown = UntitledAccessNotice.Decision(show: true, pending: true)
        let nothing = UntitledAccessNotice.Decision(show: false, pending: false)
        #expect(decide("1.9") == shown)
        #expect(decide(nil, "1.9", granted: nil) == shown)
        #expect(decide("2.0", pending: true) == shown)
        #expect(decide("2.0") == nothing)
        #expect(decide("1.9", granted: false) == nothing)
        #expect(decide("1.9", trusted: true, pending: true) == nothing)
        #expect(decide("1.9", enabled: false, pending: true) == nothing)
        #expect(decide("1.9", ignored: true) == UntitledAccessNotice.Decision(show: false, pending: true))
    }

    @Test func untitledPlayerBarFromVersion113() {
        let texts = [" · ", "3 tracks · 6m 33s", "drake classic remix (miphy)", "0:24", " / ", "2:29", "songs from camp star · zekkie"]
        let playing = UntitledPlayback.parse(barTexts: texts, transportButton: "Pause")
        #expect(playing?.track.title == "drake classic remix (miphy)")
        #expect(playing?.track.artist == "zekkie")
        #expect(playing?.track.album == "songs from camp star")
        #expect(playing?.track.duration == 149)
        #expect(playing?.position == 24)
        #expect(playing?.isPlaying == true)
        #expect(UntitledPlayback.parse(barTexts: texts, transportButton: "Play")?.isPlaying == false)
        #expect(UntitledPlayback.parse(barTexts: ["Song", "0:24", "2:29", "Project · zekkie"], transportButton: "Pause")?.track.title == "Song")
        #expect(UntitledPlayback.parse(barTexts: ["3 tracks · 6m 33s", "Pause"], transportButton: "Pause") == nil)
        #expect(UntitledPlayback.parse(barTexts: ["Song", "0:24", " / ", "2:29", "Project · "], transportButton: "Pause") == nil)
    }

    @Test func pausesDoNotCountAndRepeatStartsANewScrobble() {
        let engine = ScrobbleEngine()
        let start = Date(timeIntervalSince1970: 1000)
        var submissions: [Date] = []
        engine.onScrobble = { _, date in submissions.append(date) }
        for second in 0...15 { engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(Double(second))) }
        engine.update(track: track, isPlaying: false, now: start.addingTimeInterval(16))
        engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(100))
        #expect(engine.accumulatedPlayTime == 16)
        for second in 101...114 { engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(Double(second))) }
        #expect(submissions == [start])
        engine.update(track: track, isPlaying: true, restarted: true, now: start.addingTimeInterval(115))
        for second in 116...145 { engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(Double(second))) }
        #expect(submissions == [start, start.addingTimeInterval(115)])
    }

    @Test func sleepAndShortTracksDoNotScrobble() {
        let engine = ScrobbleEngine()
        var count = 0
        engine.onScrobble = { _, _ in count += 1 }
        let start = Date(timeIntervalSince1970: 1000)
        engine.update(track: track, isPlaying: true, now: start)
        engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(600))
        #expect(engine.accumulatedPlayTime == 0)
        let short = PlayingTrack(title: "Short", artist: "Artist", album: "", duration: 30)
        for second in 601...650 { engine.update(track: short, isPlaying: true, now: start.addingTimeInterval(Double(second))) }
        #expect(count == 0)
    }

    @Test func pausedTrackDoesNotPublishNowPlaying() {
        let engine = ScrobbleEngine()
        var count = 0
        engine.onNowPlaying = { _ in count += 1 }
        engine.update(track: track, isPlaying: false)
        #expect(count == 0)
        engine.update(track: track, isPlaying: true)
        engine.update(track: track, isPlaying: true)
        #expect(count == 1)
    }

    @Test func savedAccountWithoutAppCredentialsIsNotShownAsConnected() {
        let status = LastFMClient.accountStatus(isConfigured: false, hasSession: true, username: "listener")
        #expect(status.contains("Account saved as listener"))
        #expect(!status.contains("Connected as"))
        #expect(LastFMClient.accountStatus(isConfigured: true, hasSession: false, username: "listener").contains("Connect your"))
        #expect(LastFMClient.accountStatus(isConfigured: true, hasSession: true, username: "listener") == "Connected as listener.")
    }

    @Test func savedAccountsAreLimitedAndMatchedWithoutCase() throws {
        let first = LastFMAccount(username: "Listener", sessionKey: "one")
        var accounts = try #require(LastFMClient.adding(first, to: []))
        accounts = try #require(LastFMClient.adding(LastFMAccount(username: "listener", sessionKey: "two"), to: accounts))
        #expect(accounts.count == 1)
        #expect(accounts.first?.sessionKey == "two")
        for number in 2...LastFMClient.maxAccounts {
            accounts = try #require(LastFMClient.adding(LastFMAccount(username: "user\(number)", sessionKey: "\(number)"), to: accounts))
        }
        #expect(accounts.count == 5)
        #expect(LastFMClient.adding(LastFMAccount(username: "sixth", sessionKey: "6"), to: accounts) == nil)
        #expect(LastFMClient.adding(LastFMAccount(username: "USER3", sessionKey: "new"), to: accounts)?[2].sessionKey == "new")
        #expect(accounts.map(\.username) == ["listener", "user2", "user3", "user4", "user5"])
    }

    @Test func crashReportsHaveVersionsAndReadableSymbols() throws {
        let header = CrashReporter.headerText(info: ["CFBundleShortVersionString": "1.9", "CFBundleVersion": "1.9"], os: "Version 27.0")
        #expect(header.hasPrefix("scrap 1.9 (1.9)\nmacOS Version 27.0\n"))
        #expect(!header.contains(NSUserName()))
        let line = "3   scrap   0x0000000104a2c3f8 $s5scrap11ContentViewV4bodyQrvg + 120"
        let readable = CrashReporter.demangled(line)
        #expect(readable.contains("scrap.ContentView.body"))
        #expect(readable.hasPrefix("3   scrap   0x0000000104a2c3f8 "))
        #expect(CrashReporter.demangled("no symbols here") == "no symbols here")
    }

    @Test func crashReportLinksToAPrefilledIssue() throws {
        let report = CrashReport(text: "scrap 1.9 (1.9)\nmacOS 27.0\n\nSignal: SIGTRAP (Swift runtime error)\n\nBacktrace:\n" + String(repeating: "frame\n", count: 3000),
                                 date: Date())
        #expect(report.summary == "Signal: SIGTRAP (Swift runtime error)")
        let url = report.issueURL()
        let items = try #require(URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems)
        #expect(url.absoluteString.hasPrefix("https://github.com/swagdotsh/scrap/issues/new?"))
        #expect(items.first { $0.name == "title" }?.value == "Crash: Signal: SIGTRAP (Swift runtime error)")
        let body = try #require(items.first { $0.name == "body" }?.value)
        #expect(body.contains("report shortened"))
        #expect(body.count < 6500)
    }

    @Test func environmentParserHandlesQuotesAndEquals() {
        let values = AppConfiguration.parse("# ignored\nLASTFM_API_KEY = 'abc=123'\nLASTFM_SHARED_SECRET=\"secret\"\n")
        #expect(values["LASTFM_API_KEY"] == "abc=123")
        #expect(values["LASTFM_SHARED_SECRET"] == "secret")
    }

    @Test func spotifyArtistImagePicksExactMatchAtUsableSize() throws {
        let json = """
        {"artists":{"items":[
          {"name":"Bjork Tribute","images":[{"url":"https://i.scdn.co/image/wrong","width":640,"height":640}]},
          {"name":"Björk","images":[
            {"url":"https://i.scdn.co/image/large","width":640,"height":640},
            {"url":"https://i.scdn.co/image/medium","width":320,"height":320},
            {"url":"https://i.scdn.co/image/small","width":160,"height":160}]}
        ]}}
        """
        let results = try JSONDecoder().decode(SpotifyArtistSearchResponse.self, from: Data(json.utf8))
        #expect(results.imageURL(for: "bjork")?.absoluteString == "https://i.scdn.co/image/medium")
        #expect(results.imageURL(for: "Unknown Artist") == nil)
    }

    @Test func artistImageCacheExpiresAfter24Hours() async throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let cache = ArtistImageDiskCache(directory: directory)
        await cache.store(Data([1, 2, 3]), for: "artist")
        await cache.store(nil, for: "nobody")
        guard case .image(let data, _) = await cache.read("artist") else { Issue.record("image not cached"); return }
        #expect(data == Data([1, 2, 3]))
        guard case .noImage = await cache.read("nobody") else { Issue.record("missing image not remembered"); return }
        #expect(await cache.read("artist", now: Date().addingTimeInterval(24 * 60 * 60 + 1)) == nil)
        #expect(await cache.read("artist") == nil)
    }

    @Test func listeningHistoryDistinguishesZeroAndUnavailable() {
        #expect(ListeningDetails(artistCount: 0, trackCount: 0).summary(for: track) == "You've never scrobbled Artist before.")
        #expect(ListeningDetails(artistCount: 12, trackCount: 0).summary(for: track) == "You've scrobbled Artist 12 times, but not this track.")
        #expect(ListeningDetails(artistCount: 12, trackCount: 3).summary(for: track) == "You've scrobbled Artist 12 times and A&B + C 3 times.")
        #expect(ListeningDetails().summary(for: track) == "Listening history unavailable.")
    }

    @Test func friendsDecodeRecentAndMissingListening() {
        let friend = FriendActivity.parse(["name": "alex", "recenttrack": ["name": "Song", "artist": ["#text": "Artist"]]])
        #expect(friend?.track == "Song")
        #expect(friend?.artist == "Artist")
        #expect(FriendActivity.parse(["name": "alex"])?.track == nil)
        #expect(FriendActivity.parse([:]) == nil)
    }

    @Test func artistBiographyAndLinksAreCleaned() {
        #expect(ArtistDetails.plainBiography("A &amp; B. <a href='https://last.fm'>Read more</a>") == "A & B.")
        #expect(ArtistDetails.plainBiography("<a href='https://last.fm'>Read more</a>").isEmpty)
        let rows: [[String: Any]] = (1...7).map { ["name": "Tag \($0)", "url": "http://www.last.fm/tag/\($0)"] }
        let links = MusicLink.parse(rows, limit: 5)
        #expect(links.count == 5)
        #expect(links.first?.url.scheme == "https")
        #expect(MusicLink.parse([["name": "Invalid", "url": "javascript:alert(1)"]]).isEmpty)
    }

    @Test func suspendedScrobblingExcludesPausedTime() {
        let engine = ScrobbleEngine()
        let start = Date(timeIntervalSince1970: 1000)
        engine.update(track: track, isPlaying: true, now: start)
        engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(1))
        engine.suspendTiming()
        engine.update(track: track, isPlaying: false, now: start.addingTimeInterval(2))
        engine.update(track: track, isPlaying: false, now: start.addingTimeInterval(60))
        #expect(engine.accumulatedPlayTime == 1)
        engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(61))
        engine.update(track: track, isPlaying: true, now: start.addingTimeInterval(62))
        #expect(engine.accumulatedPlayTime == 2)
    }

    @Test func formEncodingPreservesSpecialCharacters() {
        #expect(LastFMClient.formBody(["track": "A&B + C=é"]) == "track=A%26B%20%2B%20C%3D%C3%A9")
    }

    @Test func featuredArtistsCanBeRemovedFromTitles() {
        #expect(LastFMClient.removingFeaturedArtists(from: "Wants and Needs (feat. Lil Baby)") == "Wants and Needs")
        #expect(LastFMClient.removingFeaturedArtists(from: "Rich Flex (with 21 Savage)") == "Rich Flex")
        #expect(LastFMClient.removingFeaturedArtists(from: "Song [Ft. Someone] (Remix)") == "Song (Remix)")
        #expect(LastFMClient.removingFeaturedArtists(from: "Without Me") == "Without Me")
        #expect(LastFMClient.removingFeaturedArtists(from: "(with you)") == "(with you)")
        let track = PlayingTrack(title: "Laugh Now Cry Later (feat. Lil Durk)", artist: "Drake", album: "", duration: nil)
        #expect(LastFMClient.metadata(for: track, removeAlbumTypeSuffix: false, usePrimaryArtist: false)["track"] == track.title)
        #expect(LastFMClient.metadata(for: track, removeAlbumTypeSuffix: false, usePrimaryArtist: false, removeFeaturedArtists: true)["track"] == "Laugh Now Cry Later")
    }

    @Test func submissionMetadataCanCleanAlbumAndArtistNames() {
        let collaboration = PlayingTrack(
            title: "No Church in the Wild",
            artist: "JAY-Z & Kanye West",
            album: "Watch the Throne - EP",
            duration: 272
        )

        let unchanged = LastFMClient.metadata(
            for: collaboration,
            removeAlbumTypeSuffix: false,
            usePrimaryArtist: false
        )
        #expect(unchanged["artist"] == "JAY-Z & Kanye West")
        #expect(unchanged["album"] == "Watch the Throne - EP")

        let cleaned = LastFMClient.metadata(
            for: collaboration,
            removeAlbumTypeSuffix: true,
            usePrimaryArtist: true
        )
        #expect(cleaned["artist"] == "JAY-Z")
        #expect(cleaned["album"] == "Watch the Throne")

        let single = PlayingTrack(title: "Song", artist: "Artist", album: "Song - Single", duration: 180)
        #expect(LastFMClient.metadata(for: single, removeAlbumTypeSuffix: true, usePrimaryArtist: true)["album"] == "Song")

        let threeArtists = PlayingTrack(
            title: "Ran To Atlanta",
            artist: "Drake, Future & Molly Santana",
            album: "Ran To Atlanta - Single",
            duration: 180
        )
        let threeArtistsMetadata = LastFMClient.metadata(
            for: threeArtists,
            removeAlbumTypeSuffix: true,
            usePrimaryArtist: true
        )
        #expect(threeArtistsMetadata["artist"] == "Drake")
    }
    @Test func appleMusicEditionCleanupRequiresBothSettings() {
        let track = PlayingTrack(title: "Out", artist: "SoFaygo", album: "Pink Heartz (Apple Music Edition)", duration: 180)
        for parentEnabled in [false, true] {
            for editionEnabled in [false, true] {
                let metadata = LastFMClient.metadata(for: track, removeAlbumTypeSuffix: parentEnabled,
                                                     removeAppleMusicEdition: editionEnabled, usePrimaryArtist: false)
                #expect(metadata["album"] == (parentEnabled && editionEnabled ? "Pink Heartz" : track.album))
            }
        }
        let middle = PlayingTrack(title: "Song", artist: "Artist", album: "Album (Apple Music Edition) Deluxe", duration: 180)
        #expect(LastFMClient.metadata(for: middle, removeAlbumTypeSuffix: true,
                                     removeAppleMusicEdition: true, usePrimaryArtist: false)["album"] == middle.album)
    }

    @Test func creditedArtistsSplitsCollaborations() {
        #expect(LastFMClient.creditedArtists(in: "Yeat & Lyfestyle Corporation") == ["Yeat", "Lyfestyle Corporation"])
        #expect(LastFMClient.creditedArtists(in: "Kanye West & JAY-Z") == ["Kanye West", "JAY-Z"])
        #expect(LastFMClient.creditedArtists(in: "A, B & C") == ["A", "B", "C"])
        #expect(LastFMClient.creditedArtists(in: "Earth, Wind & Fire & Guest") == ["Earth, Wind & Fire", "Guest"])
        #expect(LastFMClient.creditedArtists(in: "Yeat") == ["Yeat"])
        #expect(LastFMClient.creditedArtists(in: "Yeat & yeat") == ["Yeat"])
    }

    @Test func sharedPreservedNamesKeepBandsWhole() {
        let shared = ["Tyler, The Creator", "Simon & Garfunkel", "Simon"]
        #expect(LastFMClient.creditedArtists(in: "Tyler, The Creator & Kali Uchis", preservedArtistNames: "", sharedNames: shared)
                == ["Tyler, The Creator", "Kali Uchis"])
        #expect(LastFMClient.primaryArtist(in: "simon & garfunkel", preservedArtistNames: "", sharedNames: shared) == "simon & garfunkel")
        #expect(LastFMClient.primaryArtist(in: "Simon & Guest", preservedArtistNames: "", sharedNames: shared) == "Simon")
        #expect(LastFMClient.creditedArtists(in: "Drake, Future & Molly Santana", preservedArtistNames: "", sharedNames: shared)
                == ["Drake", "Future", "Molly Santana"])
        #expect(LastFMClient.primaryArtist(in: "Yeat & Guest", preservedArtistNames: "Yeat & Guest", sharedNames: []) == "Yeat & Guest")
    }

    @Test func preservedArtistListParses() throws {
        #expect(PreservedArtistList.parse("# comment\n\n  Hall & Oates  \nhall & oates\nSam & Dave\n") == ["Hall & Oates", "Sam & Dave"])
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("scrap/PreservedArtists.txt")
        let names = PreservedArtistList.parse(try String(contentsOf: file, encoding: .utf8))
        #expect(names.count > 300)
        #expect(names.contains("Earth, Wind & Fire"))
        #expect(names.contains("Tyler, The Creator"))
        #expect(names.allSatisfy { $0.contains("&") || $0.contains(", ") })
    }

    @Test func primaryArtistPreservesBandNames() {
        for name in ["Earth, Wind & Fire", "earth, wind & fire", "Earth, Wind & Fire & Guest", "Earth, Wind & Fire, Guest"] {
            let track = PlayingTrack(title: "September", artist: name, album: "", duration: 180)
            let metadata = LastFMClient.metadata(for: track, removeAlbumTypeSuffix: false, usePrimaryArtist: true)
            #expect(metadata["artist"]?.lowercased() == "earth, wind & fire")
        }
        let track = PlayingTrack(title: "Song", artist: "Simon & Garfunkel & Guest", album: "", duration: 180)
        let metadata = LastFMClient.metadata(for: track, removeAlbumTypeSuffix: false, usePrimaryArtist: true,
                                             preservedArtistNames: "Simon\nSimon & Garfunkel\n")
        #expect(metadata["artist"] == "Simon & Garfunkel")
        let other = PlayingTrack(title: "Song", artist: "Earth, Wind & Fireplace & Guest", album: "", duration: 180)
        #expect(LastFMClient.metadata(for: other, removeAlbumTypeSuffix: false, usePrimaryArtist: true)["artist"] == "Earth")
        #expect(LastFMClient.metadata(for: track, removeAlbumTypeSuffix: false, usePrimaryArtist: false)["artist"] == track.artist)
    }

    @Test func artistCollageColumnsKeepLeadArtistsLarger() {
        let shapes = (1...9).map { count in ArtistPortrait.columns(of: Array(1...count)).map(\.count) }
        #expect(shapes == [[1], [1, 1], [1, 2], [2, 2], [1, 2, 2], [2, 2, 2], [2, 2, 3], [2, 3, 3], [3, 3, 3]])
        #expect(ArtistPortrait.columns(of: Array(1...5)).flatMap { $0 } == Array(1...5))
    }

    @Test func discordUsesPreferredCoversByDefault() throws {
        let defaults = try #require(UserDefaults(suiteName: "scrapTests.discordPreferredCovers"))
        defaults.removePersistentDomain(forName: "scrapTests.discordPreferredCovers")
        #expect(DiscordPresenceSettings().usePreferredCovers)
        defaults.set(true, forKey: DiscordKey.showCover)
        #expect(DiscordPresenceSettings.load(defaults).usePreferredCovers)
        defaults.set(false, forKey: DiscordKey.usePreferredCovers)
        #expect(!DiscordPresenceSettings.load(defaults).usePreferredCovers)
        defaults.removePersistentDomain(forName: "scrapTests.discordPreferredCovers")
    }
}
