import AppKit
import SafariServices

final class SafariWebExtensionHandler: NSObject, NSExtensionRequestHandling {
    func beginRequest(with context: NSExtensionContext) {
        let item = context.inputItems.first as? NSExtensionItem
        let message = item?.userInfo?[SFExtensionMessageKey] as? [String: Any] ?? [:]
        switch message["type"] as? String {
        case "playback":
            let entries = message["playbacks"] as? [[String: Any]] ?? []
            BrowserPlaybackStore.save(entries.compactMap(BrowserPlayback.init(message:)))
        case "openSettings":
            if let url = URL(string: "scrap://settings/safari-scrobbling") { NSWorkspace.shared.open(url) }
        case "setEnabled":
            if let enabled = message["enabled"] as? Bool { BrowserPlaybackStore.setEnabled(enabled) }
        default:
            break
        }
        let response = NSExtensionItem()
        response.userInfo = [SFExtensionMessageKey: state()]
        context.completeRequest(returningItems: [response], completionHandler: nil)
    }

    private func state() -> [String: Any] {
        let playbacks = BrowserPlaybackStore.load().map { playback -> [String: Any] in
            ["service": playback.service, "title": playback.title, "artist": playback.artist,
             "album": playback.album, "isPlaying": playback.isPlaying, "isMusic": playback.isMusic != false]
        }
        return ["enabled": BrowserPlaybackStore.isEnabled(), "playbacks": playbacks]
    }
}
