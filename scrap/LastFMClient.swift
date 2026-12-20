import Foundation
import CryptoKit
import Combine
import AuthenticationServices
import SwiftUI
import UIKit

nonisolated struct LastFMAccount: Codable, Equatable, Identifiable {
    var username: String
    var sessionKey: String
    var id: String { username.lowercased() }
}

@MainActor
final class LastFMClient: ObservableObject {
    nonisolated static let maxAccounts = 5
    private static let accountsKey = "lastfm_accounts"

    @Published private(set) var sessionKey = KeychainHelper.load(key: "lastfm_session_key")
    @Published private(set) var username = KeychainHelper.load(key: "lastfm_username") {
        didSet { updatePendingCount() }
    }
    @Published private(set) var accounts: [LastFMAccount] = [] {
        didSet { updatePendingCount() }
    }
    var activeAccountID: String? { username?.lowercased() }
    var canAddAccount: Bool { accounts.count < Self.maxAccounts }
    @Published private(set) var pendingToken: String?
    @Published private(set) var lastFMReachable: Bool?
    private var checkingConnection = false
    var connectionHelp: String {
        if !isConfigured { return "Setup needed: last.fm app credentials are missing." }
        if sessionKey == nil { return "Not signed in to last.fm." }
        switch lastFMReachable {
        case true: return "Online (Signed in and able to communicate with last.fm)"
        case false: return "Offline (Unable to communicate with last.fm. Check your connection or try again later)"
        case nil: return "Checking the connection to last.fm…"
        }
    }

    func checkConnection() async {
        guard isConfigured, let sessionKey else { lastFMReachable = nil; return }
        guard !checkingConnection else { return }
        checkingConnection = true
        defer { checkingConnection = false }
        do {
            let result = try await request(["method": "user.getInfo", "sk": sessionKey], post: true)
            guard self.sessionKey == sessionKey else { return }
            lastFMReachable = result["user"] is [String: Any]
        } catch {
            guard self.sessionKey == sessionKey else { return }
            lastFMReachable = false
        }
    }

    @Published var scrobblingPaused = false
    var onScrobbled: ((PlayingTrack) -> Void)?
    @Published private(set) var isBusy = false
    @Published private(set) var status = "Connect your last.fm account to start scrobbling."
    @Published private(set) var pendingCount = 0
    @Published private(set) var isSending = false
    private let apiKey = AppConfiguration.load().apiKey
    private let sharedSecret = AppConfiguration.load().sharedSecret
    var isConfigured: Bool { !apiKey.isEmpty && !sharedSecret.isEmpty }
    var canScrobble: Bool { isConfigured && sessionKey != nil && username != nil }

    static func accountStatus(isConfigured: Bool, hasSession: Bool, username: String?) -> String {
        if !isConfigured {
            if hasSession, let username {
                return "Account saved as \(username). Add the app credentials to scrap/LastFM.env and rebuild scrap to resume scrobbling."
            }
            return "Add app credentials to scrap/LastFM.env and rebuild scrap, then connect last.fm."
        }
        if hasSession, let username { return "Connected as \(username)." }
        return "Connect your last.fm account to start scrobbling."
    }

    private struct Submission: Codable {
        let track: PlayingTrack
        let startedAt: Date
        let username: String
    }
    private var queue: [Submission] = []
    private let defaults: UserDefaults

    private enum DefaultsKey {
        static let removeAlbumTypeSuffix = "removeAlbumTypeSuffix"
        static let usePrimaryArtist = "usePrimaryArtist"
    }

    /// True while the Keychain couldn't be read (e.g. launched in the background before the
    /// first unlock). Nothing is written back in that state, so saved accounts stay intact.
    private var credentialsUnavailable = false
    private var protectedDataObserver: NSObjectProtocol?

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        if let data = defaults.data(forKey: "pendingScrobbles"),
           let saved = try? JSONDecoder().decode([Submission].self, from: data) { queue = saved }
        loadCredentials()
        protectedDataObserver = NotificationCenter.default.addObserver(
            forName: UIApplication.protectedDataDidBecomeAvailableNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.reloadCredentialsIfNeeded() }
        }
    }

    /// Re-reads the Keychain if it was locked when scrap launched.
    func reloadCredentialsIfNeeded() {
        guard credentialsUnavailable, !isBusy, pendingToken == nil else { return }
        loadCredentials()
        if !credentialsUnavailable, canScrobble { Task { await retryPending() } }
    }

    private func loadCredentials() {
        let keyResult = KeychainHelper.read(key: "lastfm_session_key")
        let userResult = KeychainHelper.read(key: "lastfm_username")
        let accountsResult = KeychainHelper.read(key: Self.accountsKey)
        credentialsUnavailable = [keyResult, userResult, accountsResult].contains(.unavailable)
        if case .found(let value) = keyResult { sessionKey = value } else { sessionKey = nil }
        if case .found(let value) = userResult { username = value } else { username = nil }
        accounts = Self.decodeAccounts(accountsResult)
        if !credentialsUnavailable, let sessionKey, let username, !accounts.contains(where: { $0.id == username.lowercased() }),
           let merged = Self.adding(LastFMAccount(username: username, sessionKey: sessionKey), to: accounts) {
            accounts = merged
            try? saveAccounts(merged)
        }
        updatePendingCount()
        status = Self.accountStatus(isConfigured: isConfigured, hasSession: sessionKey != nil, username: username)
    }

    nonisolated static func adding(_ account: LastFMAccount, to accounts: [LastFMAccount], limit: Int = maxAccounts) -> [LastFMAccount]? {
        var accounts = accounts
        if let index = accounts.firstIndex(where: { $0.id == account.id }) {
            accounts[index] = account
            return accounts
        }
        guard accounts.count < limit else { return nil }
        accounts.append(account)
        return accounts
    }

    private static func loadAccounts() -> [LastFMAccount] {
        decodeAccounts(KeychainHelper.read(key: accountsKey))
    }

    private static func decodeAccounts(_ result: KeychainHelper.LoadResult) -> [LastFMAccount] {
        guard case .found(let json) = result,
              let accounts = try? JSONDecoder().decode([LastFMAccount].self, from: Data(json.utf8)) else { return [] }
        return accounts
    }

    private func saveAccounts(_ accounts: [LastFMAccount]) throws {
        if accounts.isEmpty {
            try KeychainHelper.delete(key: Self.accountsKey)
        } else {
            let data = try JSONEncoder().encode(accounts)
            try KeychainHelper.save(key: Self.accountsKey, value: String(decoding: data, as: UTF8.self))
        }
    }

    func switchAccount(to id: String) {
        guard !isBusy, let account = accounts.first(where: { $0.id == id }) else { return }
        guard account.id != activeAccountID || sessionKey == nil else { return }
        do {
            try activate(account)
            status = "Switched to \(account.username)."
            Task { await retryPending() }
        } catch {
            status = "Could not switch accounts: \(error.localizedDescription)"
        }
    }

    func signOut() {
        if let activeAccountID, accounts.contains(where: { $0.id == activeAccountID }) {
            removeAccount(activeAccountID)
        } else {
            guard !isBusy else { return }
            do {
                try clearActiveAccount()
                status = "Signed out. last.fm data removed from Keychain."
            } catch {
                status = "Could not finish signing out: \(error.localizedDescription)"
            }
        }
    }

    func removeAccount(_ id: String) {
        guard !isBusy, let account = accounts.first(where: { $0.id == id }) else { return }
        let remaining = accounts.filter { $0.id != id }
        do {
            try saveAccounts(remaining)
            accounts = remaining
            if id == activeAccountID {
                if let next = remaining.first {
                    try activate(next)
                    status = "Signed out of \(account.username). Switched to \(next.username)."
                    Task { await retryPending() }
                } else {
                    try clearActiveAccount()
                    status = "Signed out. last.fm data removed from Keychain."
                }
            } else {
                status = "Removed \(account.username)."
            }
        } catch {
            accounts = Self.loadAccounts()
            status = "Could not remove \(account.username): \(error.localizedDescription)"
        }
    }

    func removeAllAccounts() {
        guard !isBusy else { return }
        do {
            try saveAccounts([])
            accounts = []
            try clearActiveAccount()
            status = "Signed out. All last.fm accounts removed from Keychain."
        } catch {
            accounts = Self.loadAccounts()
            status = "Could not finish removing accounts: \(error.localizedDescription)"
        }
    }

    private func activate(_ account: LastFMAccount) throws {
        try KeychainHelper.save(key: "lastfm_session_key", value: account.sessionKey)
        try KeychainHelper.save(key: "lastfm_username", value: account.username)
        credentialsUnavailable = false
        resetAccountState()
        sessionKey = account.sessionKey
        username = account.username
    }

    private func clearActiveAccount() throws {
        do {
            try KeychainHelper.delete(key: "lastfm_session_key")
            try KeychainHelper.delete(key: "lastfm_username")
        } catch {
            sessionKey = KeychainHelper.load(key: "lastfm_session_key")
            username = KeychainHelper.load(key: "lastfm_username")
            throw error
        }
        credentialsUnavailable = false
        resetAccountState()
        sessionKey = nil
        username = nil
        pendingToken = nil
    }

    private func resetAccountState() {
        lovedTracks = [:]
        lastFMReachable = nil
    }

    static let authCallbackScheme = "scrap"

    private var approvedSession: (token: String, json: [String: Any])?

    func signIn(with webAuth: WebAuthenticationSession,
                browserSession: WebAuthenticationSession.BrowserSession? = nil) async {
        guard let url = await beginAuth() else { return }
        let callback: URL? = await withTaskGroup(of: URL?.self) { group in
            group.addTask { @MainActor in
                if let browserSession {
                    return try? await webAuth.authenticate(using: url, callbackURLScheme: Self.authCallbackScheme,
                                                           preferredBrowserSession: browserSession)
                }
                return try? await webAuth.authenticate(using: url, callbackURLScheme: Self.authCallbackScheme)
            }
            group.addTask { @MainActor in
                await self.waitForApproval()
                return nil
            }
            let first = await group.next() ?? nil
            group.cancelAll()
            return first
        }
        await completeAuth(callback: callback)
    }

    private func waitForApproval() async {
        guard let token = pendingToken else { return await waitUntilCancelled() }
        while !Task.isCancelled {
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled, pendingToken == token else { break }
            if let json = try? await request(["method": "auth.getSession", "token": token]), json["session"] != nil {
                approvedSession = (token, json)
                return
            }
        }
        await waitUntilCancelled()
    }

    private func waitUntilCancelled() async {
        while !Task.isCancelled { try? await Task.sleep(for: .seconds(60)) }
    }

    func beginAuth() async -> URL? {
        guard isConfigured, !isBusy else { return nil }
        isBusy = true
        defer { isBusy = false }
        do {
            let json = try await request(["method": "auth.getToken"])
            guard let token = json["token"] as? String else { throw failure("last.fm returned no authorization token.") }
            var url = URLComponents(string: "https://www.last.fm/api/auth/")!
            url.queryItems = [URLQueryItem(name: "api_key", value: apiKey), URLQueryItem(name: "token", value: token),
                              URLQueryItem(name: "cb", value: "\(Self.authCallbackScheme)://auth")]
            pendingToken = token
            status = "Approve scrap on last.fm to finish signing in."
            return url.url
        } catch { status = error.localizedDescription; return nil }
    }

    func completeAuth(callback: URL? = nil) async {
        let callbackToken = callback.flatMap { URLComponents(url: $0, resolvingAgainstBaseURL: false)?
            .queryItems?.first(where: { $0.name == "token" })?.value }
        guard let pendingToken, !isBusy else { return }
        if let callbackToken, callbackToken != pendingToken {
            self.pendingToken = nil
            status = "Sign-in didn't match the request scrap started. Try connecting again."
            return
        }
        isBusy = true
        defer { isBusy = false }
        do {
            let json: [String: Any]
            if let approved = approvedSession, approved.token == pendingToken {
                json = approved.json
            } else {
                json = try await request(["method": "auth.getSession", "token": pendingToken])
            }
            approvedSession = nil
            guard let session = json["session"] as? [String: Any], let key = session["key"] as? String,
                  let user = session["name"] as? String else { throw failure("last.fm returned no session.") }
            let account = LastFMAccount(username: user, sessionKey: key)
            guard let updated = Self.adding(account, to: accounts) else {
                self.pendingToken = nil
                throw failure("You can save up to \(Self.maxAccounts) last.fm accounts. Remove one in Settings, then add \(user) again.")
            }
            try saveAccounts(updated)
            accounts = updated
            try activate(account)
            self.pendingToken = nil
            status = "Connected as \(user)."
            await retryPending()
        } catch { status = error.localizedDescription }
    }

    private var loveRevision = 0
    @Published private(set) var lovedTracks: [[String]: Bool] = [:]
    @Published private(set) var loveRequests = Set<[String]>()

    func lovedState(for track: PlayingTrack) -> Bool? {
        lovedTracks[[track.artist, track.title]]
    }

    func refreshLovedState(for track: PlayingTrack) async {
        guard canScrobble else { return }
        do { _ = try await isLoved(track) }
        catch { status = "Could not load loved status: \(error.localizedDescription)" }
    }

    func isLoved(_ track: PlayingTrack) async throws -> Bool {
        guard let username else { throw NSError(domain: "LastFM", code: 0) }
        let revision = loveRevision
        let json = try await request(["method": "track.getInfo", "artist": track.artist, "track": track.title, "username": username])
        guard let info = json["track"] as? [String: Any], let value = info["userloved"] else {
            throw NSError(domain: "LastFM", code: 0)
        }
        let loved = (value as? String) == "1" || (value as? Int) == 1
        guard self.username == username else { throw NSError(domain: "LastFM", code: 0) }
        if revision == loveRevision, !loveRequests.contains([track.artist, track.title]) {
            lovedTracks[[track.artist, track.title]] = loved
        }
        return loved
    }

    private var automaticLoves = Set<[String]>()
    private var automaticLoveAttempts: [[String]: Date] = [:]

    func loveAppleMusicFavorite(_ track: PlayingTrack) {
        guard defaults.bool(forKey: "loveAppleMusicFavorites"), canScrobble,
              let sessionKey else { return }
        let key = [sessionKey, track.artist, track.title]
        guard !automaticLoves.contains(key),
              automaticLoveAttempts[key].map({ Date().timeIntervalSince($0) >= 60 }) ?? true else { return }
        automaticLoveAttempts[key] = Date()
        automaticLoves.insert(key)
        Task {
            let succeeded = await love(track)
            if !succeeded { automaticLoves.remove(key) }
        }
    }

    @discardableResult
    func love(_ track: PlayingTrack, loved: Bool = true) async -> Bool {
        guard isConfigured, let sessionKey else { return false }
        let trackKey = [track.artist, track.title]
        guard !loveRequests.contains(trackKey) else { return false }
        loveRevision += 1
        loveRequests.insert(trackKey)
        defer { loveRequests.remove(trackKey) }
        do {
            _ = try await request(["method": loved ? "track.love" : "track.unlove", "track": track.title, "artist": track.artist, "sk": sessionKey], post: true)
            guard self.sessionKey == sessionKey else { return false }
            lovedTracks[trackKey] = loved
            status = loved ? "Loved \(track.title)." : "Unloved \(track.title)."
            return true
        } catch { status = error.localizedDescription; return false }
    }

    func updateNowPlaying(_ track: PlayingTrack) {
        guard !scrobblingPaused, isConfigured, let sessionKey else { return }
        Task {
            do {
                guard !scrobblingPaused else { return }
                var params = metadata(track)
                params["method"] = "track.updateNowPlaying"
                params["sk"] = sessionKey
                _ = try await request(params, post: true)
            } catch { status = error.localizedDescription }
        }
    }

    func scrobble(_ track: PlayingTrack, startedAt: Date) {
        guard !scrobblingPaused, canScrobble, let username else { return }
        queue.append(Submission(track: track, startedAt: startedAt, username: username))
        persistQueue()
        Task { await retryPending() }
    }

    func scrobble(_ plays: [(track: PlayingTrack, startedAt: Date)], for user: String? = nil) {
        guard !scrobblingPaused, isConfigured, let user = user ?? username, !plays.isEmpty else { return }
        queue.append(contentsOf: plays.map { Submission(track: $0.track, startedAt: $0.startedAt, username: user) })
        persistQueue()
        Task { await retryPending() }
    }

    func recentScrobbles(since date: Date, for user: String? = nil) async throws -> [(artist: String, title: String, date: Date)] {
        guard let username = user ?? username else { return [] }
        let json = try await request(["method": "user.getRecentTracks", "user": username, "limit": "200",
                                      "from": String(Int(date.timeIntervalSince1970))])
        let tracks = (json["recenttracks"] as? [String: Any])?["track"] as? [[String: Any]] ?? []
        return tracks.compactMap { track in
            guard let title = track["name"] as? String,
                  let artist = (track["artist"] as? [String: Any])?["#text"] as? String,
                  let uts = ((track["date"] as? [String: Any])?["uts"] as? String).flatMap(TimeInterval.init) else { return nil }
            return (artist, title, Date(timeIntervalSince1970: uts))
        }
    }

    private func savedSessionKey(for user: String) -> String? {
        let id = user.lowercased()
        if id == activeAccountID { return sessionKey }
        return accounts.first(where: { $0.id == id })?.sessionKey
    }

    func retryPending() async {
        guard !scrobblingPaused, isConfigured, !isSending else { return }
        isSending = true
        defer { isSending = false }
        var skipped = Set<String>()
        while !scrobblingPaused, let index = queue.firstIndex(where: {
            !skipped.contains($0.username.lowercased()) && savedSessionKey(for: $0.username) != nil
        }) {
            let item = queue[index]
            guard let itemSessionKey = savedSessionKey(for: item.username) else { break }
            do {
                var params = metadata(item.track)
                params["method"] = "track.scrobble"
                params["sk"] = itemSessionKey
                params["timestamp"] = String(Int(item.startedAt.timeIntervalSince1970))
                let json = try await request(params, post: true)
                guard let result = json["scrobbles"] as? [String: Any],
                      let attributes = result["@attr"] as? [String: Any] else {
                    throw failure("Unexpected response. Scrobble kept for retry.")
                }
                let accepted = String(describing: attributes["accepted"] ?? "0") == "1"
                let isActive = item.username.lowercased() == activeAccountID
                let target = isActive ? "" : " to \(item.username)"
                if accepted {
                    status = "Scrobbled \(item.track.title)\(target)."
                } else {
                    let reason = Self.ignoredReason(result["scrobble"])
                    status = "last.fm ignored \(item.track.title)" + (reason.map { ": \($0)" } ?? ".")
                }
                if accepted, isActive { onScrobbled?(item.track) }
                queue.remove(at: index)
                persistQueue()
            } catch {
                let apiError = error as NSError
                if apiError.domain == "LastFM", apiError.code != 0,
                   ![9, 11, 16, 29].contains(apiError.code) {
                    queue.remove(at: index)
                    persistQueue()
                    status = "last.fm rejected \(item.track.title): \(error.localizedDescription)"
                    continue
                }
                if apiError.domain == "LastFM", apiError.code == 9 {
                    skipped.insert(item.username.lowercased())
                    status = "\(error.localizedDescription) Scrobbles for \(item.username) saved; reconnect that account to send them."
                    continue
                }
                status = "\(error.localizedDescription) Scrobble saved; reconnect or use Retry pending."
                return
            }
        }
    }

    /// last.fm explains ignored scrobbles in scrobble.ignoredMessage (code 1: artist ignored,
    /// 2: track ignored, 3: too old, 4: too new, 5: daily limit reached).
    nonisolated static func ignoredReason(_ value: Any?) -> String? {
        let row = value as? [String: Any] ?? (value as? [[String: Any]])?.first
        guard let message = row?["ignoredMessage"] as? [String: Any] else { return nil }
        let text = (message["#text"] as? String)?.trimmingCharacters(in: .whitespaces) ?? ""
        if !text.isEmpty { return text }
        switch count(message["code"]) {
        case 1: return "artist ignored"
        case 2: return "track ignored"
        case 3: return "timestamp too old"
        case 4: return "timestamp too new"
        case 5: return "daily scrobble limit reached"
        default: return nil
        }
    }

    var pendingPlays: [(track: PlayingTrack, startedAt: Date)] {
        queue.filter { $0.username.lowercased() == activeAccountID }.map { ($0.track, $0.startedAt) }
    }

    private func persistQueue() {
        defaults.set(try? JSONEncoder().encode(queue), forKey: "pendingScrobbles")
        updatePendingCount()
    }

    private func updatePendingCount() {
        var saved = Set(accounts.map(\.id))
        if let activeAccountID { saved.insert(activeAccountID) }
        pendingCount = queue.filter { saved.contains($0.username.lowercased()) }.count
    }

    private func metadata(_ track: PlayingTrack) -> [String: String] {
        Self.metadata(
            for: track,
            removeAlbumTypeSuffix: defaults.bool(forKey: DefaultsKey.removeAlbumTypeSuffix),
            removeAppleMusicEdition: defaults.bool(forKey: "removeAppleMusicEdition"),
            usePrimaryArtist: defaults.bool(forKey: DefaultsKey.usePrimaryArtist),
            preservedArtistNames: defaults.string(forKey: "preservedArtistNames") ?? Self.defaultPreservedArtistNames,
            removeFeaturedArtists: defaults.bool(forKey: "removeFeaturedArtists")
        )
    }

    nonisolated static let defaultPreservedArtistNames = "Earth, Wind & Fire"

    nonisolated static func primaryArtist(in artist: String, preservedArtistNames: String = defaultPreservedArtistNames) -> String {
        let protectedNames = preservedArtistNames.components(separatedBy: .newlines)
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
            .sorted { $0.count > $1.count }
        let protectedRange = protectedNames.compactMap { name -> Range<String.Index>? in
            guard let range = artist.range(of: name, options: [.anchored, .caseInsensitive]) else { return nil }
            let remainder = artist[range.upperBound...]
            guard remainder.isEmpty || remainder.hasPrefix(" & ") || remainder.hasPrefix(", ") else { return nil }
            return range
        }.first
        if let protectedRange { return String(artist[protectedRange]) }
        let separators = [artist.range(of: ", "), artist.range(of: " & ")].compactMap { $0 }
        guard let separator = separators.min(by: { $0.lowerBound < $1.lowerBound }) else { return artist }
        return String(artist[..<separator.lowerBound])
    }

    nonisolated static func creditedArtists(in artist: String, preservedArtistNames: String = defaultPreservedArtistNames) -> [String] {
        var names: [String] = []
        var remaining = artist
        while !remaining.isEmpty {
            let first = primaryArtist(in: remaining, preservedArtistNames: preservedArtistNames)
            remaining = String(remaining.dropFirst(first.count))
            if let separator = [" & ", ", "].first(where: remaining.hasPrefix) {
                remaining = String(remaining.dropFirst(separator.count))
            }
            let name = first.trimmingCharacters(in: .whitespaces)
            if !name.isEmpty, !names.contains(where: { $0.caseInsensitiveCompare(name) == .orderedSame }) {
                names.append(name)
            }
        }
        return names
    }

    func scrobbledNames(for track: PlayingTrack) -> (artist: String, title: String, album: String) {
        let params = metadata(track)
        return (params["artist"] ?? track.artist, params["track"] ?? track.title, params["album"] ?? track.album)
    }

    nonisolated static func removingFeaturedArtists(from title: String) -> String {
        let pattern = #"\s*[(\[](?:feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]"#
        let cleaned = title.replacingOccurrences(of: pattern, with: "", options: [.regularExpression, .caseInsensitive])
            .trimmingCharacters(in: .whitespaces)
        return cleaned.isEmpty ? title : cleaned
    }

    static func metadata(
        for track: PlayingTrack,
        removeAlbumTypeSuffix: Bool,
        removeAppleMusicEdition: Bool = false,
        usePrimaryArtist: Bool,
        preservedArtistNames: String = defaultPreservedArtistNames,
        removeFeaturedArtists: Bool = false
    ) -> [String: String] {
        var album = track.album
        if removeAlbumTypeSuffix {
            let editionSuffix = " (Apple Music Edition)"
            if removeAppleMusicEdition, album.hasSuffix(editionSuffix) {
                album.removeLast(editionSuffix.count)
            }
            for suffix in [" - Single", " - EP"] where album.hasSuffix(suffix) {
                album.removeLast(suffix.count)
                break
            }
        }

        let artist = usePrimaryArtist ? primaryArtist(in: track.artist, preservedArtistNames: preservedArtistNames) : track.artist

        let title = removeFeaturedArtists ? Self.removingFeaturedArtists(from: track.title) : track.title
        var params = ["track": title, "artist": artist, "album": album]
        if let duration = track.duration { params["duration"] = String(Int(duration)) }
        return params
    }

    func request(_ input: [String: String], post: Bool = false) async throws -> [String: Any] {
        guard isConfigured else { throw failure("scrap’s API credentials are missing. Restore them to continue.") }
        var params = input
        params["api_key"] = apiKey
        let base = params.sorted { $0.key < $1.key }.map { $0.key + $0.value }.joined() + sharedSecret
        params["api_sig"] = Insecure.MD5.hash(data: Data(base.utf8)).map { String(format: "%02hhx", $0) }.joined()
        params["format"] = "json"
        var components = URLComponents(string: "https://ws.audioscrobbler.com/2.0/")!
        var request: URLRequest
        if post {
            request = URLRequest(url: components.url!)
            request.httpMethod = "POST"
            request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
            request.httpBody = Data(Self.formBody(params).utf8)
        } else {
            components.queryItems = params.map { URLQueryItem(name: $0.key, value: $0.value) }
            request = URLRequest(url: components.url!)
        }
        request.timeoutInterval = 20
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let json = try JSONSerialization.jsonObject(with: data) as? [String: Any] else { throw failure("Invalid last.fm response.") }
        if let code = json["error"] as? Int {
            // Error 9 ("invalid session key") is not cleared here: last.fm keys don't expire, and a
            // one-off error 9 used to silently sign scrap out. Scrobbles stay queued until it recovers.
            if code == 9, input["sk"] == sessionKey { lastFMReachable = false }
            throw NSError(domain: "LastFM", code: code, userInfo: [NSLocalizedDescriptionKey: json["message"] as? String ?? "last.fm error \(code)."] )
        }
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else { throw failure("last.fm request failed.") }
        return json
    }

    static func formBody(_ params: [String: String]) -> String {
        let allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._~")
        return params.sorted { $0.key < $1.key }.map {
            "\($0.key.addingPercentEncoding(withAllowedCharacters: allowed)!)=\($0.value.addingPercentEncoding(withAllowedCharacters: allowed)!)"
        }.joined(separator: "&")
    }

    private func failure(_ message: String) -> NSError {
        NSError(domain: "LastFM", code: 0, userInfo: [NSLocalizedDescriptionKey: message])
    }
}
