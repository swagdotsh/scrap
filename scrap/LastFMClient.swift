import Foundation
import CryptoKit
import AppKit
import Combine
import Network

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
    @Published private(set) var isOnline = true
    private let pathMonitor = NWPathMonitor()
    private var checkingConnection = false
    var connectionHelp: String {
        if !isConfigured { return "Setup needed: last.fm app credentials are missing." }
        if sessionKey == nil { return "Not signed in to last.fm." }
        if !isOnline { return "Offline (No internet connection)" }
        switch lastFMReachable {
        case true: return "Online (Signed in and able to communicate with last.fm)"
        case false: return "Connected to the internet, but unable to communicate with last.fm. Try again later"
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

    private func startNetworkMonitor() {
        pathMonitor.pathUpdateHandler = { @Sendable [weak self] path in
            let online = path.status == .satisfied
            Task { @MainActor in self?.networkChanged(online: online) }
        }
        pathMonitor.start(queue: DispatchQueue(label: "scrap.network"))
    }

    private func networkChanged(online: Bool) {
        guard online != isOnline else { return }
        isOnline = online
        if online { Task { await checkConnection() } }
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
                return "Account saved as \(username). Add the original app credentials to .env and rebuild scrap to resume scrobbling."
            }
            return "Add app credentials to .env and rebuild scrap, then connect last.fm."
        }
        if hasSession, let username { return "Connected as \(username)." }
        return "Connect your last.fm account to start scrobbling."
    }

    @Published var friends: [FriendActivity] = []
    @Published var friendsLoading = false
    @Published var friendsUpdatedAt: Date?
    @Published var friendsError: String?
    var friendsAttemptedAt: Date?
    var friendsOwner: String?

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

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        if let data = defaults.data(forKey: "pendingScrobbles"),
           let saved = try? JSONDecoder().decode([Submission].self, from: data) { queue = saved }
        accounts = Self.loadAccounts()
        if let sessionKey, let username, !accounts.contains(where: { $0.id == username.lowercased() }),
           let merged = Self.adding(LastFMAccount(username: username, sessionKey: sessionKey), to: accounts) {
            accounts = merged
            try? saveAccounts(merged)
        }
        updatePendingCount()
        status = Self.accountStatus(isConfigured: isConfigured, hasSession: sessionKey != nil, username: username)
        startNetworkMonitor()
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
        guard let json = KeychainHelper.load(key: accountsKey),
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
            Task { await retryPending(); await refreshFriends() }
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
                    Task { await retryPending(); await refreshFriends() }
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
        resetAccountState()
        sessionKey = nil
        username = nil
        pendingToken = nil
    }

    private func resetAccountState() {
        lovedTracks = [:]
        lastFMReachable = nil
        friends = []
        friendsOwner = nil
        friendsUpdatedAt = nil
        friendsAttemptedAt = nil
        friendsError = nil
    }

    func beginAuth() async {
        guard isConfigured, !isBusy else { return }
        isBusy = true
        defer { isBusy = false }
        do {
            let json = try await request(["method": "auth.getToken"])
            guard let token = json["token"] as? String else { throw failure("last.fm returned no authorization token.") }
            var url = URLComponents(string: "https://www.last.fm/api/auth/")!
            url.queryItems = [URLQueryItem(name: "api_key", value: apiKey), URLQueryItem(name: "token", value: token)]
            guard NSWorkspace.shared.open(url.url!) else { throw failure("Could not open the authorization page.") }
            pendingToken = token
            status = "Approve scrap in your browser, then click ‘I've approved it’."
        } catch { status = error.localizedDescription }
    }

    func completeAuth() async {
        guard let pendingToken, !isBusy else { return }
        isBusy = true
        defer { isBusy = false }
        do {
            let json = try await request(["method": "auth.getSession", "token": pendingToken])
            guard let session = json["session"] as? [String: Any], let key = session["key"] as? String,
                  let user = session["name"] as? String else { throw failure("last.fm returned no session.") }
            let account = LastFMAccount(username: user, sessionKey: key)
            guard let updated = Self.adding(account, to: accounts) else {
                self.pendingToken = nil
                throw failure("You can save up to \(Self.maxAccounts) last.fm accounts. Remove one in Settings → last.fm Accounts, then add \(user) again.")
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

    private func persistQueue() {
        defaults.set(try? JSONEncoder().encode(queue), forKey: "pendingScrobbles")
        updatePendingCount()
    }

    private func updatePendingCount() {
        var saved = Set(accounts.map(\.id))
        if let activeAccountID { saved.insert(activeAccountID) }
        pendingCount = queue.filter { saved.contains($0.username.lowercased()) }.count
    }

    func metadata(_ track: PlayingTrack) -> [String: String] {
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

    nonisolated static func primaryArtist(in artist: String, preservedArtistNames: String = defaultPreservedArtistNames,
                                          sharedNames: [String] = PreservedArtistList.names) -> String {
        var protectedRange: Range<String.Index>?
        for name in PreservedArtistList.customNames(preservedArtistNames) + sharedNames {
            guard let range = artist.range(of: name, options: [.anchored, .caseInsensitive]) else { continue }
            let remainder = artist[range.upperBound...]
            guard remainder.isEmpty || remainder.hasPrefix(" & ") || remainder.hasPrefix(", ") else { continue }
            if protectedRange.map({ range.upperBound > $0.upperBound }) ?? true { protectedRange = range }
        }
        if let protectedRange { return String(artist[protectedRange]) }
        let separators = [artist.range(of: ", "), artist.range(of: " & ")].compactMap { $0 }
        guard let separator = separators.min(by: { $0.lowerBound < $1.lowerBound }) else { return artist }
        return String(artist[..<separator.lowerBound])
    }

    nonisolated static func creditedArtists(in artist: String, preservedArtistNames: String = defaultPreservedArtistNames,
                                            sharedNames: [String] = PreservedArtistList.names) -> [String] {
        var names: [String] = []
        var remaining = artist
        while !remaining.isEmpty {
            let first = primaryArtist(in: remaining, preservedArtistNames: preservedArtistNames, sharedNames: sharedNames)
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
