import SwiftUI
import Combine

@MainActor
final class AppModel: ObservableObject {
    let listener = NowPlayingListener()
    let engine = ScrobbleEngine()
    let client = LastFMClient()
    let updateChecker = UpdateChecker()
    lazy var desktop = DesktopControls(model: self)
    lazy var notifier = Notifier(lastFM: client)
    lazy var discord = DiscordPresence(client: client)
    private var friendsTimer: Timer?
    private var notifierTimer: Timer?
    private var subscriptions = Set<AnyCancellable>()

    init() {
        engine.onNowPlaying = { [weak self] in self?.client.updateNowPlaying($0) }
        engine.onScrobble = { [weak self] in self?.client.scrobble($0, startedAt: $1) }
        listener.onAppleMusicFavorite = { [weak self] track in
            self?.client.loveAppleMusicFavorite(track)
        }
        listener.onUpdate = { [weak self] track, playing, restarted in
            guard let self else { return }
            self.engine.update(track: self.client.canScrobble ? track : nil, isPlaying: playing && !self.client.scrobblingPaused, restarted: restarted)
            self.discord.update(track: track, source: self.listener.source, isPlaying: playing,
                                position: self.listener.position, trackID: self.listener.trackID)
        }
        client.$sessionKey.dropFirst().sink { [weak self] _ in
            Task { @MainActor in
                self?.listener.refresh()
                await self?.client.checkConnection()
            }
        }.store(in: &subscriptions)
        client.onScrobbled = { [weak self] in
            self?.notifier.didScrobble($0)
            WidgetSync.reload()
        }
        client.$username.removeDuplicates().sink { WidgetSync.update(username: $0) }.store(in: &subscriptions)
        notifier.onOpenPage = { [weak self] page in
            UserDefaults.standard.set(page, forKey: "selectedPage")
            self?.desktop.showMainWindow()
        }
        PreferencesController.shared.discord = discord
        listener.start()
        Task.detached(priority: .utility) {
            while !Task.isCancelled {
                await PreservedArtistList.refreshIfNeeded()
                try? await Task.sleep(for: .seconds(6 * 60 * 60))
            }
        }
        Task { await client.checkConnection(); await client.retryPending(); await client.refreshFriends() }
        Task { [notifier] in
            await Notifier.requestAuthorization()
            await notifier.refresh()
        }
        notifierTimer = Timer.scheduledTimer(withTimeInterval: 3600, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in await self?.notifier.refresh() }
        }
        friendsTimer = Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in await self?.client.checkConnection(); await self?.client.refreshFriends() }
        }
    }
}

@main
struct scrapApp: App {
    @NSApplicationDelegateAdaptor(ScrapAppDelegate.self) private var appDelegate
    private var model: AppModel { appDelegate.model }

    var body: some Scene {
        Settings { EmptyView() }
        .commands {
            CommandGroup(replacing: .appSettings) {
                Button("Preferences…") { PreferencesController.shared.show(client: model.client, updateChecker: model.updateChecker) }
                    .keyboardShortcut(",", modifiers: .command)
            }
            CommandGroup(replacing: .help) {
                Link("scrap website", destination: URL(string: "https://scrap.swagrelated.com")!)
                Link("GitHub repository", destination: URL(string: "https://github.com/swagdotsh/scrap")!)
                Link("Report an issue", destination: URL(string: "https://github.com/swagdotsh/scrap/issues/new/choose")!)
                Divider()
                Button("Show Crash Reports") { CrashReporter.revealReports() }
            }
        }

    }
}

@MainActor
final class ScrapAppDelegate: NSObject, NSApplicationDelegate {
    lazy var model = AppModel()

    func applicationWillFinishLaunching(_ notification: Notification) {
        CrashReporter.start()
        NSWindow.allowsAutomaticWindowTabbing = false
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        _ = model.desktop
        PreferencesController.applyDockPreference()
        AppAppearance.applySaved()
        model.updateChecker.start()
        let loginLaunch = NSAppleEventManager.shared().currentAppleEvent?
            .paramDescriptor(forKeyword: keyAELaunchedAsLogInItem) != nil
        if !loginLaunch { model.desktop.showMainWindow() }
        if let report = CrashReporter.previousReport {
            DispatchQueue.main.async { CrashReportWindow.shared.show(report) }
        }
        DispatchQueue.main.async { UntitledAccessNotice.checkAfterLaunch() }
        #if DEBUG
        Self.triggerTestCrash(ProcessInfo.processInfo.environment["SCRAP_TEST_CRASH"])
        #endif
        DispatchQueue.main.async {
            guard let menu = NSApplication.shared.mainMenu else { return }
            NSApp.windowsMenu = nil
            for title in ["File", "Edit", "View", "Window"] {
                if let item = menu.items.first(where: { $0.title == title }) {
                    menu.removeItem(item)
                }
            }
            let windowMenu = NSMenu(title: "Window")
            windowMenu.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
            windowMenu.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
            let windowItem = NSMenuItem(title: "Window", action: nil, keyEquivalent: "")
            windowItem.submenu = windowMenu
            let helpIndex = menu.items.firstIndex(where: { $0.submenu === NSApp.helpMenu }) ?? menu.items.count
            menu.insertItem(windowItem, at: helpIndex)
            if let appMenu = menu.items.first?.submenu,
               let servicesItem = appMenu.items.first(where: { $0.title == "Services" }) {
                appMenu.removeItem(servicesItem)
            }
        }
    }

    #if DEBUG
    private static func triggerTestCrash(_ kind: String?) {
        guard let kind else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 3) {
            switch kind {
            case "exception":
                NSException(name: .invalidArgumentException, reason: "scrap test crash", userInfo: nil).raise()
            case "memory":
                let pointer = UnsafeMutablePointer<Int>(bitPattern: 0x10)!
                pointer.pointee = 1
            default:
                let missing: Int? = Int("not a number \(kind)")
                _ = missing!
            }
        }
    }
    #endif

    func application(_ application: NSApplication, open urls: [URL]) {
        for url in urls where url.scheme == "scrap" && url.host == "settings" {
            if url.path == "/safari-scrobbling" {
                PreferencesController.shared.showSafariScrobbling(client: model.client, updateChecker: model.updateChecker)
            } else {
                PreferencesController.shared.show(client: model.client, updateChecker: model.updateChecker)
            }
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        model.desktop.showMainWindow()
        return false
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }
}
