using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json.Nodes;
using Windows.System;

namespace Scrap;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, ChartGalleryWindow> galleries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim galleryArtworkLock = new(6, 6);
    private ChartPeriod chartPeriod = ChartPeriod.All[0];
    private string recentSignature = "";

    private Task<JsonNode> Request(Dictionary<string, string> args) => client.RequestAsync(args);
    private MusicPageData pageData = null!;
    private MusicPageWindow? musicPages;

    /// last.fm artist, album, track and tag links open an in-app page; other links open in the browser.
    private void OpenLink(Uri url)
    {
        if (MusicItem.FromUrl(url) is { } item) ShowPage(item);
        else _ = Launcher.LaunchUriAsync(url);
    }

    private void ShowPage(MusicItem item)
    {
        if (musicPages == null || musicPages.IsClosed) musicPages = new MusicPageWindow(pageData, artistImages, artworkHttp.GetByteArrayAsync);
        musicPages.Show(item, RootGrid.ActualTheme);
    }

    private async Task LoadPageAsync()
    {
        var version = ++revision;
        var selected = page;
        if (selected != "recent" || recentSignature.Length == 0) ResultsPanel.Children.Clear();
        if (selected != "recent") recentSignature = "";
        if (selected == "playing") { await LoadDetailsAsync(version); return; }
        if (selected == "settings") return;
        if (!client.Connected) { ResultsPanel.Children.Clear(); recentSignature = ""; AddRow("Connect last.fm", "Sign in below to see your activity."); return; }
        var user = client.Username!;
        bool Active() => version == revision && !closed && page == selected;
        switch (selected)
        {
            case "recent": await LoadRecentAsync(user, Active); break;
            case "friends": await LoadFriendsAsync(user, Active); break;
            case "reports": await LoadReportAsync(user, Active); break;
            default: await LoadProfileAsync(user, Active); break;
        }
        if (Active() && ResultsPanel.Children.Count == 0) AddRow("Nothing here yet", "Your last.fm activity will appear here.");
    }

    private async Task LoadRecentAsync(string user, Func<bool> active)
    {
        var json = await Request(new() { ["method"] = "user.getRecentTracks", ["user"] = user, ["limit"] = "50" });
        if (!active()) return;
        var rows = LastFmClient.Rows(json["recenttracks"]?["track"]).ToList();
        static bool NowPlaying(JsonNode row) => LastFmClient.Text(row["@attr"]?["nowplaying"]) == "true";
        var local = deviceIsPlaying ? current : null;
        var signature = local?.Title + "\n" + local?.Artist + "\n" + string.Join("\n", rows.Select(r =>
            LastFmClient.Text(r["name"]) + "|" + LastFmClient.Text(r["artist"]?["#text"]) + "|" + LastFmClient.Text(r["date"]?["uts"])));
        if (signature == recentSignature && ResultsPanel.Children.Count > 0) return;
        recentSignature = signature;
        ResultsPanel.Children.Clear();
        if (local != null)
            AddRow(local.OriginalTitle ?? local.Title, $"{local.Artist}\nNow playing", destination: MusicPresentation.TrackUrl(local.Artist, local.Title), highlighted: true, source: AlbumArtwork.Source);
        else if (rows.FirstOrDefault(NowPlaying) is { } remote)
        {
            var title = LastFmClient.Text(remote["name"]); var artist = LastFmClient.Text(remote["artist"]?["#text"]);
            AddRow(title, $"{artist}\nNow playing · from another scrobbler, according to last.fm", MusicPresentation.ImageUrls(remote["image"]), MusicPresentation.TrackUrl(artist, title), true);
        }
        foreach (var row in rows.Where(r => !NowPlaying(r)))
        {
            var title = LastFmClient.Text(row["name"]);
            var artist = LastFmClient.Text(row["artist"]?["#text"]);
            AddRow(title, $"{artist} · {LastFmClient.Text(row["album"]?["#text"])}\n{LastFmClient.Text(row["date"]?["#text"])}", MusicPresentation.ImageUrls(row["image"]), MusicPresentation.TrackUrl(artist, title));
        }
    }

    private async Task LoadFriendsAsync(string user, Func<bool> active)
    {
        var friends = new List<JsonNode>();
        var totalPages = 1;
        for (var number = 1; number <= totalPages; number++)
        {
            var json = await Request(new() { ["method"] = "user.getFriends", ["user"] = user, ["limit"] = "50", ["page"] = number.ToString() });
            if (!active()) return;
            if (number == 1) totalPages = (int)Math.Max(1, MusicPresentation.Count(json["friends"]?["@attr"]?["totalPages"]) ?? 1);
            friends.AddRange(LastFmClient.Rows(json["friends"]?["user"]));
        }
        var unique = friends.Where(f => LastFmClient.Text(f["name"]).Length > 0).DistinctBy(f => LastFmClient.Text(f["name"]), StringComparer.OrdinalIgnoreCase).ToList();
        using var gate = new SemaphoreSlim(6, 6);
        var latest = await Task.WhenAll(unique.Select(async friend =>
        {
            await gate.WaitAsync();
            try
            {
                var json = await Request(new() { ["method"] = "user.getRecentTracks", ["user"] = LastFmClient.Text(friend["name"]), ["limit"] = "1" });
                return LastFmClient.Rows(json["recenttracks"]?["track"]).FirstOrDefault();
            }
            catch { return null; }
            finally { gate.Release(); }
        }));
        if (!active()) return;
        for (var i = 0; i < unique.Count; i++)
        {
            var name = LastFmClient.Text(unique[i]["name"]);
            var track = latest[i] ?? LastFmClient.Rows(unique[i]["recenttrack"] ?? unique[i]["recenttracks"]?["track"]).FirstOrDefault();
            var activity = MusicPresentation.FriendActivity(track, DateTimeOffset.UtcNow);
            var nowPlaying = activity.EndsWith("\nNow playing", StringComparison.Ordinal);
            if (nowPlaying) activity = activity[..^"\nNow playing".Length];
            AddRow(name, activity, MusicPresentation.ImageUrls(unique[i]["image"]), MusicPresentation.UserUrl(name), nowPlaying: nowPlaying);
        }
    }

    private async Task LoadProfileAsync(string user, Func<bool> active)
    {
        var info = await Request(new() { ["method"] = "user.getInfo", ["user"] = user });
        if (!active()) return;
        var profile = info["user"];
        var detail = $"{MusicPresentation.Count(profile?["playcount"]) ?? 0:N0} scrobbles";
        if (MusicPresentation.Count(profile?["registered"]?["unixtime"]) is > 0 and var registered)
            detail += "\nJoined " + DateTimeOffset.FromUnixTimeSeconds(registered).ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
        var isPro = MusicPresentation.Count(profile?["subscriber"]) == 1;
        AddRow(LastFmClient.Text(profile?["name"]), detail, MusicPresentation.ImageUrls(profile?["image"]), MusicPresentation.UserUrl(user), accessory: isPro ? ProBadge() : null);
        AddLibraryStats(user, profile, active);
        var periodChoice = new ComboBox { HorizontalAlignment = HorizontalAlignment.Right, ItemsSource = ChartPeriod.All.Select(p => p.Title).ToList(), SelectedIndex = Array.IndexOf(ChartPeriod.All, chartPeriod) };
        AutomationPropertiesName(periodChoice, "Chart period");
        periodChoice.SelectionChanged += async (_, _) =>
        {
            if (periodChoice.SelectedIndex < 0) return;
            chartPeriod = ChartPeriod.All[periodChoice.SelectedIndex];
            try { LocalStore.Save("profile-chart-period.json", chartPeriod.Key); } catch (Exception ex) { ShowError(ex); }
            await RunAsync(LoadPageAsync);
        };
        var header = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        header.Children.Add(new TextBlock { Text = "Most played", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(periodChoice);
        ResultsPanel.Children.Add(header);
        var period = chartPeriod;
        if (PeriodPace.Noun(period.Key) != null) _ = FillPaceAsync(AddPaceCard(), user, period.Key, active);
        var loading = AddText("Loading charts…", secondary: true);
        var charts = await Task.WhenAll(ProfileCharts.Kinds.Select(kind => ProfileCharts.LoadAsync(Request, user, kind, period)));
        if (!active()) return;
        ResultsPanel.Children.Remove(loading);
        for (var k = 0; k < ProfileCharts.Kinds.Length; k++)
        {
            var kind = ProfileCharts.Kinds[k];
            var heading = new Grid();
            heading.Children.Add(new TextBlock { Text = ProfileCharts.Title(kind), FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            if (charts[k].Count > 0)
            {
                var more = new HyperlinkButton { Content = "See more", HorizontalAlignment = HorizontalAlignment.Right };
                ToolTipService.SetToolTip(more, $"Show your top 50 {kind} for {period.Title.ToLowerInvariant()}");
                more.Click += (_, _) => OpenGallery(kind);
                heading.Children.Add(more);
            }
            ResultsPanel.Children.Add(heading);
            if (charts[k].Count == 0) AddText("Nothing scrobbled in this period.", secondary: true);
            for (var i = 0; i < charts[k].Count; i++)
            {
                var entry = charts[k][i];
                var plays = $"{entry.Count:N0} plays";
                AddRow($"{i + 1}. {entry.Name}", kind == "artists" ? plays : $"{entry.Artist} · {plays}", entry.Images, entry.Url, portrait: kind == "artists" ? entry.Name : null);
            }
        }
    }

    /// "last.fm and You": how many different artists, albums and tracks you've scrobbled. user.getInfo has these
    /// when last.fm includes them; otherwise they come from the totals of your all-time charts.
    private void AddLibraryStats(string user, JsonNode? profile, Func<bool> active)
    {
        ResultsPanel.Children.Add(new TextBlock { Text = "last.fm and You", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        var row = new Grid { ColumnSpacing = 10 };
        var stats = new (string Title, string Glyph, string Kind, string Key)[] { ("Artists", "\uE720", "artists", "artist_count"), ("Albums", "\uE93C", "albums", "album_count"), ("Tracks", "\uEC4F", "tracks", "track_count") };
        for (var i = 0; i < stats.Length; i++)
        {
            var stat = stats[i];
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var value = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var tile = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(8), Background = Resource("CardBackgroundFillColorDefaultBrush") };
            tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tile.ColumnDefinitions.Add(new ColumnDefinition());
            tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tile.Children.Add(new FontIcon { Glyph = stat.Glyph, FontSize = 16, Foreground = Resource("TextFillColorSecondaryBrush") });
            var label = new TextBlock { Text = stat.Title, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1); tile.Children.Add(label);
            Grid.SetColumn(value, 2); tile.Children.Add(value);
            ToolTipService.SetToolTip(tile, $"Different {stat.Title.ToLowerInvariant()} you've scrobbled");
            Grid.SetColumn(tile, i); row.Children.Add(tile);
            if (MusicPresentation.Count(profile?[stat.Key]) is { } known) value.Text = known.ToString("N0");
            else
            {
                value.Text = "…";
                _ = FillLibraryCountAsync(value, user, stat.Kind, active);
            }
        }
        ResultsPanel.Children.Add(row);
        var since = MusicPresentation.Count(profile?["registered"]?["unixtime"]) is > 0 and var registered
            ? " in " + DateTimeOffset.FromUnixTimeSeconds(registered).ToLocalTime().ToString("MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture) : "";
        AddText($"Your overall stats: everything you've listened to since you made your last.fm account{since}.", 12, secondary: true);
    }

    private async Task FillLibraryCountAsync(TextBlock value, string user, string kind, Func<bool> active)
    {
        var count = await ProfileCharts.LibraryCountAsync(Request, user, kind);
        if (active()) value.Text = count?.ToString("N0") ?? "—";
    }

    private static void AutomationPropertiesName(DependencyObject element, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private TextBlock AddText(string text, double size = 14, bool bold = false, bool secondary = false)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
        if (secondary) block.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        ResultsPanel.Children.Add(block);
        return block;
    }

    private void AddRow(string title, string detail, IEnumerable<Uri>? images = null, Uri? destination = null, bool highlighted = false, string? portrait = null, ImageSource? source = null,
        FrameworkElement? accessory = null, bool nowPlaying = false)
    {
        var stack = new StackPanel { Spacing = 4 };
        var heading = new TextBlock { Text = title, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        if (accessory == null) stack.Children.Add(heading);
        else
        {
            accessory.VerticalAlignment = VerticalAlignment.Center;
            stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { heading, accessory } });
        }
        if (detail.Length > 0) stack.Children.Add(new TextBlock { Text = detail, Opacity = .9, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources[highlighted ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"], FontWeight = highlighted ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
        if (nowPlaying) stack.Children.Add(NowPlayingLine());
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var candidates = images?.ToArray() ?? [];
        if (candidates.Length > 0 || portrait != null || source != null)
        {
            var cover = new Image { Width = 56, Height = 56, Stretch = Stretch.UniformToFill, Source = source };
            row.Children.Add(cover);
            var viewRevision = revision;
            var viewPage = page;
            bool Active() => !closed && revision == viewRevision && page == viewPage;
            if (portrait != null) _ = LoadPortraitAsync(cover, portrait, Active);
            else if (candidates.Length > 0) _ = LoadStillArtworkAsync(cover, candidates, Active);
        }
        Grid.SetColumn(stack, 1); row.Children.Add(stack);
        FrameworkElement content = row;
        if (destination != null)
        {
            var link = new HyperlinkButton { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"], Padding = new Thickness(0) };
            link.Click += (_, _) => OpenLink(destination);
            content = link;
        }
        ResultsPanel.Children.Add(new Border { Child = content, Padding = new Thickness(16), CornerRadius = new CornerRadius(10), Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"], BorderBrush = highlighted ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"], BorderThickness = new Thickness(highlighted ? 2 : 1) });
    }

    private async Task LoadPortraitAsync(Image image, string artist, Func<bool> active)
    {
        try { var bytes = await artistImages.PhotoAsync(artist, active); if (active() && bytes != null) image.Source = await ArtworkLoader.FromBytesAsync(bytes); }
        catch { }
    }

    private void OpenGallery(string kind)
    {
        if (!galleries.TryGetValue(kind, out var window) || window.IsClosed)
            galleries[kind] = window = new ChartGalleryWindow(kind,
                period => client.Username is { } user ? ProfileCharts.LoadAsync(Request, user, kind, period, 50) : Task.FromResult(new List<ChartEntry>()),
                (image, entry, active) => GalleryArtworkAsync(kind, image, entry, active), OpenLink);
        _ = window.ShowAsync(chartPeriod, RootGrid.ActualTheme);
    }

    private async Task GalleryArtworkAsync(string kind, Image image, ChartEntry entry, Func<bool> active)
    {
        if (kind == "artists") { await LoadPortraitAsync(image, entry.Name, active); return; }
        var urls = entry.Images;
        if (urls.Length == 0)
        {
            await galleryArtworkLock.WaitAsync();
            try { if (active()) urls = kind == "tracks" ? await ProfileCharts.TrackArtworkAsync(Request, entry.Artist, entry.Name) : await ProfileCharts.AlbumArtworkAsync(Request, entry.Artist, entry.Name); }
            finally { galleryArtworkLock.Release(); }
        }
        if (urls.Length > 0 && active()) await LoadStillArtworkAsync(image, urls, active);
    }
}
