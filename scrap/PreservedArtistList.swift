import Foundation
import os

nonisolated enum PreservedArtistList {
    static let remoteURL = URL(string: "https://raw.githubusercontent.com/swagdotsh/scrap/main/scrap/PreservedArtists.txt")!
    static let refreshInterval: TimeInterval = 7 * 24 * 60 * 60
    static let didChange = Notification.Name("PreservedArtistListDidChange")
    static let checkedKey = "preservedArtistListCheckedAt"
    static let updatedKey = "preservedArtistListUpdatedAt"
    private static let etagKey = "preservedArtistListETag"
    private static let state = OSAllocatedUnfairLock<[String]?>(initialState: nil)

    static var names: [String] {
        state.withLock { cached in
            if let cached { return cached }
            let loaded = parse(localText() ?? bundledText() ?? "")
            cached = loaded
            return loaded
        }
    }

    static func parse(_ text: String) -> [String] {
        var seen = Set<String>()
        return text.components(separatedBy: .newlines)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty && !$0.hasPrefix("#") && seen.insert($0.lowercased()).inserted }
    }

    static func customNames(_ text: String) -> [String] {
        text.components(separatedBy: .newlines)
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
    }

    static var lastChecked: Date? { UserDefaults.standard.object(forKey: checkedKey) as? Date }
    static var lastUpdated: Date? { UserDefaults.standard.object(forKey: updatedKey) as? Date }

    @discardableResult
    static func refreshIfNeeded(force: Bool = false, session: URLSession = .shared) async -> Bool {
        if !force, let lastChecked, Date().timeIntervalSince(lastChecked) < refreshInterval { return false }
        var request = URLRequest(url: remoteURL, cachePolicy: .reloadIgnoringLocalCacheData)
        request.timeoutInterval = 15
        if localText() != nil, let etag = UserDefaults.standard.string(forKey: etagKey) {
            request.setValue(etag, forHTTPHeaderField: "If-None-Match")
        }
        guard let (data, response) = try? await session.data(for: request),
              let http = response as? HTTPURLResponse else { return false }
        if http.statusCode == 304 {
            UserDefaults.standard.set(Date(), forKey: checkedKey)
            return false
        }
        guard http.statusCode == 200, let text = String(data: data, encoding: .utf8) else { return false }
        let fetched = parse(text)
        guard !fetched.isEmpty else { return false }
        UserDefaults.standard.set(Date(), forKey: checkedKey)
        UserDefaults.standard.set(http.value(forHTTPHeaderField: "ETag"), forKey: etagKey)
        try? FileManager.default.createDirectory(at: localURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: localURL, options: .atomic)
        guard fetched != names else { return false }
        state.withLock { $0 = fetched }
        UserDefaults.standard.set(Date(), forKey: updatedKey)
        await MainActor.run { NotificationCenter.default.post(name: didChange, object: nil) }
        return true
    }

    private static var localURL: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("scrap", isDirectory: true)
            .appendingPathComponent("PreservedArtists.txt")
    }

    private static func localText() -> String? {
        try? String(contentsOf: localURL, encoding: .utf8)
    }

    private static func bundledText() -> String? {
        Bundle.main.url(forResource: "PreservedArtists", withExtension: "txt")
            .flatMap { try? String(contentsOf: $0, encoding: .utf8) }
    }
}
