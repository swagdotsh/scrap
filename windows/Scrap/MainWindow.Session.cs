using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Networking.Connectivity;
using Windows.System;

namespace Scrap;

public sealed partial class MainWindow
{
    /// A song last.fm says is playing on another device.
    private sealed record RemoteTrack(PlayingTrack Track, Uri[] Images, string User);

    private ServiceSettings services = new();
    private PlayingTrack? shown;
    private bool shownRemote;
    private RemoteTrack? remote;
    private DateTimeOffset lastRemoteCheck = DateTimeOffset.MinValue, lastConnectionCheck = DateTimeOffset.MinValue;
    private bool checkingRemote, online = true;
    private string accountsSignature = "";
    private CrashReport? pendingCrash;

    // Services

    private void LoadServices()
    {
        services = LocalStore.Load("services.json", new ServiceSettings());
        listener.Services = services;
        AppleMusicServiceCheck.IsChecked = services.AppleMusic;
        SpotifyServiceCheck.IsChecked = services.Spotify;
        ITunesServiceCheck.IsChecked = services.ITunes;
        SoundCloudServiceCheck.IsChecked = services.SoundCloud;
        YouTubeMusicServiceCheck.IsChecked = services.YouTubeMusic;
        YouTubeServiceCheck.IsChecked = services.YouTube;
        AnyYouTubeVideoCheck.IsChecked = services.ScrobbleAnyYouTubeVideo;
        SpotifyWebServiceCheck.IsChecked = services.SpotifyWeb;
        AppleMusicWebServiceCheck.IsChecked = services.AppleMusicWeb;
        UntitledWebServiceCheck.IsChecked = services.UntitledWeb;
        BrowserScrobblingSwitch.IsOn = BrowserPlaybackStore.IsEnabled();
        UpdateBrowserControls();
    }

    private void ServicesChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        services = new ServiceSettings(AppleMusicServiceCheck.IsChecked == true, SpotifyServiceCheck.IsChecked == true, ITunesServiceCheck.IsChecked == true,
            SoundCloudServiceCheck.IsChecked == true, YouTubeMusicServiceCheck.IsChecked == true, YouTubeServiceCheck.IsChecked == true,
            SpotifyWebServiceCheck.IsChecked == true, AppleMusicWebServiceCheck.IsChecked == true, AnyYouTubeVideoCheck.IsChecked == true,
            UntitledWebServiceCheck.IsChecked == true);
        listener.Services = services;
        UpdateBrowserControls();
        try { LocalStore.Save("services.json", services); } catch (Exception ex) { ShowError(ex); }
    }

    // Browser scrobbling

    private EventWaitHandle? openBrowserSettings;
    private bool loadingBrowserSwitch;

    /// Registers the extension's native messaging host and listens for its "open settings" button.
    private void InitializeBrowserScrobbling()
    {
        try { BrowserHostRegistration.Register(); } catch (Exception e) { BrowserStatusText.Text = "Couldn't register scrap with your browsers: " + e.Message; }
        try
        {
            openBrowserSettings = new EventWaitHandle(false, EventResetMode.AutoReset, BrowserHost.OpenSettingsEvent);
            var signal = openBrowserSettings;
            _ = Task.Run(() =>
            {
                while (!closed)
                {
                    try { if (!signal.WaitOne()) return; } catch { return; }
                    if (closed) return;
                    DispatcherQueue.TryEnqueue(() => { RestoreFromTray(); ShowBrowserSettings(); });
                }
            });
        }
        catch { }
    }

    private void ShowBrowserSettings()
    {
        Navigation.SelectedItem = Navigation.SettingsItem;
        SettingsTabs.SelectedItem = BrowserTab;
    }

    private void SetBrowserScrobbling(bool enabled)
    {
        try { BrowserPlaybackStore.SetEnabled(enabled); } catch (Exception ex) { ShowError(ex); }
        loadingBrowserSwitch = true;
        BrowserScrobblingSwitch.IsOn = enabled;
        loadingBrowserSwitch = false;
        UpdateBrowserControls();
    }

    private void BrowserScrobblingToggled(object sender, RoutedEventArgs e)
    {
        if (!ready || loadingBrowserSwitch) return;
        SetBrowserScrobbling(BrowserScrobblingSwitch.IsOn);
    }

    private void UpdateBrowserControls()
    {
        BrowserSitesPanel.Opacity = BrowserScrobblingSwitch.IsOn ? 1 : .5;
        BrowserSitesPanel.IsHitTestVisible = BrowserScrobblingSwitch.IsOn;
        AnyYouTubeVideoCheck.IsEnabled = YouTubeServiceCheck.IsChecked == true;
        AnyYouTubeVideoWarning.Visibility = AnyYouTubeVideoCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// The status line in Settings → Browser Scrobbling, refreshed every second while it's open.
    private void RenderBrowserStatus()
    {
        var enabled = BrowserPlaybackStore.IsEnabled();
        if (enabled != BrowserScrobblingSwitch.IsOn) SetBrowserScrobbling(enabled);
        var latest = listener.BrowserPlaybacks.FirstOrDefault(p => p.IsPlaying) ?? listener.BrowserPlaybacks.FirstOrDefault();
        string text, color;
        if (!enabled) (text, color) = ("Scrobbling from your browser is off.", "TextFillColorTertiaryBrush");
        else if (latest is { PlaybackService: { } service })
        {
            if (latest.IsMusic == false && !services.ScrobbleAnyYouTubeVideo)
                (text, color) = ($"Not scrobbling this {service.Name()} video because it doesn't look like music: {latest.Title}", "TextFillColorTertiaryBrush");
            else
            {
                var state = !services.IsEnabled(service) ? $"Not scrobbling {service.Name()}" : latest.IsPlaying ? $"Reading {service.Name()}" : $"Paused in {service.Name()}";
                (text, color) = ($"{state}: {latest.Title} – {latest.Artist}", latest.IsPlaying && services.IsEnabled(service) ? "SystemFillColorSuccessBrush" : "TextFillColorTertiaryBrush");
            }
        }
        else (text, color) = ("Waiting for the extension. Play something on a supported site in a browser with scrap's extension.", "SystemFillColorCautionBrush");
        BrowserStatusText.Text = text;
        BrowserStatusDot.Fill = Resource(color);
    }

    private bool BrowserTabVisible => page == "settings" && ReferenceEquals(SettingsTabs.SelectedItem, BrowserTab);

    private async void OpenExtensionFolder(object sender, RoutedEventArgs e)
    {
        try { await Launcher.LaunchFolderPathAsync(BrowserHostRegistration.ExtensionFolder); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void CopyExtensionPath(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(BrowserHostRegistration.ExtensionFolder);
        Clipboard.SetContent(package);
        CopyExtensionPathButton.Content = "Copied";
    }

    // What Now Playing shows: this PC's song while it plays, otherwise what last.fm says is playing elsewhere.

    private (PlayingTrack? Track, bool Remote) ShownTrack()
    {
        if (current != null && deviceIsPlaying) return (current, false);
        if (remote is { } other && client.Connected && string.Equals(other.User, client.Username, StringComparison.OrdinalIgnoreCase) &&
            !(current != null && IsThisDevice(other.Track, current))) return (other.Track, true);
        return (current, false);
    }

    /// last.fm's now playing comes from scrap itself while this PC plays; compares cleaned and original names.
    private static bool IsThisDevice(PlayingTrack remoteTrack, PlayingTrack local)
    {
        static bool Same(string a, string? b) => b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        return (Same(remoteTrack.Artist, local.Artist) || Same(remoteTrack.Artist, local.OriginalArtist)) &&
               (Same(remoteTrack.Title, local.Title) || Same(remoteTrack.Title, local.OriginalTitle));
    }

    private static bool SameTrack(PlayingTrack? a, PlayingTrack? b) => a?.Title == b?.Title && a?.Artist == b?.Artist && a?.Album == b?.Album;

    private void PollRemote(bool wasPlaying)
    {
        if (wasPlaying && !deviceIsPlaying) lastRemoteCheck = DateTimeOffset.MinValue;
        if (checkingRemote || closed || page != "playing" || !client.Connected || current != null && deviceIsPlaying) return;
        if (DateTimeOffset.UtcNow - lastRemoteCheck < TimeSpan.FromSeconds(30)) return;
        lastRemoteCheck = DateTimeOffset.UtcNow;
        checkingRemote = true;
        _ = CheckRemoteAsync(client.Username!);
    }

    private async Task CheckRemoteAsync(string user)
    {
        try
        {
            var json = await client.RequestAsync(new() { ["method"] = "user.getRecentTracks", ["user"] = user, ["limit"] = "1" });
            if (closed || !string.Equals(client.Username, user, StringComparison.Ordinal)) return;
            var row = LastFmClient.Rows(json["recenttracks"]?["track"]).FirstOrDefault(r => LastFmClient.Text(r["@attr"]?["nowplaying"]) == "true");
            var title = LastFmClient.Text(row?["name"]);
            var artist = LastFmClient.Text(row?["artist"]?["#text"]);
            remote = row == null || title.Length == 0 || artist.Length == 0 ? null
                : new RemoteTrack(new PlayingTrack(title, artist, LastFmClient.Text(row["album"]?["#text"]), null), MusicPresentation.ImageUrls(row["image"]).ToArray(), user);
        }
        catch { }
        finally { checkingRemote = false; }
    }

    private string shownSourceIcon = "";

    /// "Now playing from [icon] Apple Music", or the last.fm logo and "another scrobbler" for a song last.fm reports.
    private void ShowSource()
    {
        var source = listener.Source;
        SourcePanel.Visibility = shown == null || !shownRemote && source == null ? Visibility.Collapsed : Visibility.Visible;
        SourceNote.Visibility = shownRemote ? Visibility.Visible : Visibility.Collapsed;
        SourceName.Text = shownRemote ? "another scrobbler" : source?.Name() ?? "";
        var icon = shownRemote ? "LastFm" : source?.IconName() ?? "";
        if (icon != shownSourceIcon)
        {
            shownSourceIcon = icon;
            SourceIcon.Content = icon.Length == 0 ? null : ServiceIcons.Create(icon, icon == "LastFm" ? 16 : 12, Resource("TextFillColorSecondaryBrush"));
        }
        Progress.Visibility = shownRemote ? Visibility.Collapsed : Visibility.Visible;
    }

    // Shared preserved artist list

    private void RenderPreservedListStatus()
    {
        var status = PreservedArtistList.Status;
        var checkedAt = status.CheckedAt is { } date ? "last checked " + date.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture) : "not checked yet";
        PreservedListStatus.Text = $"{PreservedArtistList.Names.Length:N0} bands and duos with “&” or commas in their names, like “Earth, Wind & Fire”, are kept whole. " +
            $"scrap checks GitHub for a new version once a week ({checkedAt}).";
    }

    private async Task RefreshPreservedListAsync(bool force)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Scrap-Windows/" + typeof(MainWindow).Assembly.GetName().Version?.ToString(3));
            var changed = await PreservedArtistList.RefreshIfNeededAsync(http, force);
            if (closed) return;
            RenderPreservedListStatus();
            if (force) PreservedListStatus.Text += changed ? " Updated just now." : " You have the latest list.";
        }
        catch { }
    }

    private async void CheckPreservedList(object sender, RoutedEventArgs e)
    {
        PreservedListCheckButton.IsEnabled = false;
        try { await RefreshPreservedListAsync(true); }
        finally { PreservedListCheckButton.IsEnabled = true; }
    }

    private async void ViewPreservedList(object sender, RoutedEventArgs e)
    {
        var box = new TextBox { Text = string.Join(Environment.NewLine, PreservedArtistList.Names), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 360 };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Shared preserved artist list");
        var dialog = new ContentDialog
        {
            Title = $"Shared preserved artist list ({PreservedArtistList.Names.Length:N0})", Content = box, CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close, XamlRoot = Content.XamlRoot
        };
        try { await dialog.ShowAsync(); } catch (Exception ex) { ShowError(ex); }
    }

    // Connection status

    private void StartConnectionMonitor()
    {
        online = IsOnline();
        NetworkInformation.NetworkStatusChanged += _ => DispatcherQueue.TryEnqueue(() =>
        {
            if (closed) return;
            var now = IsOnline();
            if (now == online) return;
            online = now;
            UpdateConnection();
            if (online) _ = client.CheckConnectionAsync();
        });
        client.ReachabilityChanged += () => DispatcherQueue.TryEnqueue(UpdateConnection);
        UpdateConnection();
    }

    private static bool IsOnline()
    {
        try
        {
            var level = NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel();
            return level is NetworkConnectivityLevel.InternetAccess or NetworkConnectivityLevel.ConstrainedInternetAccess;
        }
        catch { return true; }
    }

    private void CheckConnectionIfDue()
    {
        if (!client.Connected) return;
        var interval = client.Reachable == true ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(1);
        if (DateTimeOffset.UtcNow - lastConnectionCheck < interval) return;
        lastConnectionCheck = DateTimeOffset.UtcNow;
        _ = client.CheckConnectionAsync();
    }

    private void UpdateConnection()
    {
        if (closed) return;
        var (text, color, help) = ConnectionState.Describe(client.Connected, client.Configured, client.Username, online, client.Reachable);
        ConnectionText.Text = text;
        ConnectionDot.Fill = Resource(color switch { "success" => "SystemFillColorSuccessBrush", "critical" => "SystemFillColorCriticalBrush", _ => "SystemFillColorCautionBrush" });
        ToolTipService.SetToolTip(ConnectionPanel, help);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ConnectionPanel, text + ". " + help);
    }

    // Accounts

    private void RenderAccounts()
    {
        var accounts = client.Accounts;
        var signature = string.Join('\n', accounts.Select(a => a.Username)) + "|" + client.Username + "|" + client.Connected;
        var canAdd = client.Configured && client.CanAddAccount;
        ConnectButton.Content = accounts.Count == 0 ? "Connect last.fm" : "Add account";
        ConnectButton.Visibility = client.PendingToken == null && (!client.Connected || client.CanAddAccount) ? Visibility.Visible : Visibility.Collapsed;
        ConnectButton.IsEnabled = canAdd;
        CancelAuthButton.Visibility = client.PendingToken != null ? Visibility.Visible : Visibility.Collapsed;
        if (signature == accountsSignature) return;
        accountsSignature = signature;
        AccountsList.Children.Clear();
        SavedAccountsHeading.Visibility = RemoveAllAccountsButton.Visibility = accounts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var account in accounts)
        {
            var active = client.Connected && string.Equals(account.Username, client.Username, StringComparison.OrdinalIgnoreCase);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = account.Username + (active ? "  ·  scrobbling to this account" : ""), VerticalAlignment = VerticalAlignment.Center, FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
            row.Children.Add(name);
            if (!active)
            {
                var use = new Button { Content = "Switch" };
                use.Click += (_, _) => _ = UserActionAsync(() => { client.SwitchAccount(account.Id); return client.RetryAsync(); });
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(use, "Switch to " + account.Username);
                Grid.SetColumn(use, 1); row.Children.Add(use);
            }
            var remove = new Button { Content = "Remove" };
            remove.Click += (_, _) => _ = UserActionAsync(() => { client.RemoveAccount(account.Id); return client.RetryAsync(); });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove " + account.Username);
            Grid.SetColumn(remove, 2); row.Children.Add(remove);
            AccountsList.Children.Add(row);
        }
        AccountsNote.Text = accounts.Count == 0 ? "" :
            $"{accounts.Count} of {LastFmClient.MaxAccounts} accounts saved on this PC. scrap scrobbles to the selected account; scrobbles waiting to be sent still go to the account that played them. " +
            "To add another account, sign in to it on last.fm in your browser first.";
    }

    private async void CancelAuth(object sender, RoutedEventArgs e) => await UserActionAsync(() => { client.CancelAuth(); return Task.CompletedTask; });

    private async void RemoveAllAccounts(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Remove all last.fm accounts?",
            Content = "scrap signs out of every saved account and removes them from this PC. Scrobbles that haven't been sent yet stay saved until you connect their account again.",
            PrimaryButtonText = "Remove all", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, XamlRoot = Content.XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await UserActionAsync(() => { client.RemoveAllAccounts(); TrackDetails.Text = ""; ResultsPanel.Children.Clear(); return Task.CompletedTask; });
    }

    // Crash reports

    private void ShowCrashReports(object sender, RoutedEventArgs e)
    {
        try { CrashReporter.RevealReports(); } catch (Exception ex) { ShowError(ex); }
    }

    private async Task ShowCrashReportAsync()
    {
        if (pendingCrash is not { } report || Content.XamlRoot == null) return;
        pendingCrash = null;
        var box = new TextBox
        {
            Text = report.Text, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 220, IsSpellCheckEnabled = false,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Crash report");
        var reveal = new HyperlinkButton { Content = "Show in File Explorer", Padding = new Thickness(0) };
        reveal.Click += ShowCrashReports;
        var content = new StackPanel { Spacing = 10, Width = 540 };
        content.Children.Add(new TextBlock { Text = $"{report.Date.ToLocalTime():g} · {report.Summary}", Foreground = Resource("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Reporting it helps fix it. The report below has scrap's version, your Windows version and where in scrap's code it crashed. " +
                   "It doesn't include your last.fm account or what you were listening to. Nothing is sent until you submit the issue on GitHub, and you can edit it first."
        });
        content.Children.Add(box);
        content.Children.Add(reveal);
        var dialog = new ContentDialog
        {
            Title = "scrap quit unexpectedly", Content = content, PrimaryButtonText = "Report on GitHub…", SecondaryButtonText = "Copy report",
            CloseButtonText = "Not now", DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot
        };
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            var package = new DataPackage();
            package.SetText(box.Text);
            Clipboard.SetContent(package);
            dialog.SecondaryButtonText = "Copied";
        };
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await Launcher.LaunchUriAsync(CrashReport.IssueUrl(box.Text));
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
