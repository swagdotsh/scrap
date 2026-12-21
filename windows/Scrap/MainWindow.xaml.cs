using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Net;
using System.Text.RegularExpressions;
using Windows.System;
using Windows.ApplicationModel.DataTransfer;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net.Http.Json;

namespace Scrap;

public sealed partial class MainWindow : Window
{
    private readonly LastFmClient client = new();
    private readonly MediaListener listener = new();
    private readonly ScrobbleEngine engine = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private bool checkingForUpdate;
    private readonly DispatcherTimer friendsTimer = new() { Interval = TimeSpan.FromHours(1) };
    private readonly DispatcherTimer recentTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer notifierTimer = new() { Interval = TimeSpan.FromHours(1) };
    private readonly DispatcherTimer reportTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private Notifier? notifier;
    private string page = "playing";
    private bool ready, ticking, actionBusy, closed, quitting;
    private TrayIcon? tray;
    private StartupSetting? startup;
    private bool startupEnabled;
    private int revision;
    private DateTimeOffset lastRetry = DateTimeOffset.MinValue;
    private PlayingTrack? current;
    private bool deviceIsPlaying;
    private string? accountInfoOwner;
    private bool animatedCovers = true, preferAnimatedCovers;
    private MetadataCleanup cleanup = MetadataCleanup.Defaults;
    private readonly bool backgroundLaunch = Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));

    public MainWindow(string? initialPage = null, CrashReport? crash = null)
    {
        InitializeComponent();
        pendingCrash = crash;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Scrap.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(920, 650));
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        SystemBackdrop = new MicaBackdrop();
        InstalledVersion.Text = "scrap " + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.9.0");
        engine.Scrobble += client.Enqueue;
        engine.NowPlaying += track => _ = RunAsync(() => client.NowPlayingAsync(track));
        client.AccountChanged += () =>
        {
            engine.Reset(); revision++;
            remote = null; lastRemoteCheck = DateTimeOffset.MinValue; lastConnectionCheck = DateTimeOffset.MinValue;
            if (ready) DispatcherQueue.TryEnqueue(() =>
            {
                shown = null; ClearDetails(); UpdateStatus(); UpdateConnection();
                RenderListensSettings(); RefreshPreferredCovers();
                if (page == "playing") _ = RunAsync(LoadPageAsync);
                else if (page == "settings") SettingsTabChanged(SettingsTabs, null!);
            });
        };
        try
        {
            client.Initialize();
            notifier = new Notifier(client);
            notifier.OpenPage += target => DispatcherQueue.TryEnqueue(() => { RestoreFromTray(); SelectPage(target); });
            client.Scrobbled += track => notifier.DidScrobble(track);
            MilestonesCheck.IsChecked = notifier.Milestones;
            NewArtistsCheck.IsChecked = notifier.NewArtists;
            WeeklyReportCheck.IsChecked = notifier.WeeklyReports;
            MilestonesNote.Text = $"Every {Notifier.MilestoneStep:N0} scrobbles.";
            WeeklyReportNote.Text = ReportSchedule.Description(DateTimeOffset.UtcNow, TimeZoneInfo.Local);
            chartPeriod = ChartPeriod.From(LocalStore.Load<string?>("profile-chart-period.json", null));
            reportKind = LocalStore.Load("report-kind.json", ReportKind.Week);
            cleanup = LocalStore.Load("metadata-cleanup.json", MetadataCleanup.Defaults);
            listener.Cleanup = cleanup;
            ScrobblingSwitch.IsOn = LocalStore.Load("scrobbling-enabled.json", true);
            client.Paused = !ScrobblingSwitch.IsOn;
            FirstArtistCheck.IsChecked = cleanup.FirstArtistOnly;
            AlbumSuffixCheck.IsChecked = cleanup.RemoveAlbumSuffixes;
            AppleMusicEditionCheck.IsChecked = cleanup.RemoveAppleMusicEdition;
            AppleMusicEditionCheck.Visibility = cleanup.RemoveAlbumSuffixes ? Visibility.Visible : Visibility.Collapsed;
            FeaturedArtistsCheck.IsChecked = cleanup.RemoveFeaturedArtists;
            animatedCovers = LocalStore.Load("animated-album-covers.json", true);
            preferAnimatedCovers = LocalStore.Load("prefer-animated-covers.json", false);
            AnimatedCoversCheck.IsChecked = animatedCovers;
            PreferAnimatedCoversCheck.IsChecked = preferAnimatedCovers;
            PreferAnimatedCoversCheck.IsEnabled = animatedCovers;
            PreservedArtistsBox.Text = string.Join(Environment.NewLine, cleanup.ArtistsToPreserve);
            ThemeChoice.SelectedIndex = LocalStore.Load("theme.json", "System") switch { "Light" => 1, "Dark" => 2, _ => 0 };
            DailyUpdateCheck.IsChecked = LocalStore.Load("daily-update-check.json", true);
            AutoInstallUpdates.IsChecked = LocalStore.Load("auto-install-updates.json", false);
            ApplyTheme();
            RefreshCleanupPreview();
            LoadServices();
        }
        catch (Exception e) { ShowError(e); }
        artistImages = new ArtistImages(AppConfiguration.Load()) { Credits = name => MetadataCleanup.CreditedArtists(name, cleanup.ArtistsToPreserve) };
        pageData = new MusicPageData(Request, () => client.Connected ? client.Username : null);
        try { InitializeListens(); } catch (Exception e) { ShowError(e); }
        try { KofiImage.Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "KofiButton.png"))); } catch { }
        InitializeBrowserScrobbling();
        RenderPreservedListStatus();
        PreservedArtistList.Changed += () => DispatcherQueue.TryEnqueue(() => { RenderPreservedListStatus(); if (page == "playing") { revision++; _ = RunAsync(LoadPageAsync); } });
        _ = RefreshPreservedListAsync(false);
        try { StartConnectionMonitor(); } catch (Exception e) { ShowError(e); }
        try { InitializeDiscord(); if (discord != null) discord.Credits = cleanup.ArtistsToPreserve; }
        catch (Exception e) { ShowError(e); }
        try
        {
            startup = WindowsStartup.Create();
            startupEnabled = startup.Enabled;
            StartupCheck.IsChecked = startupEnabled;
        }
        catch (Exception e) { StartupCheck.IsEnabled = false; ShowError(e); }
        if (backgroundLaunch) AppWindow.Hide();
        try
        {
            tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this),
                () => DispatcherQueue.TryEnqueue(RestoreFromTray),
                () => DispatcherQueue.TryEnqueue(() => { quitting = true; Close(); }),
                () => DispatcherQueue.TryEnqueue(() => { RestoreFromTray(); Navigation.SelectedItem = Navigation.SettingsItem; }),
                () => DispatcherQueue.TryEnqueue(() => _ = ShowTrayMenuAsync()),
                () => DispatcherQueue.TryEnqueue(() => OpenTagEditor("track")),
                () => DispatcherQueue.TryEnqueue(() => OpenTagEditor("artist")),
                () => discord?.Settings.Enabled == true,
                () => DispatcherQueue.TryEnqueue(ToggleDiscordFromTray),
                BrowserPlaybackStore.IsEnabled,
                () => DispatcherQueue.TryEnqueue(() => SetBrowserScrobbling(!BrowserPlaybackStore.IsEnabled())));
        }
        catch (Exception e) { ShowError(e); }
        AppWindow.Closing += (_, args) =>
        {
            if (!quitting && tray?.Available == true)
            {
                args.Cancel = true;
                AppWindow.Hide();
                tray.NotifyHidden();
            }
        };
        ready = true;
        timer.Tick += Tick;
        timer.Start();
        friendsTimer.Tick += async (_, _) => { if (page == "friends" && !closed) await RunAsync(LoadPageAsync); };
        friendsTimer.Start();
        recentTimer.Tick += async (_, _) => { if (page == "recent" && !closed && !loadingRecent) { loadingRecent = true; try { await RunAsync(LoadPageAsync); } finally { loadingRecent = false; } } };
        recentTimer.Start();
        notifierTimer.Tick += async (_, _) => { if (closed) return; RefreshPreferredCovers(); if (notifier != null) await notifier.RefreshAsync(); };
        notifierTimer.Start();
        reportTimer.Tick += (_, _) => { if (closed) return; try { notifier?.CheckWeeklyReport(); WeeklyReportNote.Text = ReportSchedule.Description(DateTimeOffset.UtcNow, TimeZoneInfo.Local); } catch (Exception ex) { ShowError(ex); } };
        reportTimer.Start();
        updateTimer.Tick += async (_, _) => { if (DailyUpdateCheck.IsChecked == true) await CheckDailyUpdateAsync(); };
        updateTimer.Start();
        Closed += (_, _) =>
        {
            closed = true; timer.Stop(); friendsTimer.Stop(); recentTimer.Stop(); notifierTimer.Stop(); reportTimer.Stop(); updateTimer.Stop(); engine.Suspend();
            foreach (var gallery in galleries.Values) if (!gallery.IsClosed) gallery.Close();
            if (musicPages is { IsClosed: false }) musicPages.Close();
            openBrowserSettings?.Dispose();
            notifier?.Dispose(); discord?.Dispose(); tray?.Dispose(); client.Dispose(); artworkHttp.Dispose(); artistImages.Dispose();
        };
        RootGrid.Loaded += (_, _) => { if (!backgroundLaunch) DispatcherQueue.TryEnqueue(() => _ = ShowCrashReportAsync()); };
        UpdateStatus();
        if (DailyUpdateCheck.IsChecked == true) _ = CheckDailyUpdateAsync();
        if (notifier != null) _ = notifier.RefreshAsync();
        try { SelectPage(initialPage ?? LocalStore.Load("selected-page.json", "playing")); } catch (Exception e) { ShowError(e); }
    }

    private bool loadingRecent;

    private void SelectPage(string tag)
    {
        if (tag == "browser") { ShowBrowserSettings(); return; }
        if (tag == "settings") { Navigation.SelectedItem = Navigation.SettingsItem; return; }
        if (Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag?.ToString() == tag) is { } item)
            Navigation.SelectedItem = item;
    }

    private void RestoreFromTray()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) presenter.Restore();
        Activate();
        if (pendingCrash != null) _ = ShowCrashReportAsync();
    }

    private async void Tick(object? sender, object e)
    {
        if (ticking || closed) return;
        ticking = true;
        try
        {
            var sample = await listener.ReadAsync();
            if (closed) return;
            var wasPlaying = deviceIsPlaying && current != null;
            current = sample.Track;
            deviceIsPlaying = sample.Playing;
            engine.Update(client.Connected ? current : null, sample.Playing && !client.Paused && client.Connected, DateTimeOffset.UtcNow, sample.Restarted);
            discord?.Update(current, sample.Playing, listener.Position, listener.Thumbnail, listener.Source, listener.ArtworkUrl, listener.TrackId);
            if (BrowserTabVisible) RenderBrowserStatus();
            tray?.SetScrobbling(current != null && sample.Playing && client.Connected && !client.Paused);
            if (DiscordTabVisible) UpdateDiscordPreviewClock();
            PollRemote(wasPlaying);
            CheckConnectionIfDue();
            var (next, isRemote) = ShownTrack();
            var changed = !SameTrack(shown, next) || isRemote != shownRemote;
            shown = next; shownRemote = isRemote;
            ShowSource();
            TrackTitle.Text = shown == null ? "Nothing playing" : shown.OriginalTitle ?? shown.Title;
            ArtistName.Text = shown == null
                ? services.AnyAppEnabled || BrowserPlaybackStore.IsEnabled() ? "Play something in an enabled music app or site." : "Turn on a music app in Settings > Services."
                : ScrobbleLabel(shown.OriginalArtist, shown.Artist);
            AlbumName.Text = shown == null ? "" : ScrobbleLabel(shown.OriginalAlbum, shown.Album);
            AlbumSeparator.Text = string.IsNullOrEmpty(shown?.Album) ? "" : " - ";
            TitleNote.Text = shown?.OriginalTitle is { } originalTitle && originalTitle != shown.Title ? "\nScrobbling the title as " + shown.Title : "";
            if (changed)
            {
                songUrl = shown == null ? null : MusicPresentation.TrackUrl(shown.Artist, shown.Title);
                artistUrl = shown == null ? null : MusicPresentation.ArtistUrl(shown.Artist);
                albumUrl = shown == null || shown.Album.Length == 0 ? null : MusicPresentation.AlbumUrl(shown.Artist, shown.Album);
                TrackLoved.Visibility = Visibility.Collapsed;
                if (shown is { } lovedTrack && client.Connected) _ = RefreshLovedStateAsync(lovedTrack);
            }
            Progress.Value = !shownRemote && current?.Duration is > 30 ? Math.Min(1, engine.PlayedSeconds / Math.Min(240, current.Duration.Value / 2)) : 0;
            PlaybackStatus.Text = shownRemote ? "Playing from another scrobbler, according to last.fm." : current == null ? "Waiting for a media session…" : !client.Connected ? "Connect last.fm below to scrobble." : client.Paused ? "Scrobbling paused" : !sample.Playing ? "Playback paused" : current.Duration == null ? "Duration unavailable — this track cannot be scrobbled yet." : current.Duration <= 30 ? "Tracks of 30 seconds or less are not scrobbled." : engine.Submitted ? "Scrobble queued or submitted" : $"{engine.PlayedSeconds:0} seconds listened";
            if (changed) { ClearDetails(); if (page == "playing") { revision++; _ = RunAsync(LoadPageAsync); } }
            if (DateTimeOffset.UtcNow - lastRetry > TimeSpan.FromSeconds(60) && !actionBusy)
            {
                lastRetry = DateTimeOffset.UtcNow;
                await client.RetryAsync();
            }
            UpdateStatus();
        }
        catch (Exception ex) { engine.Suspend(); if (!closed) ShowError(ex); }
        finally { ticking = false; }
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); if (!closed) UpdateStatus(); }
        catch (Exception e) { if (!closed) ShowError(e); }
    }
    private async Task UserActionAsync(Func<Task> action)
    {
        if (actionBusy) return;
        actionBusy = true;
        try { await RunAsync(action); }
        finally { actionBusy = false; }
    }
    private void ShowError(Exception e) { ErrorBar.Message = e.Message; ErrorBar.IsOpen = true; }
    private void UpdateStatus()
    {
        var status = $"{client.Status}  ·  {client.PendingCount} pending";
        AccountStatus.Text = status;
        // The connection line at the bottom right already says "Connected as …", so only show this line when it adds something.
        var routine = client.Connected && client.Status == $"Connected as {client.Username}.";
        MainAccountStatus.Text = !routine ? status : client.PendingCount > 0 ? $"{client.PendingCount} pending" : "";
        MainAccountStatus.Visibility = MainAccountStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!client.Connected)
        {
            AccountInfo.Text = "Not connected to last.fm";
            AccountAvatar.Source = null;
            AccountProfileLink.Visibility = Visibility.Collapsed;
            accountInfoOwner = null;
        }
        else if (!string.Equals(accountInfoOwner, client.Username, StringComparison.Ordinal))
        {
            AccountInfo.Text = $"Connected as {client.Username}";
            AccountAvatar.Source = null;
            AccountProfileLink.Visibility = Visibility.Collapsed;
            accountInfoOwner = client.Username;
        }
        // Like the Mac app, the main window only shows account buttons while you aren't connected; Sign out is in Settings.
        MainAccountControls.Visibility = page == "settings" || client.Connected ? Visibility.Collapsed : Visibility.Visible;
        MainConnectButton.Visibility = client.Connected || client.PendingToken != null ? Visibility.Collapsed : Visibility.Visible;
        MainConnectButton.IsEnabled = client.Configured && client.CanAddAccount;
        RenderAccounts();
        MainApproveButton.Visibility = ApproveButton.Visibility = client.PendingToken != null ? Visibility.Visible : Visibility.Collapsed;
        SignOutButton.Visibility = client.Connected ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SettingsTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        if (BrowserTabVisible) { RenderBrowserStatus(); return; }
        if (DiscordTabVisible)
        {
            RenderDiscordStatus();
            RenderDiscordPreview();
            if (discord != null) await discord.FetchAppNameAsync();
            return;
        }
        if (SettingsTabs.SelectedItem is not TabViewItem { Header: "last.fm Accounts" }) return;
        if (!client.Connected || client.Username == null) { AccountInfo.Text = "Not connected to last.fm"; return; }
        try
        {
            var info = await client.RequestAsync(new() { ["method"] = "user.getInfo", ["user"] = client.Username });
            var user = info["user"];
            var name = LastFmClient.Text(user?["realname"]);
            var username = LastFmClient.Text(user?["name"]);
            var plays = LastFmClient.Text(user?["playcount"]);
            AccountInfo.Text = $"{(name.Length > 0 ? name + " · " : "")}{plays} scrobbles";
            if (Uri.TryCreate(LastFmClient.Text(user?["url"]), UriKind.Absolute, out var profileUrl) && profileUrl.Scheme == "https" && (profileUrl.Host == "last.fm" || profileUrl.Host.EndsWith(".last.fm", StringComparison.OrdinalIgnoreCase)))
            {
                AccountProfileLink.Content = "@" + username + " on last.fm";
                AccountProfileLink.NavigateUri = profileUrl;
                AccountProfileLink.Visibility = Visibility.Visible;
            }
            else AccountProfileLink.Visibility = Visibility.Collapsed;
            var avatar = MusicPresentation.ImageUrl(user?["image"]);
            AccountAvatar.Source = avatar == null ? null : new BitmapImage(avatar);
            accountInfoOwner = client.Username;
        }
        catch (Exception ex) { AccountAvatar.Source = null; AccountProfileLink.Visibility = Visibility.Collapsed; accountInfoOwner = client.Username; AccountInfo.Text = $"Connected as {client.Username}\nAccount details unavailable: {ex.Message}"; }
    }

    private async void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!ready) return;
        page = args.IsSettingsSelected ? "settings" : (args.SelectedItem as NavigationViewItem)?.Tag?.ToString() ?? "playing";
        if (page != "settings") try { LocalStore.Save("selected-page.json", page); } catch (Exception e) { ShowError(e); }
        recentSignature = "";
        Heading.Text = page switch { "reports" => "Reports", "recent" => "Scrobbles", "profile" => "Profile", "friends" => "Friends", "settings" => "Settings", _ => "Now Playing" };
        PlayingPanel.Visibility = page == "playing" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        ResultsPanel.Visibility = page is "reports" or "recent" or "profile" or "friends" ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.Visibility = page == "settings" ? Visibility.Collapsed : Visibility.Visible;
        if (DiscordTabVisible) { RenderDiscordStatus(); RenderDiscordPreview(); }
        if (BrowserTabVisible) RenderBrowserStatus();
        if (page == "settings") { RenderTiltNote(); RenderListensSettings(); }
        await RunAsync(LoadPageAsync);
    }

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        if (page == "reports") { sessionReports.Clear(); rebuildReport = true; }
        recentSignature = "";
        await RunAsync(LoadPageAsync);
    }
    private async void Connect(object sender, RoutedEventArgs e) => await UserActionAsync(async () => { var uri = await client.BeginAuthAsync(); if (!await Launcher.LaunchUriAsync(uri)) throw new InvalidOperationException("Could not open the browser."); });
    private async void Approve(object sender, RoutedEventArgs e) => await UserActionAsync(async () => { await client.CompleteAuthAsync(); await client.RetryAsync(); });
    private async void SignOut(object sender, RoutedEventArgs e) => await UserActionAsync(() => { client.SignOut(); TrackDetails.Text = ""; ResultsPanel.Children.Clear(); return Task.CompletedTask; });
    private async void Retry(object sender, RoutedEventArgs e) => await UserActionAsync(client.RetryAsync);
    private async void Love(object sender, RoutedEventArgs e) { if (shown is { } track) { await UserActionAsync(() => client.LoveAsync(track, true)); await RefreshLovedStateAsync(track); } }
    private async void Unlove(object sender, RoutedEventArgs e) { if (shown is { } track) { await UserActionAsync(() => client.LoveAsync(track, false)); await RefreshLovedStateAsync(track); } }
    private async void OpenTrack(object sender, RoutedEventArgs e) { if (shown is { } track) await RunAsync(async () => { await Launcher.LaunchUriAsync(new Uri($"https://www.last.fm/music/{Uri.EscapeDataString(track.Artist)}/_/{Uri.EscapeDataString(track.Title)}")); }); }

    private Uri? songUrl, artistUrl, albumUrl;

    private void NowPlayingLinkClicked(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args)
    {
        var url = sender == SongLink ? songUrl : sender == ArtistLink ? artistUrl : albumUrl;
        if (url != null) OpenLink(url);
    }
    private async void TagTrack(object sender, RoutedEventArgs e) { if (shown is { } track) await EditTagsAsync("track", track, track.Artist); }
    private async void TagArtist(object sender, RoutedEventArgs e) { if (shown is { } track) await EditTagsAsync("artist", track, track.Artist); }
    private void OpenTagEditor(string kind)
    {
        if (shown is not { } track || !client.Connected) return;
        RestoreFromTray();
        _ = EditTagsAsync(kind, track, track.Artist);
    }

    private async Task EditTagsAsync(string kind, PlayingTrack track, string artist)
    {
        if (!client.Connected) { ShowError(new InvalidOperationException("Connect last.fm to manage tags.")); return; }
        await UserActionAsync(async () =>
        {
            var own = kind == "track" ? await client.TrackTagsAsync(track) : await client.ArtistTagsAsync(artist);
            var community = kind == "track" ? await client.TrackTagsAsync(track, true) : await client.ArtistTagsAsync(artist, true);
            var tagKey = kind == "track" ? "tags" : "tags";
            var ownRows = LastFmClient.Rows(own[kind]?[tagKey]?["tag"]).Select(t => LastFmClient.Text(t["name"])).Where(t => t.Length > 0).ToArray();
            var communityRoot = kind == "track" ? "toptags" : "toptags";
            var communityRows = LastFmClient.Rows(community[communityRoot]?["tag"]).Select(t => LastFmClient.Text(t["name"])).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
            var choices = ownRows.Concat(communityRows).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
            var choicesPanel = new StackPanel { Spacing = 4, MaxHeight = 280 };
            var checks = new List<CheckBox>();
            foreach (var tag in choices)
            {
                var check = new CheckBox { Content = tag, IsChecked = ownRows.Contains(tag, StringComparer.OrdinalIgnoreCase) };
                checks.Add(check); choicesPanel.Children.Add(check);
            }
            var custom = new TextBox { Header = "Add tags (comma separated, up to 10)" };
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(new TextBlock { Text = "Your tags are selected. Choose community tags or add new ones." });
            content.Children.Add(choicesPanel); content.Children.Add(custom);
            var dialog = new ContentDialog { Title = $"Tag {kind}", Content = content, PrimaryButtonText = "Apply", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var selected = checks.Where(c => c.IsChecked == true).Select(c => c.Content?.ToString() ?? "")
                .Concat(custom.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
            if (kind == "track") await client.AddTrackTagsAsync(track, selected); else await client.AddArtistTagsAsync(artist, selected);
        });
    }

    private void CleanupChanged(object sender, RoutedEventArgs e) => SaveCleanupSettings();
    private void PreservedArtistsChanged(object sender, TextChangedEventArgs e) => SaveCleanupSettings();
    private void SaveCleanupSettings()
    {
        if (!ready) return;
        cleanup = new MetadataCleanup(FirstArtistCheck.IsChecked == true, AlbumSuffixCheck.IsChecked == true,
            PreservedArtistsBox.Text.Split(Environment.NewLine, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            AppleMusicEditionCheck.IsChecked == true, FeaturedArtistsCheck.IsChecked == true);
        AppleMusicEditionCheck.Visibility = cleanup.RemoveAlbumSuffixes ? Visibility.Visible : Visibility.Collapsed;
        listener.Cleanup = cleanup;
        if (discord != null) discord.Credits = cleanup.ArtistsToPreserve;
        try { LocalStore.Save("metadata-cleanup.json", cleanup); }
        catch (Exception ex) { ShowError(ex); }
        RefreshCleanupPreview();
        engine.Reset();
        current = null; shown = null;
    }
    private void NotificationPreferencesChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || notifier == null) return;
        notifier.Milestones = MilestonesCheck.IsChecked == true;
        notifier.NewArtists = NewArtistsCheck.IsChecked == true;
        notifier.WeeklyReports = WeeklyReportCheck.IsChecked == true;
        notifier.ListensReminders = ListensReminderCheck.IsChecked == true;
        try { notifier.SavePreferences(); } catch (Exception ex) { ShowError(ex); }
    }
    private async void ArtworkPreferencesChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        animatedCovers = AnimatedCoversCheck.IsChecked == true;
        preferAnimatedCovers = PreferAnimatedCoversCheck.IsChecked == true;
        lastFmArtwork = LastFmArtworkCheck.IsChecked == true;
        PreferAnimatedCoversCheck.IsEnabled = animatedCovers;
        try
        {
            LocalStore.Save("animated-album-covers.json", animatedCovers);
            LocalStore.Save("prefer-animated-covers.json", preferAnimatedCovers);
            LocalStore.Save("lastfm-now-playing-artwork.json", lastFmArtwork);
            var version = ++revision;
            AlbumArtwork.Source = null;
            await RunAsync(() => LoadDetailsAsync(version));
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private void RefreshCleanupPreview()
    {
        CleanupPreview.Text = "Artist example:\nHours In Silence\nDrake & 21 Savage (scrobbling as Drake) - Her Loss\n\nAlbum example:\nbfo2\nSummrs - What We Have - EP (scrobbling as What we have)";
        CleanupPreview.Text += "\n\nApple Music Edition example:\nSoFaygo - " +
            ScrobbleLabel("Pink Heartz (Apple Music Edition)", MetadataCleanup.PreviewAlbum("Pink Heartz (Apple Music Edition)", cleanup));
        CleanupPreview.Text += "\n\nFeatured artists example:\n" +
            ScrobbleLabel("Wants and Needs (feat. Lil Baby)", MetadataCleanup.PreviewTitle("Wants and Needs (feat. Lil Baby)", cleanup)) + "\nDrake - Scary Hours 2";
    }
    private static string ScrobbleLabel(string? original, string cleaned) =>
        !string.IsNullOrWhiteSpace(original) && !string.Equals(original, cleaned, StringComparison.Ordinal)
            ? $"{original} (scrobbling as {cleaned})" : cleaned;
    private void ThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        var choice = (ThemeChoice.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "System";
        LocalStore.Save("theme.json", choice); ApplyTheme();
    }
    private void ApplyTheme()
    {
        if (Navigation == null || ThemeChoice.SelectedIndex < 0) return;
        RootGrid.RequestedTheme = ThemeChoice.SelectedIndex switch { 1 => ElementTheme.Light, 2 => ElementTheme.Dark, _ => ElementTheme.Default };
    }

    private async void ShareTrack(object sender, RoutedEventArgs e)
    {
        if (shown is not { } track) return;
        await RunAsync(() => { ShareSheet.Show(WinRT.Interop.WindowNative.GetWindowHandle(this), MusicPresentation.TrackUrl(track.Artist, track.Title), track.Title); return Task.CompletedTask; });
    }

    private async Task RefreshLovedStateAsync(PlayingTrack track)
    {
        try
        {
            var loved = await client.IsLovedAsync(track);
            if (!closed && shown == track) TrackLoved.Visibility = loved ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { }
    }

    private async void CheckUpdates(object sender, RoutedEventArgs e) => await RunAsync(() => CheckForUpdateAsync(true));

    private void UpdatePreferencesChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        LocalStore.Save("daily-update-check.json", DailyUpdateCheck.IsChecked == true);
        LocalStore.Save("auto-install-updates.json", AutoInstallUpdates.IsChecked == true);
    }

    private async Task CheckDailyUpdateAsync()
    {
        var last = LocalStore.Load("last-update-check.json", DateTimeOffset.MinValue);
        if (DateTimeOffset.UtcNow - last < TimeSpan.FromHours(24)) return;
        try
        {
            await CheckForUpdateAsync(false);
            LocalStore.Save("last-update-check.json", DateTimeOffset.UtcNow);
        }
        catch (Exception e) { if (!closed) UpdateCheckStatus.Text = "Update check failed: " + e.Message; }
    }

    private async Task CheckForUpdateAsync(bool showCurrent)
    {
        if (checkingForUpdate || closed) return;
        checkingForUpdate = true;
        try { await DownloadUpdateAsync(showCurrent); }
        finally { checkingForUpdate = false; }
    }

    private async Task DownloadUpdateAsync(bool showCurrent)
    {
        UpdateCheckStatus.Text = "Checking for updates…";
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Scrap-Windows/" + typeof(MainWindow).Assembly.GetName().Version?.ToString(3));
        http.Timeout = TimeSpan.FromMinutes(5);
        var releases = await http.GetFromJsonAsync<JsonArray>("https://api.github.com/repos/swagdotsh/scrap/releases?per_page=100")
            ?? throw new InvalidOperationException("GitHub returned no release information.");
        var release = UpdateRelease.Latest(releases);
        if (release == null)
        {
            UpdateCheckStatus.Text = "No published release with a Windows ZIP was found.";
            return;
        }
        var latest = UpdateRelease.ParseVersion(LastFmClient.Text(release["tag_name"]))!;
        var currentVersion = typeof(MainWindow).Assembly.GetName().Version ?? new Version(1, 1);
        if (latest <= currentVersion) { UpdateCheckStatus.Text = "scrap is up to date (" + currentVersion + ")."; return; }
        var asset = UpdateRelease.WindowsAsset(release);
        var digest = LastFmClient.Text(asset?["digest"]);
        var download = LastFmClient.Text(asset?["browser_download_url"]);
        if (asset == null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(download, UriKind.Absolute, out var uri) || uri.Host != "github.com")
        {
            UpdateCheckStatus.Text = $"scrap {latest} is available, but this release has no Windows ZIP with a SHA-256 digest.";
            return;
        }
        UpdateCheckStatus.Text = $"scrap {latest} is available. Downloading and verifying…";
        var bytes = await http.GetByteArrayAsync(uri);
        if (bytes.Length == 0 || bytes.Length > 500_000_000) throw new InvalidOperationException("The update archive size is invalid.");
        if (!UpdateRelease.Verify(bytes, digest))
            throw new InvalidOperationException("The update archive failed SHA-256 verification.");
        var archive = Path.Combine(Path.GetTempPath(), "Scrap-update-" + latest + ".zip");
        await File.WriteAllBytesAsync(archive, bytes);
        var auto = AutoInstallUpdates.IsChecked == true;
        if (!auto && showCurrent)
        {
            var dialog = new ContentDialog { Title = $"scrap {latest} is ready", Content = "The Windows release ZIP passed its published SHA-256 check. Install and restart scrap now?", PrimaryButtonText = "Install and restart", CloseButtonText = "Later", XamlRoot = Content.XamlRoot };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) { UpdateCheckStatus.Text = $"scrap {latest} downloaded and verified. Choose Check for updates to install it."; return; }
        }
        else if (!auto) { UpdateCheckStatus.Text = $"scrap {latest} is available. Choose Check for updates to install it."; return; }
        ScheduleVerifiedInstall(archive, latest);
    }

    private void ScheduleVerifiedInstall(string archive, Version version)
    {
        var stage = Path.Combine(Path.GetTempPath(), "Scrap-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        ZipFile.ExtractToDirectory(archive, stage);
        var exe = Directory.GetFiles(stage, "Scrap.exe", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidOperationException("The verified archive does not contain Scrap.exe.");
        var payload = Path.GetDirectoryName(exe)!;
        var script = Path.Combine(Path.GetTempPath(), "Scrap-install-" + Guid.NewGuid().ToString("N") + ".ps1");
        var install = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        File.WriteAllText(script, UpdateInstaller.Script(install, payload, stage, archive, Environment.ProcessId, backgroundLaunch));
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"") { CreateNoWindow = true, UseShellExecute = false });
        UpdateCheckStatus.Text = $"Installing scrap {version} and restarting…";
        quitting = true; Close();
    }

    private void ToggleScrobbling(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        client.Paused = !ScrobblingSwitch.IsOn;
        engine.Suspend();
        try { LocalStore.Save("scrobbling-enabled.json", ScrobblingSwitch.IsOn); } catch (Exception ex) { ShowError(ex); }
    }

    private void ToggleStartup(object sender, RoutedEventArgs e)
    {
        if (!ready || startup == null) return;
        try
        {
            startup.SetEnabled(StartupCheck.IsChecked == true);
            startupEnabled = startup.Enabled;
            StartupCheck.IsChecked = startupEnabled;
        }
        catch (Exception ex) { StartupCheck.IsChecked = startupEnabled; ShowError(ex); }
    }
}
