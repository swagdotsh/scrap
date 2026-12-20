import SwiftUI

struct ProfileView: View {
    let profile: ListenerProfile?
    @EnvironmentObject private var lastFM: LastFMClient
    @Environment(\.dismiss) private var dismiss
    @AppStorage("profileChartPeriod") private var period = ChartPeriod.week
    @State private var charts: [ChartKind: [ProfileChartEntry]] = [:]
    @State private var error: String?
    @State private var libraryCounts: [ChartKind: Int] = [:]
    @State private var pace: PeriodPace?
    @State private var paceFailed = false

    var body: some View {
        NavigationStack {
            List {
                if let profile {
                    Section {
                        Link(destination: profile.url ?? URL(string: "https://www.last.fm")!) {
                            HStack(spacing: 14) {
                                Avatar(url: profile.avatarURL, size: 64)
                                VStack(alignment: .leading, spacing: 2) {
                                    if profile.realName.isEmpty {
                                        HStack(spacing: 6) {
                                            Text(profile.name).font(.title3.bold()).foregroundStyle(.primary)
                                            if profile.isPro { ProBadge() }
                                        }
                                    } else {
                                        Text(profile.name).font(.title3.bold()).foregroundStyle(.primary)
                                        HStack(spacing: 6) {
                                            Text(profile.realName).foregroundStyle(.secondary)
                                            if profile.isPro { ProBadge() }
                                        }
                                    }
                                    Text("\(profile.playCount.formatted()) scrobbles").font(.subheadline).foregroundStyle(.secondary)
                                    if let registered = profile.registered {
                                        Text("Joined \(registered.formatted(.dateTime.day().month(.abbreviated).year()))")
                                            .font(.subheadline).foregroundStyle(.secondary)
                                    }
                                }
                            }
                        }
                    }

                    Section {
                        libraryRow("Artists", systemImage: "music.mic", kind: .artists)
                        libraryRow("Albums", systemImage: "square.stack", kind: .albums)
                        libraryRow("Tracks", systemImage: "music.note", kind: .tracks)
                    } header: {
                        Text("last.fm and You")
                    } footer: {
                        if let registered = profile.registered {
                            Text("Your overall stats: everything you've listened to since you made your last.fm account in \(registered.formatted(.dateTime.month(.wide).year())).")
                        } else {
                            Text("Your overall stats: everything you've listened to since you made your last.fm account.")
                        }
                    }
                }

                Section {
                    Picker("Period", selection: $period) {
                        ForEach(ChartPeriod.allCases) { Text($0.title).tag($0) }
                    }
                    .pickerStyle(.menu)
                    if let error { Text(error).foregroundStyle(.red) }
                }

                if period.paceComponent != nil {
                    PeriodPaceSection(pace: pace?.period == period ? pace : nil, failed: paceFailed)
                }

                ForEach(ChartKind.allCases, id: \.self) { kind in
                    Section {
                        if let entries = charts[kind] {
                            if entries.isEmpty {
                                Text("Nothing scrobbled in this period.").foregroundStyle(.secondary)
                            }
                            ForEach(Array(entries.enumerated()), id: \.element.id) { index, entry in
                                LinkRow(url: entry.link.url, title: entry.link.name,
                                        subtitle: kind == .artists ? nil : entry.artist,
                                        trailing: "\(entry.count.formatted()) plays") {
                                    HStack(spacing: 10) {
                                        Text("\(index + 1)").font(.footnote.bold()).foregroundStyle(.secondary)
                                            .monospacedDigit().frame(width: 20)
                                        ChartArtwork(kind: kind, entry: entry, size: 44)
                                    }
                                }
                            }
                        } else {
                            ProgressView().frame(maxWidth: .infinity)
                        }
                    } header: {
                        HStack {
                            Text(kind.title)
                            Spacer()
                            if charts[kind]?.isEmpty == false {
                                NavigationLink("Show more") { ChartGalleryView(kind: kind, period: period) }
                                    .font(.subheadline)
                                    .textCase(nil)
                            }
                        }
                    }
                }
            }
            .tint(.primary)
            .navigationTitle("Profile")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarLeading) {
                    NavigationLink { SettingsView() } label: { Image(systemName: "gearshape") }
                        .accessibilityLabel("Settings")
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
            .refreshable {
                async let covers: Void = PreferredCovers.shared.load(lastFM: lastFM, force: true)
                async let charts: Void = load()
                await loadPace()
                await charts
                await covers
            }
            .task(id: "\(lastFM.username ?? "")|\(period)") { await load() }
            .task(id: "\(lastFM.username ?? "")|\(period)|pace") { await loadPace() }
            .task(id: lastFM.username) { await loadLibraryCounts() }
        }
        .listensScanBanner()
        .musicPages()
    }

    private func libraryRow(_ title: String, systemImage: String, kind: ChartKind) -> some View {
        LabeledContent {
            if let count = libraryCounts[kind] {
                Text(count.formatted()).monospacedDigit()
            } else {
                ProgressView()
            }
        } label: {
            Label(title, systemImage: systemImage)
        }
    }

    private func loadPace() async {
        let period = period
        pace = nil
        paceFailed = false
        guard period.paceComponent != nil else { return }
        do {
            let result = try await lastFM.periodPace(period)
            guard !Task.isCancelled, period == self.period else { return }
            pace = result
        } catch {
            guard !Task.isCancelled else { return }
            paceFailed = true
        }
    }

    private func loadLibraryCounts() async {
        let known: [ChartKind: Int?] = [.artists: profile?.artistCount, .albums: profile?.albumCount, .tracks: profile?.trackCount]
        libraryCounts = known.compactMapValues { $0 }
        await withTaskGroup(of: (ChartKind, Int?).self) { group in
            for kind in ChartKind.allCases where libraryCounts[kind] == nil {
                group.addTask { (kind, await lastFM.libraryCount(kind)) }
            }
            for await (kind, count) in group {
                guard !Task.isCancelled else { return }
                libraryCounts[kind] = count ?? 0
            }
        }
    }

    private func load() async {
        charts = [:]
        error = nil
        await withTaskGroup(of: (ChartKind, [ProfileChartEntry]?).self) { group in
            for kind in ChartKind.allCases {
                group.addTask { [period] in (kind, try? await lastFM.profileChart(kind, period: period, limit: 5)) }
            }
            for await (kind, entries) in group {
                guard !Task.isCancelled else { return }
                charts[kind] = entries ?? []
                if entries == nil { error = "Couldn't load some of your charts. Pull down to try again." }
            }
        }
    }
}

/// Small white-on-black "last.fm pro" tag, shown for Pro subscribers.
struct ProBadge: View {
    var body: some View {
        Text("last.fm pro")
            .font(.caption2.weight(.bold))
            .foregroundStyle(.white)
            .padding(.horizontal, 6)
            .padding(.vertical, 2)
            .background(.black, in: Capsule())
            .fixedSize()
            .accessibilityLabel("last.fm Pro member")
    }
}
