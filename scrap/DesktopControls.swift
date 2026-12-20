import AppKit
import ApplicationServices
import Combine
import CoreImage
import SwiftUI

@MainActor
final class DesktopControls: NSObject, NSPopoverDelegate {
    private let model: AppModel
    private let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
    private let popover = NSPopover()
    private var outsideClickMonitor: Any?
    private var localClickMonitor: Any?
    private var menuTrack: PlayingTrack?
    private var menuLoved: Bool?
    private var sharingPicker: NSSharingServicePicker?
    private var mainWindow: NSWindow?
    private let tagController = TagWindowController()
    private var subscriptions = Set<AnyCancellable>()
    private lazy var activeIcon = NSImage(systemSymbolName: "music.note", accessibilityDescription: "scrap, scrobbling")
    private lazy var idleIcon = Self.outlinedSymbol("music.note", accessibilityDescription: "scrap, not scrobbling")

    init(model: AppModel) {
        self.model = model
        super.init()
        updateIcon()
        model.listener.objectWillChange.merge(with: model.client.objectWillChange)
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in self?.updateIcon() }
            .store(in: &subscriptions)
        item.button?.target = self
        item.button?.action = #selector(clicked)
        item.button?.sendAction(on: [.leftMouseUp, .rightMouseUp])
        popover.delegate = self
        popover.behavior = .transient
        let content = NSHostingController(rootView: ContentView(listener: model.listener, engine: model.engine, client: model.client, updateChecker: model.updateChecker, isMenuBar: true))
        content.sizingOptions = []
        content.preferredContentSize = Self.popoverSize
        popover.contentViewController = content
        popover.contentSize = Self.popoverSize
    }

    @objc private func clicked() {
        guard let button = item.button else { return }
        if NSApp.currentEvent?.type == .rightMouseUp || NSApp.currentEvent?.modifierFlags.contains(.control) == true {
            popover.performClose(nil)
            let menu = NSMenu()
            menu.autoenablesItems = false
            add("Open scrap", action: #selector(openScrap), to: menu)
            add(model.client.scrobblingPaused ? "Resume scrobbling" : "Pause scrobbling", action: #selector(toggleScrobbling), to: menu)
            menu.addItem(.separator())
            menuTrack = model.listener.track
            menuLoved = nil
            addInfo("Now playing", to: menu)
            if let track = menuTrack {
                addInfo(track.title, to: menu)
                addInfo(track.album.isEmpty ? track.artist : "\(track.artist) · \(track.album)", to: menu)
            } else {
                addInfo("Nothing playing", to: menu)
            }
            menu.addItem(.separator())
            let loveItem = NSMenuItem(title: "Love track", action: #selector(loveTrack), keyEquivalent: "")
            loveItem.target = self
            loveItem.isEnabled = false
            menu.addItem(loveItem)
            if let track = menuTrack, model.client.canScrobble {
                Task { @MainActor in
                    do {
                        let loved = try await model.client.isLoved(track)
                        guard menuTrack == track else { return }
                        menuLoved = loved
                        loveItem.state = loved ? .on : .off
                        loveItem.isEnabled = true
                    } catch { loveItem.toolTip = "Loved status unavailable" }
                }
            }
            add("Tag…", action: #selector(tagTrack), to: menu, enabled: menuTrack != nil && model.client.canScrobble)
            add("Share track", action: #selector(shareTrack), to: menu, enabled: menuTrack != nil)
            add("View on last.fm", action: #selector(viewTrack), to: menu, enabled: menuTrack != nil)
            menu.addItem(.separator())
            let discordItem = NSMenuItem(title: "Discord Rich Presence", action: #selector(toggleDiscord), keyEquivalent: "")
            discordItem.target = self
            discordItem.state = UserDefaults.standard.bool(forKey: DiscordKey.enabled) ? .on : .off
            menu.addItem(discordItem)
            let safariItem = NSMenuItem(title: "Safari Scrobbling", action: #selector(toggleSafariScrobbling), keyEquivalent: "")
            safariItem.target = self
            safariItem.state = BrowserPlaybackStore.isEnabled() ? .on : .off
            menu.addItem(safariItem)
            let settingsItem = add("Settings…", action: #selector(openSettings), to: menu)
            if #available(macOS 27.0, *) { settingsItem.preferredImageVisibility = .hidden }
            add("Quit scrap", action: #selector(quit), to: menu)
            item.menu = menu
            button.performClick(nil)
            item.menu = nil
        } else if popover.isShown {
            popover.performClose(nil)
        } else {
            popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        }
    }

    private static let popoverSize = NSSize(width: 680, height: 350)

    private func keepPopoverOnScreen() {
        guard let window = popover.contentViewController?.view.window,
              let screen = item.button?.window?.screen ?? window.screen else { return }
        let visible = screen.visibleFrame.insetBy(dx: 6, dy: 0)
        var frame = window.frame
        if frame.maxX > visible.maxX { frame.origin.x -= frame.maxX - visible.maxX }
        if frame.minX < visible.minX { frame.origin.x = visible.minX }
        if frame != window.frame { window.setFrame(frame, display: true) }
    }

    func popoverDidShow(_ notification: Notification) {
        keepPopoverOnScreen()
        outsideClickMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown]) { [weak self] _ in
            self?.popover.performClose(nil)
        }
        localClickMonitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown]) { [weak self] event in
            guard let self else { return event }
            if event.window !== self.popover.contentViewController?.view.window,
               event.window !== self.item.button?.window {
                self.popover.performClose(nil)
            }
            return event
        }
    }

    func popoverDidClose(_ notification: Notification) {
        if let outsideClickMonitor { NSEvent.removeMonitor(outsideClickMonitor) }
        if let localClickMonitor { NSEvent.removeMonitor(localClickMonitor) }
        outsideClickMonitor = nil
        localClickMonitor = nil
    }

    @discardableResult
    private func add(_ title: String, action: Selector, to menu: NSMenu, enabled: Bool = true) -> NSMenuItem {
        let entry = NSMenuItem(title: title, action: action, keyEquivalent: "")
        entry.target = self
        entry.isEnabled = enabled
        menu.addItem(entry)
        return entry
    }

    private func updateIcon() {
        let client = model.client
        let scrobbling = model.listener.isPlaying && model.listener.track != nil && client.canScrobble
            && !client.scrobblingPaused && client.lastFMReachable == true
        let icon = scrobbling ? activeIcon : idleIcon
        if item.button?.image !== icon { item.button?.image = icon }
    }

    static func outlinedSymbol(_ name: String, accessibilityDescription: String) -> NSImage? {
        guard let symbol = NSImage(systemSymbolName: name, accessibilityDescription: accessibilityDescription) else { return nil }
        let scale: CGFloat = 4
        let padding: CGFloat = 1
        let size = NSSize(width: symbol.size.width + padding * 2, height: symbol.size.height + padding * 2)
        guard let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(size.width * scale), pixelsHigh: Int(size.height * scale),
                                            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else { return symbol }
        bitmap.size = size
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
        symbol.draw(in: NSRect(x: padding, y: padding, width: symbol.size.width, height: symbol.size.height))
        NSGraphicsContext.restoreGraphicsState()
        guard let filled = CIImage(bitmapImageRep: bitmap) else { return symbol }
        let eroded = filled.applyingFilter("CIMorphologyMinimum", parameters: [kCIInputRadiusKey: 1.3 * scale])
        let rim = filled.applyingFilter("CISourceOutCompositing", parameters: [kCIInputBackgroundImageKey: eroded])
        guard let cgImage = CIContext().createCGImage(rim, from: filled.extent) else { return symbol }
        let image = NSImage(cgImage: cgImage, size: size)
        image.isTemplate = true
        image.accessibilityDescription = accessibilityDescription
        return image
    }

    private func addInfo(_ title: String, to menu: NSMenu) {
        let entry = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        entry.isEnabled = false
        menu.addItem(entry)
    }

    @objc private func openScrap() {
        showMainWindow()
        NSApp.activate(ignoringOtherApps: true)
    }
    func showMainWindow() {
        popover.performClose(nil)
        if let mainWindow {
            if mainWindow.isMiniaturized { mainWindow.deminiaturize(nil) }
            mainWindow.makeKeyAndOrderFront(nil)
        } else {
            let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 680, height: 350), styleMask: [.titled, .closable, .miniaturizable], backing: .buffered, defer: false)
            window.identifier = NSUserInterfaceItemIdentifier("scrap-main-window")
            window.title = "scrap"
            window.titleVisibility = .hidden
            window.isReleasedWhenClosed = false
            window.contentViewController = NSHostingController(rootView: ContentView(listener: model.listener, engine: model.engine, client: model.client, updateChecker: model.updateChecker))
            window.styleMask.remove(.resizable)
            window.collectionBehavior = [.fullScreenNone]
            window.tabbingMode = .disallowed
            window.standardWindowButton(.zoomButton)?.isEnabled = false
            window.contentMinSize = NSSize(width: 680, height: 350)
            window.contentMaxSize = NSSize(width: 680, height: 350)
            mainWindow = window
            window.center()
            window.makeKeyAndOrderFront(nil)
        }
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc private func tagTrack() {
        guard let track = menuTrack, model.client.canScrobble else { return }
        tagController.show(track: track, client: model.client)
    }

    @objc private func toggleScrobbling() {
        model.engine.suspendTiming()
        model.client.scrobblingPaused.toggle()
        model.listener.refresh()
        if !model.client.scrobblingPaused { Task { await model.client.retryPending() } }
    }
    @objc private func loveTrack() {
        guard let track = menuTrack, let loved = menuLoved else { return }
        Task { await model.client.love(track, loved: !loved) }
    }
    @objc private func viewTrack() {
        guard let track = menuTrack else { return }
        NSWorkspace.shared.open(track.trackURL)
    }
    @objc private func shareTrack() {
        guard let track = menuTrack else { return }
        DispatchQueue.main.async { [weak self] in
            guard let self, let button = self.item.button else { return }
            let picker = NSSharingServicePicker(items: [track.trackURL])
            self.sharingPicker = picker
            picker.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        }
    }
    @objc private func toggleDiscord() {
        UserDefaults.standard.set(!UserDefaults.standard.bool(forKey: DiscordKey.enabled), forKey: DiscordKey.enabled)
    }
    @objc private func toggleSafariScrobbling() {
        SafariExtension.setScrobblingEnabled(!BrowserPlaybackStore.isEnabled())
        model.listener.refresh()
    }
    @objc private func openSettings() {
        PreferencesController.shared.show(client: model.client, updateChecker: model.updateChecker)
    }
    @objc private func quit() { NSApp.terminate(nil) }
}

private enum PreferencesTab: Int {
    case general, accounts, services, safari, discord, updates
}

@MainActor
final class PreferencesController: NSObject, ObservableObject, NSToolbarDelegate {
    static let shared = PreferencesController()
    @Published fileprivate var selectedTab: PreferencesTab = .general
    var discord: DiscordPresence?
    private var window: NSWindow?
    private let tabsIdentifier = NSToolbarItem.Identifier("preferences-tabs")
    private weak var tabsControl: NSSegmentedControl?

    func showSafariScrobbling(client: LastFMClient, updateChecker: UpdateChecker) {
        selectedTab = .safari
        tabsControl?.selectedSegment = PreferencesTab.safari.rawValue
        show(client: client, updateChecker: updateChecker)
    }

    func show(client: LastFMClient, updateChecker: UpdateChecker) {
        if window == nil {
            let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 680, height: 330), styleMask: [.titled, .closable], backing: .buffered, defer: false)
            window.title = "Preferences"
            window.titleVisibility = .hidden
            window.isReleasedWhenClosed = false
            window.contentViewController = NSHostingController(rootView: PreferencesView(client: client, updateChecker: updateChecker, controller: self, discord: discord))
            let toolbar = NSToolbar(identifier: "preferences-toolbar")
            toolbar.delegate = self
            toolbar.displayMode = .iconOnly
            window.toolbar = toolbar
            window.toolbarStyle = .unified
            window.center()
            self.window = window
        }
        window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func toolbarAllowedItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [tabsIdentifier]
    }

    func toolbarDefaultItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [tabsIdentifier]
    }

    func toolbar(_ toolbar: NSToolbar, itemForItemIdentifier identifier: NSToolbarItem.Identifier, willBeInsertedIntoToolbar flag: Bool) -> NSToolbarItem? {
        guard identifier == tabsIdentifier else { return nil }
        let control = NSSegmentedControl(labels: ["General", "last.fm Accounts", "Services", "Safari Scrobbling", "Discord", "Updates"], trackingMode: .selectOne, target: self, action: #selector(selectTab(_:)))
        control.selectedSegment = selectedTab.rawValue
        control.sizeToFit()
        tabsControl = control
        let item = NSToolbarItem(itemIdentifier: identifier)
        item.view = control
        item.label = "Preferences sections"
        return item
    }

    @objc private func selectTab(_ sender: NSSegmentedControl) {
        guard let tab = PreferencesTab(rawValue: sender.selectedSegment) else { return }
        selectedTab = tab
    }

    static func applyDockPreference() {
        let visible = UserDefaults.standard.object(forKey: "showInDock") as? Bool ?? true
        NSApp.setActivationPolicy(visible ? .regular : .accessory)
    }
}

private struct PreferencesView: View {
    @ObservedObject var client: LastFMClient
    @ObservedObject var updateChecker: UpdateChecker
    @ObservedObject var controller: PreferencesController
    let discord: DiscordPresence?
    @StateObject private var loginItem = LoginItemSettings()
    @AppStorage("animatedAlbumCovers") private var animatedAlbumCovers = true
    @AppStorage("prioritizeAnimatedCovers") private var prioritizeAnimatedCovers = false
    @AppStorage("lastFMNowPlayingArtwork") private var lastFMNowPlayingArtwork = false
    @AppStorage("tiltArtwork") private var tiltArtwork = true
    @ObservedObject private var power = PowerConditions.shared
    @AppStorage("appAppearance") private var appearance = AppAppearance.system.rawValue
    @AppStorage("menuBarBackgroundOpacity") private var menuBarBackgroundOpacity = 0.95
    @AppStorage("showInDock") private var showInDock = true
    @AppStorage("removeAlbumTypeSuffix") private var removeAlbumTypeSuffix = false
    @AppStorage("removeAppleMusicEdition") private var removeAppleMusicEdition = false
    @AppStorage("usePrimaryArtist") private var usePrimaryArtist = false
    @AppStorage("removeFeaturedArtists") private var removeFeaturedArtists = false
    @AppStorage("preservedArtistNames") private var preservedArtistNames = LastFMClient.defaultPreservedArtistNames
    @State private var checkingSharedList = false
    @State private var sharedListRevision = 0

    private var sharedListSummary: String {
        _ = sharedListRevision
        let count = PreservedArtistList.names.count
        let checked = PreservedArtistList.lastChecked.map { "Last checked \($0.formatted(.relative(presentation: .named)))." } ?? "Not checked yet."
        return "scrap also keeps \(count) well-known bands and duos whole, like Earth, Wind & Fire and Tyler, The Creator. This list is checked for changes on GitHub once a week and saved on your Mac for offline use. \(checked)"
    }
    @AppStorage("scrobbleAppleMusic") private var scrobbleAppleMusic = true
    @AppStorage("loveAppleMusicFavorites") private var loveAppleMusicFavorites = false
    @AppStorage("scrobbleSpotify") private var scrobbleSpotify = false
    @AppStorage("scrobbleUntitled") private var scrobbleUntitled = false
    @AppStorage("notifyMilestones") private var notifyMilestones = true
    @AppStorage("notifyNewArtists") private var notifyNewArtists = true
    @AppStorage("notifyWeeklyReport") private var notifyWeeklyReport = true
    @AppStorage("notifyListensRefresh") private var notifyListensRefresh = true
    @ObservedObject private var listens = YourListens.shared
    @State private var accountProfile: ListenerProfile?
    @State private var showDeleteConfirmation = false
    @State private var accountToRemove: LastFMAccount?
    @State private var showUntitledAccessibilityAlert = false

    var body: some View {
        Group {
            switch controller.selectedTab {
            case .general: generalTab
            case .accounts: accountsTab
            case .services: servicesTab
            case .safari: SafariScrobblingSettingsView()
            case .discord:
                if let discord { DiscordSettingsView(presence: discord) }
            case .updates: updatesTab
            }
        }
        .frame(width: 680, height: 330)
        .listensScanBanner()
    }

    private var generalTab: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                Toggle("Show scrap in the Dock", isOn: $showInDock)
                    .onChange(of: showInDock) { _, _ in PreferencesController.applyDockPreference() }
                Toggle("Open scrap on logon", isOn: Binding(get: { loginItem.isEnabled }, set: { loginItem.setEnabled($0) }))
                if loginItem.needsApproval {
                    HStack {
                        Text("Allow scrap in macOS Login Items to finish enabling this.").font(.caption)
                        Button("Open Login Items") { loginItem.openSettings() }
                    }
                }
                if let error = loginItem.error { Text(error).font(.caption).foregroundStyle(.red) }
                Toggle("Animated covers in Now Playing", isOn: $animatedAlbumCovers)
                if animatedAlbumCovers {
                    Toggle("Prioritize fetching animated covers", isOn: $prioritizeAnimatedCovers)
                        .padding(.leading, 20)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("Tilt artwork", isOn: $tiltArtwork)
                        .disabled(power.isLowPowerMode)
                    Text(power.isLowPowerMode ? "Unavailable in Low Power Mode." : "Album covers and artist photos on artist, album and song pages turn in 3D toward your pointer.")
                        .font(.caption).foregroundStyle(.secondary)
                }
                Toggle("last.fm artwork in Now Playing", isOn: $lastFMNowPlayingArtwork)
                    .help("Shows the album cover from last.fm instead of the one from Apple Music or your browser. Falls back to that one when last.fm doesn't have a cover.")
                Picker("Appearance", selection: $appearance) {
                    ForEach(AppAppearance.allCases, id: \.rawValue) { Text($0.rawValue).tag($0.rawValue) }
                }
                .onChange(of: appearance) { _, _ in AppAppearance.applySaved() }
                HStack {
                    Text("Menu bar background")
                    Slider(value: $menuBarBackgroundOpacity, in: 0.5...1)
                    Text(menuBarBackgroundOpacity, format: .percent.precision(.fractionLength(0)))
                        .monospacedDigit().frame(width: 40)
                }
                .help("Higher opacity improves text readability. 100% gives a solid background.")
                Divider()
                Text("Notifications").font(.headline)
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("Milestones", isOn: $notifyMilestones)
                    Text("Every \(Notifier.milestoneStep.formatted()) scrobbles.").font(.caption).foregroundStyle(.secondary)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("New artist discovered", isOn: $notifyNewArtists)
                    Text("When you scrobble an artist for the first time.").font(.caption).foregroundStyle(.secondary)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("Reports", isOn: $notifyWeeklyReport)
                        .onChange(of: notifyWeeklyReport) { _, _ in Task { await Notifier.scheduleWeeklyReports() } }
                    Text(Notifier.reportTimeDescription).font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .onChange(of: notifyMilestones || notifyNewArtists || notifyWeeklyReport) { _, anyOn in
                    if anyOn { Task { await Notifier.requestAuthorization() } }
                }
                Divider()
                Text("Your listens").font(.headline)
                VStack(alignment: .leading, spacing: 5) {
                    let index = listens.index(for: client.username)
                    HStack {
                        Button(listens.isScanning ? "Scanning…" : index == nil ? "Scan library" : "Rescan library") {
                            listens.scan(lastFM: client)
                        }
                        .disabled(listens.isScanning || client.username == nil)
                        if let index {
                            Text("Last scanned \(index.scannedAt.formatted(date: .abbreviated, time: .shortened))")
                                .font(.caption).foregroundStyle(.secondary)
                        }
                    }
                    Text("Looks through your last.fm library to count every play that features an artist, like “A & B” or “(feat. B)”, plus albums Apple Music credits to several artists and songs scrobbled with or without “(feat. …)”. Shows up on artist, album and song pages.")
                        .font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("Refresh reminders", isOn: $notifyListensRefresh)
                        .onChange(of: notifyListensRefresh) { _, on in
                            Task {
                                if on { await Notifier.requestAuthorization() }
                                await YourListens.scheduleReminder(username: client.username)
                            }
                        }
                    Text("Reminds you to rescan every 2 weeks.").font(.caption).foregroundStyle(.secondary)
                }
                Divider()
                Toggle("Love favorited songs (Apple Music)", isOn: $loveAppleMusicFavorites)
                    .help("Love the current Apple Music song on last.fm when it is favorited in Music.")
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("Remove “- Single” and “- EP” from album names", isOn: $removeAlbumTypeSuffix)
                    Text("Example: bfo2\nSummrs - What We Have - EP (scrobbling as What We Have)")
                        .font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if removeAlbumTypeSuffix {
                    VStack(alignment: .leading, spacing: 5) {
                        Toggle("Include (Apple Music Edition)", isOn: $removeAppleMusicEdition)
                        Text("Example: Out\nSoFaygo - Pink Heartz (Apple Music Edition) (scrobbling as Pink Heartz)")
                            .font(.caption).foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .padding(.leading, 20)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("Remove “(feat.)” and “(with)” from song titles", isOn: $removeFeaturedArtists)
                    Text("Example: Wants and Needs (feat. Lil Baby) (scrobbling as Wants and Needs)\nDrake - Scary Hours 2")
                        .font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Toggle("Use only the first artist before “&”", isOn: $usePrimaryArtist)
                    Text("Example: Hours In Silence\nDrake & 21 Savage (scrobbling as Drake) - Her Loss")
                        .font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Text("Your own artist names to keep intact").font(.subheadline)
                    TextEditor(text: $preservedArtistNames)
                        .font(.body)
                        .frame(height: 70)
                        .border(Color.secondary.opacity(0.3))
                        .accessibilityLabel("Your own artist names to keep intact")
                    Text("One artist per line. These names stay whole even when they contain commas or &, so they're scrobbled as one artist and don't get separate artist tabs.")
                        .font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Text(sharedListSummary)
                        .font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    HStack(spacing: 10) {
                        Button(checkingSharedList ? "Checking…" : "Check for updates now") {
                            checkingSharedList = true
                            Task {
                                await PreservedArtistList.refreshIfNeeded(force: true)
                                sharedListRevision += 1
                                checkingSharedList = false
                            }
                        }
                        .disabled(checkingSharedList)
                        Link("View the list", destination: URL(string: "https://github.com/swagdotsh/scrap/blob/main/scrap/PreservedArtists.txt")!)
                    }
                    .font(.caption)
                }
                .onReceive(NotificationCenter.default.publisher(for: PreservedArtistList.didChange)) { _ in sharedListRevision += 1 }
                Divider()
                VStack(alignment: .leading, spacing: 8) {
                    Text("Support development").font(.headline)
                    Text("scrap is free. If you enjoy it, you can buy me a coffee.")
                        .font(.caption).foregroundStyle(.secondary)
                    Link(destination: URL(string: "https://ko-fi.com/zekkie")!) {
                        Image("KofiButton")
                            .resizable()
                            .interpolation(.high)
                            .scaledToFit()
                            .frame(height: 36)
                    }
                    .accessibilityLabel("Buy me a coffee on Ko-fi")
                    .buttonStyle(.plain)
                    .help("Open ko-fi.com/zekkie")
                }
                Spacer()
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(16)
        }
        .onAppear { loginItem.refresh() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in loginItem.refresh() }
    }

    private var accountsTab: some View {
        HStack(alignment: .top, spacing: 16) {
            accountList
            Divider()
            activeAccountDetails
        }
        .padding(16)
        .task(id: client.username) { await refreshProfile() }
        .confirmationDialog("Remove all saved last.fm accounts?", isPresented: $showDeleteConfirmation) {
            Button("Remove All from Keychain", role: .destructive) { client.removeAllAccounts() }
        } message: {
            Text("This removes every saved session key and username from your Mac's Keychain and signs you out of scrap.")
        }
        .confirmationDialog("Remove \(accountToRemove?.username ?? "this account") from scrap?",
                            isPresented: Binding(get: { accountToRemove != nil }, set: { if !$0 { accountToRemove = nil } })) {
            Button("Remove", role: .destructive) {
                if let accountToRemove { client.removeAccount(accountToRemove.id) }
                accountToRemove = nil
            }
        } message: {
            Text("Its session key is removed from your Mac's Keychain. You can add it again later.")
        }
    }

    private var accountList: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("Accounts").font(.headline)
                Spacer()
                Text("\(client.accounts.count) of \(LastFMClient.maxAccounts)")
                    .font(.caption).foregroundStyle(.secondary)
            }
            if client.accounts.isEmpty {
                Text("No accounts saved yet.").font(.callout).foregroundStyle(.secondary)
            }
            ForEach(client.accounts) { account in
                let isActive = account.id == client.activeAccountID
                HStack(spacing: 8) {
                    Button { client.switchAccount(to: account.id) } label: {
                        HStack(spacing: 8) {
                            Image(systemName: isActive ? "checkmark.circle.fill" : "circle")
                                .foregroundStyle(isActive ? Color.accentColor : .secondary)
                            Text(account.username).lineLimit(1).truncationMode(.middle)
                            Spacer(minLength: 0)
                        }
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .disabled(client.isBusy)
                    .help(isActive ? "Scrobbling to \(account.username)" : "Switch to \(account.username)")
                    .accessibilityLabel(isActive ? "\(account.username), active account" : "Switch to \(account.username)")
                    Button { accountToRemove = account } label: { Image(systemName: "minus.circle") }
                        .buttonStyle(.borderless)
                        .disabled(client.isBusy)
                        .help("Remove \(account.username)")
                        .accessibilityLabel("Remove \(account.username)")
                }
                .padding(.vertical, 3).padding(.horizontal, 6)
                .background(isActive ? AnyShapeStyle(.quaternary) : AnyShapeStyle(.clear), in: RoundedRectangle(cornerRadius: 6))
            }
            Button("Add Account…") { Task { await client.beginAuth() } }
                .disabled(!client.isConfigured || !client.canAddAccount || client.isBusy)
            Text(client.canAddAccount
                 ? "To add another account, sign in to it on last.fm in your browser first. scrap scrobbles to the selected account."
                 : "You've saved \(LastFMClient.maxAccounts) accounts, the most scrap can hold. Remove one to add another.")
                .font(.caption).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .frame(width: 230)
    }

    private var activeAccountDetails: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 14) {
                AsyncImage(url: accountProfile?.avatarURL) { image in
                    image.resizable().scaledToFill()
                } placeholder: {
                    Image(systemName: "person.crop.circle.fill")
                        .resizable().foregroundStyle(.secondary)
                }
                .frame(width: 56, height: 56)
                .clipShape(RoundedRectangle(cornerRadius: 8))
                VStack(alignment: .leading, spacing: 4) {
                    Text(client.username ?? "No last.fm account connected")
                        .font(.headline)
                    Text(client.connectionHelp)
                        .font(.caption).foregroundStyle(.secondary)
                        .lineLimit(2)
                }
            }
            HStack {
                Button(client.sessionKey == nil ? "Connect last.fm" : "Reconnect last.fm") {
                    Task { await client.beginAuth() }
                }
                .disabled(!client.isConfigured || client.isBusy || client.isSending)
                if client.pendingToken != nil {
                    Button("I've approved it") { Task { await client.completeAuth() } }
                        .disabled(client.isBusy)
                }
                Button("Refresh Profile") { Task { await refreshProfile() } }
                    .disabled(client.username == nil || client.isBusy)
            }
            Divider()
            HStack {
                Button("Sign Out") { client.signOut() }
                    .disabled(client.username == nil || client.isBusy)
                    .help("Remove this account from scrap. Another saved account becomes active.")
                Button("Remove All Accounts…") { showDeleteConfirmation = true }
                    .disabled((client.accounts.isEmpty && client.sessionKey == nil && client.username == nil) || client.isBusy)
            }
            Text(client.status).font(.caption).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var servicesTab: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Scrobble music from...")
                .font(.headline)
            Toggle("Apple Music", isOn: $scrobbleAppleMusic)
            Toggle("Spotify", isOn: $scrobbleSpotify)
            HStack(spacing: 8) {
                Toggle("[untitled]", isOn: $scrobbleUntitled)
                    .fixedSize(horizontal: true, vertical: false)
                    .onChange(of: scrobbleUntitled) { _, enabled in
                        if enabled && !UntitledPlaybackReader.requestAccess() { showUntitledAccessibilityAlert = true }
                    }
                Text("Experimental")
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 3)
                    .background(.quaternary, in: Capsule())
            }
            Text("[untitled] needs Accessibility access. Project names are used as album names.")
                .font(.caption).foregroundStyle(.secondary)
            if scrobbleUntitled { UntitledStatusView() }
            Text("If Spotify is already connected to last.fm, enabling it here may create duplicate scrobbles.")
                .font(.caption).foregroundStyle(.secondary)
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(16)
        .alert("Allow Accessibility for [untitled]", isPresented: $showUntitledAccessibilityAlert) {
            Button("Open Accessibility Settings") {
                if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
                    NSWorkspace.shared.open(url)
                }
            }
            Button("Later", role: .cancel) { }
        } message: {
            Text("scrap needs Accessibility access to read [untitled] playback. In System Settings, add & turn on scrap under Privacy & Security -> Device Control and Data Access. If scrap is already listed and switched on, remove it with − and add it again: macOS forgets the permission when scrap is updated.")
        }
    }

    private var updatesTab: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                Text("Version \(updateChecker.currentVersion)")
                Spacer()
                Button("Check for Updates…") { updateChecker.checkForUpdates() }
                    .disabled(!updateChecker.canCheckForUpdates)
            }
            Toggle("Automatically check for updates", isOn: Binding(
                get: { updateChecker.automaticallyChecksForUpdates },
                set: { updateChecker.setAutomaticChecks($0) }
            ))
            Toggle("Automatically download and install updates", isOn: Binding(
                get: { updateChecker.automaticallyDownloadsUpdates },
                set: { updateChecker.setAutomaticDownloads($0) }
            ))
            .disabled(!updateChecker.automaticallyChecksForUpdates)
            Text("scrap checks daily. Updates can be downloaded and installed here without visiting GitHub. With automatic installation enabled, updates install when you quit; scrap may also offer to restart to finish an update.")
                .font(.caption)
                .foregroundStyle(.secondary)
            if let date = updateChecker.lastCheckDate {
                Text("Last checked: \(date.formatted(date: .abbreviated, time: .shortened))")
                    .font(.caption).foregroundStyle(.secondary)
            }
            if !updateChecker.status.isEmpty {
                Text(updateChecker.status).font(.caption).foregroundStyle(.red)
            }
            Spacer()
        }
        .padding(16)
    }

    private func refreshProfile() async {
        guard let username = client.username else { accountProfile = nil; return }
        let profile = try? await client.profile()
        guard !Task.isCancelled, client.username == username else { return }
        accountProfile = profile
    }
}

private struct UntitledStatusView: View {
    @State private var status: UntitledPlaybackReader.Status?
    @State private var copied = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Circle().fill(color).frame(width: 7, height: 7)
                Text(message).font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                if status == .needsAccess {
                    Button("Add scrap in Settings…") { UntitledPlaybackReader.openAccessSettings() }
                }
                Button(copied ? "Copied" : "Copy Diagnostics") {
                    Task {
                        let text = await UntitledPlaybackReader.diagnostics()
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(text, forType: .string)
                        copied = true
                    }
                }
            }
            .controlSize(.small)
        }
        .padding(.leading, 20)
        .task {
            while !Task.isCancelled {
                status = UntitledPlaybackReader.status()
                try? await Task.sleep(for: .seconds(2))
            }
        }
    }

    private var message: String {
        switch status {
        case nil: "Checking [untitled]…"
        case .needsAccess: "scrap doesn't have Accessibility access. Click Add scrap in Settings…, then drag scrap from the Finder window into the list and switch it on. If scrap is already listed, remove it with − first: macOS forgets the permission when scrap is updated."
        case .notRunning: "Open [untitled] to scrobble it."
        case .noPlayer: "[untitled] is open, but scrap can't find what's playing. Play something, or copy the diagnostics and include them in an issue."
        case .reading(let track, let isPlaying): "\(isPlaying ? "Reading" : "Paused"): \(track.title) – \(track.artist)"
        }
    }

    private var color: Color {
        switch status {
        case .reading: .green
        case .notRunning, nil: .secondary
        case .noPlayer: .orange
        case .needsAccess: .red
        }
    }
}
