using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Scrap;

/// In-app artist, album, track and tag pages, in their own resizable window. A link inside the window opens its
/// page on top, and Back returns to the previous one.
public sealed class MusicPageWindow : Window
{
    private readonly MusicPageData data;
    private readonly ArtistImages artistImages;
    private readonly Func<Uri, Task<byte[]>> fetch;
    private readonly List<MusicItem> stack = [];
    private readonly Grid root = new();
    private readonly Button back = new() { Visibility = Visibility.Collapsed };
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly StackPanel content = new() { Spacing = 22, Padding = new Thickness(22) };
    private readonly SemaphoreSlim artworkLookups = new(4, 4);
    private int version;
    public bool IsClosed { get; private set; }

    public MusicPageWindow(MusicPageData data, ArtistImages artistImages, Func<Uri, Task<byte[]>> fetch)
    {
        this.data = data; this.artistImages = artistImages; this.fetch = fetch;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Scrap.ico"));
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(560 * scale), (int)(720 * scale)));
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(440 * scale);
            presenter.PreferredMinimumHeight = (int)(420 * scale);
        }

        back.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = "Back" } } };
        back.Click += (_, _) => Back();
        back.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu });
        back.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = (VirtualKey)219, Modifiers = VirtualKeyModifiers.Control });
        ToolTipService.SetToolTip(back, "Back (Alt+Left)");
        var share = new DropDownButton
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = "Share" } } },
            HorizontalAlignment = HorizontalAlignment.Right, Flyout = ShareMenu()
        };
        var bar = new Grid { Padding = new Thickness(16, 10, 16, 10) };
        bar.Children.Add(back); bar.Children.Add(share);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.Children.Add(bar);
        var divider = new Rectangle { Height = 1, Fill = Brush("DividerStrokeColorDefaultBrush") };
        Grid.SetRow(divider, 1); layout.Children.Add(divider);
        scroll.Content = content;
        Grid.SetRow(scroll, 2); layout.Children.Add(scroll);
        root.Background = Brush("ApplicationPageBackgroundThemeBrush");
        root.Children.Add(layout);
        // The mouse's back button works too.
        root.PointerPressed += (_, e) => { if (e.GetCurrentPoint(root).Properties.IsXButton1Pressed) { Back(); e.Handled = true; } };
        Content = root;
        YourListens.Shared.Changed += ListensChanged;
        Closed += (_, _) => { IsClosed = true; version++; YourListens.Shared.Changed -= ListensChanged; };
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);

    private MusicItem CurrentItem => stack[^1];

    /// Shows `item` as the only page and brings the window to the front.
    public void Show(MusicItem item, ElementTheme theme)
    {
        root.RequestedTheme = theme;
        stack.Clear();
        stack.Add(item);
        Render();
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
    }

    private void Push(MusicItem item)
    {
        if (item == CurrentItem) return;
        stack.Add(item);
        Render();
    }

    private void Back()
    {
        if (stack.Count < 2) return;
        stack.RemoveAt(stack.Count - 1);
        Render();
    }

    /// Pages open in this window; other links (like user profiles) open in the browser.
    private void Open(Uri url)
    {
        if (MusicItem.FromUrl(url) is { } item) Push(item);
        else _ = Launcher.LaunchUriAsync(url);
    }

    private MenuFlyout ShareMenu()
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        var open = new MenuFlyoutItem { Text = "Open in last.fm", Icon = ServiceIcons.Icon("LastFm") };
        open.Click += (_, _) => _ = Launcher.LaunchUriAsync(CurrentItem.Url);
        var copy = new MenuFlyoutItem { Text = "Copy link", Icon = new FontIcon { Glyph = "" } };
        copy.Click += (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(CurrentItem.Url.AbsoluteUri);
            Clipboard.SetContent(package);
        };
        var share = new MenuFlyoutItem { Text = "Share…", Icon = new FontIcon { Glyph = "" } };
        share.Click += (_, _) =>
        {
            try { ShareSheet.Show(WinRT.Interop.WindowNative.GetWindowHandle(this), CurrentItem.Url, CurrentItem.Name, "last.fm page"); } catch { }
        };
        menu.Items.Add(open); menu.Items.Add(copy); menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(share);
        return menu;
    }

    // Page

    private void Render()
    {
        var page = ++version;
        bool Active() => !IsClosed && version == page;
        var item = CurrentItem;
        Title = item.Name;
        back.Visibility = stack.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        content.Children.Clear();
        scroll.ChangeView(null, 0, null, true);
        _ = BuildAsync(item, Active);
    }

    private async Task BuildAsync(MusicItem item, Func<bool> active)
    {
        var isArtist = item.Kind == MusicItemKind.Artist;
        var isTag = item.Kind == MusicItemKind.Tag;
        var header = new StackPanel { Spacing = 4 };
        var title = new TextBlock { Text = item.Name, FontSize = 30, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        header.Children.Add(title);
        var credit = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorSecondaryBrush") };
        if (!isArtist && !isTag) { SetCredit(credit, item.Artist, null); header.Children.Add(credit); }
        content.Children.Add(header);

        var artwork = new Image { Stretch = Stretch.UniformToFill };
        var artworkFrame = new Grid { Width = 260, Height = 260, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center, Background = Brush("CardBackgroundFillColorDefaultBrush") };
        artworkFrame.Children.Add(new FontIcon { Glyph = item.Kind switch { MusicItemKind.Artist => "", MusicItemKind.Album => "", MusicItemKind.Tag => "", _ => "" }, FontSize = 60, Foreground = Brush("TextFillColorTertiaryBrush") });
        artworkFrame.Children.Add(artwork);
        content.Children.Add(ArtworkTilt.Wrap(artworkFrame));
        if (isArtist) _ = PhotoAsync(artwork, item.Name, active);

        var loading = new ProgressRing { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(loading);

        // What each kind of page lists loads alongside the page's own info.
        Task<List<ChartEntry>>? popularTracks = null, popularAlbums = null, related = null, tagArtists = null;
        switch (item.Kind)
        {
            case MusicItemKind.Artist:
                popularTracks = data.ArtistTopAsync("tracks", item.Name, 10);
                popularAlbums = data.ArtistTopAsync("albums", item.Name, 10);
                related = data.SimilarArtistsAsync(item.Name);
                break;
            case MusicItemKind.Album:
                related = RelatedAlbumsAsync(item);
                break;
            case MusicItemKind.Track:
                related = data.SimilarTracksAsync(item.Artist, item.Name);
                break;
            default:
                tagArtists = data.TagTopAsync("artists", item.Name, MusicPageData.LibraryPageSize);
                popularAlbums = data.TagTopAsync("albums", item.Name, 10);
                popularTracks = data.TagTopAsync("tracks", item.Name, 10);
                break;
        }

        MusicPageInfo info;
        try { info = await data.InfoAsync(item); }
        catch (Exception e)
        {
            if (!active()) return;
            content.Children.Remove(loading);
            var retry = new Button { Content = "Try again", HorizontalAlignment = HorizontalAlignment.Center };
            retry.Click += (_, _) => Render();
            content.Children.Add(new StackPanel
            {
                Spacing = 10, Margin = new Thickness(0, 20, 0, 0),
                Children =
                {
                    new TextBlock { Text = $"Couldn't load {item.Name}", FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = e.Message, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush") },
                    retry
                }
            });
            return;
        }
        if (!active()) return;
        content.Children.Remove(loading);
        title.Text = info.Name;
        Title = info.Name;
        if (!isArtist && !isTag) SetCredit(credit, info.Artist ?? item.Artist, info.Album);
        if (!isArtist && !isTag && info.Images.Length > 0) _ = LoadArtworkAsync(artwork, info.Images, active);

        var (stats, yourScrobbles) = Stats(item, info, isTag);
        content.Children.Add(stats);
        if (CollaborationListens(item, info, active) is { } credits) content.Children.Add(credits);
        if (info.Tags.Count > 0) content.Children.Add(Section(isTag ? "Similar tags" : "Tags", Chips(info.Tags)));
        content.Children.Add(Section("About", About(info)));
        StackPanel? monthly = null;
        if (data.User != null)
        {
            monthly = new StackPanel { Children = { new ProgressRing { IsActive = true, Width = 24, Height = 24, Margin = new Thickness(0, 50, 0, 50) } } };
            content.Children.Add(Section("Your scrobbles", monthly));
        }

        switch (item.Kind)
        {
            case MusicItemKind.Artist:
                content.Children.Add(Rows("Popular tracks", popularTracks!, "tracks", "scrobbles", null, active));
                content.Children.Add(Rows("Popular albums", popularAlbums!, "albums", "scrobbles", null, active));
                if (info.UserScrobbles is > 0 and var plays)
                {
                    var names = new[] { info.Name, item.Name };
                    content.Children.Add(Rows("Your top tracks", data.LibraryTopAsync("tracks", names, plays, 10), "tracks", "plays", $"None of your top tracks are by {info.Name}.", active));
                    content.Children.Add(Rows("Your top albums", data.LibraryTopAsync("albums", names, plays, 10), "albums", "plays", $"None of your top albums are by {info.Name}.", active));
                }
                content.Children.Add(Carousel("Similar artists", related!, "artists", active));
                break;
            case MusicItemKind.Album:
                content.Children.Add(Section("Tracks", Tracklist(info)));
                content.Children.Add(Carousel($"More by {info.Artist ?? item.Artist}", related!, "albums", active));
                break;
            case MusicItemKind.Track:
                content.Children.Add(Carousel("Similar tracks", related!, "tracks", active));
                break;
            default:
                content.Children.Add(Rows("Popular artists", TakeAsync(tagArtists!, 10), "artists", "", null, active));
                content.Children.Add(Rows("Popular albums", popularAlbums!, "albums", "", null, active));
                content.Children.Add(Rows("Popular tracks", popularTracks!, "tracks", "", null, active));
                if (data.User != null)
                {
                    var yours = TagYoursAsync(tagArtists!);
                    content.Children.Add(Rows("Your top artists", Select(yours, y => y.Artists), "artists", "plays", $"None of your top artists are among the most popular {info.Name} artists.", active));
                    content.Children.Add(Rows("Your top albums", Select(yours, y => y.Albums), "albums", "plays", $"None of your top albums are by popular {info.Name} artists.", active));
                    content.Children.Add(Rows("Your top tracks", Select(yours, y => y.Tracks), "tracks", "plays", $"None of your top tracks are by popular {info.Name} artists.", active));
                    _ = ShowPlaysAsync(Select(yours, y => y.Plays), yourScrobbles, active);
                }
                break;
        }

        if (isTag)
        {
            var top = (await tagArtists!).FirstOrDefault();
            if (!active()) return;
            if (top != null)
            {
                ToolTipService.SetToolTip(artworkFrame, $"{top.Name}, the most popular artist tagged {info.Name}");
                _ = PhotoAsync(artwork, top.Name, active);
            }
        }
        if (monthly != null)
        {
            var counts = isTag
                ? await data.MonthlyAsync(item, info.Name, null, (await tagArtists!).Select(a => ListeningReport.ArtistKey(a.Name)).ToHashSet())
                : await data.MonthlyAsync(item, info.Name, info.Artist);
            if (!active()) return;
            monthly.Children.Clear();
            monthly.Children.Add(MonthlyChart(counts));
        }
    }

    private sealed record TagYours(List<ChartEntry> Artists, List<ChartEntry> Albums, List<ChartEntry> Tracks, long Plays);

    /// Your plays of the tag's 500 most popular artists: your top artists, albums and tracks by them.
    private async Task<TagYours> TagYoursAsync(Task<List<ChartEntry>> tagArtists)
    {
        var names = (await tagArtists).Select(a => a.Name.ToLowerInvariant()).ToHashSet();
        var libraryArtists = data.LibraryChartAsync("artists", 2);
        var libraryAlbums = data.LibraryChartAsync("albums", 2);
        var libraryTracks = data.LibraryChartAsync("tracks", 2);
        var mine = (await libraryArtists).Where(a => names.Contains(a.Name.ToLowerInvariant())).ToList();
        return new(mine.Take(10).ToList(),
            (await libraryAlbums).Where(a => names.Contains(a.Artist.ToLowerInvariant())).Take(10).ToList(),
            (await libraryTracks).Where(t => names.Contains(t.Artist.ToLowerInvariant())).Take(10).ToList(),
            mine.Sum(a => a.Count));
    }

    /// last.fm has no similar-albums endpoint, so an album page shows the artist's other albums.
    private async Task<List<ChartEntry>> RelatedAlbumsAsync(MusicItem album)
    {
        var albums = await data.ArtistTopAsync("albums", album.Artist, 16);
        return albums.Where(a => !string.Equals(a.Name, album.Name, StringComparison.OrdinalIgnoreCase) && a.Url != album.Url).ToList();
    }

    private static async Task ShowPlaysAsync(Task<long> plays, TextBlock target, Func<bool> active)
    {
        var total = await plays;
        if (active()) target.Text = total.ToString("N0", CultureInfo.CurrentCulture);
    }

    private static async Task<List<ChartEntry>> TakeAsync(Task<List<ChartEntry>> entries, int count) => (await entries).Take(count).ToList();
    private static async Task<T> Select<TSource, T>(Task<TSource> source, Func<TSource, T> pick) => pick(await source);

    private void SetCredit(TextBlock block, string artist, PageLink? album)
    {
        block.Inlines.Clear();
        block.Inlines.Add(Link(artist, MusicItem.ForArtist(artist).Url));
        if (album == null) return;
        block.Inlines.Add(new Run { Text = " - " });
        block.Inlines.Add(Link(album.Name, album.Url));
    }

    private Hyperlink Link(string text, Uri url)
    {
        var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None, Foreground = Brush("TextFillColorSecondaryBrush") };
        link.Inlines.Add(new Run { Text = text });
        link.Click += (_, _) => Open(url);
        return link;
    }

    /// Fills in "Your listens" again after a scan finishes.
    private Action? refreshListens;

    private void ListensChanged(YourListens.Banner? banner)
    {
        if (banner?.Kind == YourListens.BannerKind.Done) DispatcherQueue.TryEnqueue(() => { if (!IsClosed) refreshListens?.Invoke(); });
    }

    private (FrameworkElement Panel, TextBlock YourScrobbles) Stats(MusicItem item, MusicPageInfo info, bool isTag)
    {
        refreshListens = null;
        var grid = new Grid { Padding = new Thickness(0, 12, 0, 12), CornerRadius = new CornerRadius(10), Background = Brush("CardBackgroundFillColorDefaultBrush") };
        TextBlock? yours = null;
        var columns = new (string Label, long? Value)[]
        {
            ("Listeners", info.Listeners), (isTag ? "Taggings" : "Scrobbles", info.Scrobbles),
            ("Your scrobbles", info.UserScrobbles ?? (data.User == null || isTag ? null : 0))
        };
        for (var i = 0; i < columns.Length; i++)
        {
            if (i > 0)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var line = new Rectangle { Width = 1, Fill = Brush("DividerStrokeColorDefaultBrush") };
                Grid.SetColumn(line, grid.ColumnDefinitions.Count - 1); grid.Children.Add(line);
            }
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var value = new TextBlock { Text = columns[i].Value?.ToString("N0", CultureInfo.CurrentCulture) ?? "—", FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var cell = new StackPanel { Spacing = 2, Children = { value, new TextBlock { Text = columns[i].Label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush") } } };
            if (i == 2)
            {
                yours = value;
                if (isTag) ToolTipService.SetToolTip(cell, $"All-time plays of popular {info.Name} artists you listen to");
            }
            Grid.SetColumn(cell, grid.ColumnDefinitions.Count - 1); grid.Children.Add(cell);
        }
        // A collaboration's own "Your listens" would just repeat Your scrobbles; its artists get a row below instead.
        if (data.User != null && item.Kind is MusicItemKind.Artist or MusicItemKind.Album or MusicItemKind.Track && CreditedArtists(item, info).Count < 2)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var line = new Rectangle { Width = 1, Fill = Brush("DividerStrokeColorDefaultBrush") };
            Grid.SetColumn(line, grid.ColumnDefinitions.Count - 1); grid.Children.Add(line);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var cell = ListensStat(item, info);
            Grid.SetColumn(cell, grid.ColumnDefinitions.Count - 1); grid.Children.Add(cell);
        }
        return (grid, yours!);
    }

    /// The artists credited on a collaboration's artist page ("Yeat & Don Toliver"), split like the collages; up to 9.
    private static List<string> CreditedArtists(MusicItem item, MusicPageInfo info) =>
        item.Kind == MusicItemKind.Artist ? MetadataCleanup.CreditedArtists(info.Name, YourListens.Shared.CustomNames()).Take(9).ToList() : [];

    /// On a collaboration's page, a tile per credited artist with their own listens (or, before a library scan, their
    /// scrobbles). Each tile opens that artist's page.
    private FrameworkElement? CollaborationListens(MusicItem item, MusicPageInfo info, Func<bool> active)
    {
        var artists = CreditedArtists(item, info);
        if (data.User == null || artists.Count < 2) return null;
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var values = new List<(string Artist, TextBlock Value, FrameworkElement Tile)>();
        for (var i = 0; i < artists.Count; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var artist = artists[i];
            var photo = new Image { Stretch = Stretch.UniformToFill };
            var frame = new Grid { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = Brush("CardBackgroundFillColorSecondaryBrush") };
            frame.Children.Add(new FontIcon { Glyph = "\uE77B", FontSize = 16, Foreground = Brush("TextFillColorTertiaryBrush") });
            frame.Children.Add(photo);
            _ = PhotoAsync(photo, artist, active);
            var value = new TextBlock { Text = "…", FontSize = 12, Foreground = Brush("TextFillColorSecondaryBrush") };
            var text = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = artist, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, value }
            };
            var body = new Grid { ColumnSpacing = 10, Padding = new Thickness(6) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            body.ColumnDefinitions.Add(new ColumnDefinition());
            body.Children.Add(frame);
            Grid.SetColumn(text, 1); body.Children.Add(text);
            var tile = Clickable(body, MusicItem.ForArtist(artist).Url);
            tile.Background = Brush("CardBackgroundFillColorDefaultBrush");
            tile.CornerRadius = new CornerRadius(10);
            Grid.SetRow(tile, i / 2); Grid.SetColumn(tile, i % 2);
            grid.Children.Add(tile);
            values.Add((artist, value, tile));
        }
        var section = (StackPanel)Section("Your listens by artist", grid);
        var heading = (TextBlock)section.Children[0];
        var version = 0;
        async void Fill()
        {
            var fill = ++version;
            var known = YourListens.Shared.Index(data.User);
            heading.Text = known == null ? "Your scrobbles by artist" : "Your listens by artist";
            if (known is { } index)
            {
                foreach (var (artist, value, tile) in values)
                {
                    value.Text = $"{index.ForArtist(artist).ToString("N0", CultureInfo.CurrentCulture)} listens";
                    ToolTipService.SetToolTip(tile, $"Every scrobble that credits {artist}, from your library as of {index.ScannedAt.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)}");
                }
                return;
            }
            // Before a scan, each artist's own scrobbles from last.fm.
            foreach (var (artist, value, tile) in values)
            {
                ToolTipService.SetToolTip(tile, "Scan your library in scrap's settings to see listens, which include collaborations and features");
                long? plays = null;
                try { plays = (await data.InfoAsync(MusicItem.ForArtist(artist))).UserScrobbles; } catch { }
                if (!active() || fill != version) return;
                value.Text = plays is { } count ? $"{count.ToString("N0", CultureInfo.CurrentCulture)} scrobbles" : "—";
            }
        }
        Fill();
        var previous = refreshListens;
        refreshListens = () => { previous?.Invoke(); Fill(); };
        return section;
    }

    /// "Your listens": every scrobble that credits the artist, album or song, from the library scan in Settings.
    private FrameworkElement ListensStat(MusicItem item, MusicPageInfo info)
    {
        var value = new TextBlock { FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var infoButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE946", FontSize = 12 }, Padding = new Thickness(3), MinWidth = 0, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(infoButton, "About Your listens");
        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { new TextBlock { Text = "Your listens", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush") }, infoButton }
        };
        var cell = new StackPanel { Spacing = 2, Children = { value, label } };
        var title = info.Name;
        var artist = info.Artist ?? (item.Kind == MusicItemKind.Artist ? title : item.Artist);
        void Fill()
        {
            var custom = YourListens.Shared.CustomNames();
            var index = YourListens.Shared.Index(data.User);
            long? count = index == null ? null : item.Kind switch
            {
                MusicItemKind.Album => index.ForAlbum(title, artist, custom),
                MusicItemKind.Track => index.ForTrack(title, artist, custom),
                _ => index.ForArtist(title)
            };
            value.Text = count?.ToString("N0", CultureInfo.CurrentCulture) ?? "—";
            infoButton.Visibility = index == null ? Visibility.Collapsed : Visibility.Visible;
            ToolTipService.SetToolTip(cell, index == null ? "Scan your library in scrap's settings to see this" : null);
            infoButton.Flyout = index == null ? null : new Flyout { Content = ListensExplanation(item, title, artist, index, custom) };
        }
        Fill();
        refreshListens = Fill;
        return cell;
    }

    private FrameworkElement ListensExplanation(MusicItem item, string title, string artist, ListensIndex index, IReadOnlyCollection<string> custom)
    {
        var panel = new StackPanel { Spacing = 8, Width = 300 };
        TextBlock Paragraph(string text, bool secondary = false) => new()
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Foreground = secondary ? Brush("TextFillColorSecondaryBrush") : Brush("TextFillColorPrimaryBrush")
        };
        panel.Children.Add(new TextBlock { Text = "Your listens", FontWeight = FontWeights.SemiBold, FontSize = 15 });
        var primary = MetadataCleanup.PrimaryArtist(artist, custom);
        switch (item.Kind)
        {
            case MusicItemKind.Track:
                var baseTitle = MetadataCleanup.RemovingFeaturedArtists(title);
                panel.Children.Add(Paragraph($"Every scrobble of “{baseTitle}” by {primary}, with or without featured artists in the title. Apple Music sends “{baseTitle} (feat. …)” while Spotify often sends just “{baseTitle}”, and last.fm keeps them apart."));
                if (index.Tracks == null) panel.Children.Add(Paragraph("Your last scan is from before songs were counted. Rescan in settings to see this.", true));
                break;
            case MusicItemKind.Album:
                panel.Children.Add(Paragraph($"Every scrobble from an album called “{title}” that credits {primary}, including versions like “{title}” by {primary} & others, the way Apple Music lists collaborations."));
                break;
            default:
                panel.Children.Add(Paragraph($"Every scrobble that credits {title}: their own songs, collaborations like “{title} & …”, and features like “(feat. {title})” in the title."));
                break;
        }
        panel.Children.Add(Paragraph($"Based on your last.fm library as of {index.ScannedAt.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)}. Rescan in settings to update it.", true));
        return panel;
    }

    private FrameworkElement About(MusicPageInfo info)
    {
        if (info.Description.Length == 0) return new TextBlock { Text = "No description available.", Foreground = Brush("TextFillColorSecondaryBrush") };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = info.Description, TextWrapping = TextWrapping.Wrap, MaxLines = 5, TextTrimming = TextTrimming.WordEllipsis, Foreground = Brush("TextFillColorSecondaryBrush") });
        if (info.Description.Length > 280)
        {
            var more = new HyperlinkButton { Content = "View more", Padding = new Thickness(0), FontWeight = FontWeights.SemiBold };
            more.Click += async (_, _) =>
            {
                var dialog = new ContentDialog
                {
                    Title = info.Name, CloseButtonText = "Done", DefaultButton = ContentDialogButton.Close, XamlRoot = Content.XamlRoot, RequestedTheme = root.ActualTheme,
                    Content = new ScrollViewer { MaxHeight = 520, Content = new TextBlock { Text = info.Description, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } }
                };
                dialog.Resources["ContentDialogMaxWidth"] = 720.0;
                try { await dialog.ShowAsync(); } catch { }
            };
            panel.Children.Add(more);
        }
        return panel;
    }

    private FrameworkElement Chips(IEnumerable<PageLink> tags)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(0, 0, 0, 6) };
        foreach (var tag in tags)
        {
            var chip = new Button { Content = tag.Name, FontSize = 12, Padding = new Thickness(10, 4, 10, 5), CornerRadius = new CornerRadius(13) };
            chip.Click += (_, _) => Open(tag.Url);
            row.Children.Add(chip);
        }
        return new ScrollViewer { Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private FrameworkElement Tracklist(MusicPageInfo info)
    {
        var list = new StackPanel();
        if (info.Tracks.Count == 0) list.Children.Add(new TextBlock { Text = "last.fm doesn't have a tracklist for this album.", Foreground = Brush("TextFillColorSecondaryBrush") });
        for (var i = 0; i < info.Tracks.Count; i++)
        {
            var track = info.Tracks[i];
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 7, 0, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = track.Rank.ToString(CultureInfo.CurrentCulture), FontWeight = FontWeights.SemiBold, Foreground = Brush("TextFillColorSecondaryBrush"), HorizontalAlignment = HorizontalAlignment.Right });
            var name = new TextBlock { Text = track.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(name, 1); row.Children.Add(name);
            if (track.Duration is { } seconds)
            {
                var duration = new TextBlock { Text = $"{(int)seconds / 60}:{(int)seconds % 60:00}", Foreground = Brush("TextFillColorSecondaryBrush") };
                Grid.SetColumn(duration, 2); row.Children.Add(duration);
            }
            list.Children.Add(Clickable(row, track.Url));
            if (i < info.Tracks.Count - 1) list.Children.Add(new Rectangle { Height = 1, Fill = Brush("DividerStrokeColorDefaultBrush") });
        }
        return list;
    }

    /// A list that shows 5 entries, with View more to show up to 10. Hidden when it turns out empty and has no
    /// `empty` text.
    private FrameworkElement Rows(string title, Task<List<ChartEntry>> load, string kind, string countLabel, string? empty, Func<bool> active)
    {
        var list = new StackPanel { Spacing = 4, Children = { Spinner() } };
        var section = Section(title, list);
        _ = FillAsync();
        return section;

        async Task FillAsync()
        {
            var entries = (await load).Take(10).ToList();
            if (!active()) return;
            list.Children.Clear();
            if (entries.Count == 0)
            {
                if (empty == null) section.Visibility = Visibility.Collapsed;
                else list.Children.Add(new TextBlock { Text = empty, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorSecondaryBrush") });
                return;
            }
            void Show(int count)
            {
                list.Children.Clear();
                for (var i = 0; i < Math.Min(count, entries.Count); i++) list.Children.Add(Row(i + 1, entries[i], kind, countLabel, active));
                if (entries.Count > count)
                {
                    var more = new HyperlinkButton { Content = "View more", Padding = new Thickness(0, 4, 0, 0), FontWeight = FontWeights.SemiBold };
                    more.Click += (_, _) => Show(10);
                    list.Children.Add(more);
                }
            }
            Show(5);
        }
    }

    private FrameworkElement Row(int rank, ChartEntry entry, string kind, string countLabel, Func<bool> active)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = rank.ToString(CultureInfo.CurrentCulture), FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Brush("TextFillColorSecondaryBrush") });
        var art = Artwork(entry, kind, 40, active);
        Grid.SetColumn(art, 1); row.Children.Add(art);
        var name = new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 2); row.Children.Add(name);
        if (entry.Count > 0 && countLabel.Length > 0)
        {
            var count = new TextBlock { Text = $"{Compact(entry.Count)} {countLabel}", VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush") };
            Grid.SetColumn(count, 3); row.Children.Add(count);
        }
        return Clickable(row, entry.Url);
    }

    private FrameworkElement Carousel(string title, Task<List<ChartEntry>> load, string kind, Func<bool> active)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(0, 0, 0, 10) };
        var holder = new Grid { Children = { Spinner() } };
        var section = Section(title, holder);
        _ = FillAsync();
        return section;

        async Task FillAsync()
        {
            var entries = await load;
            if (!active()) return;
            if (entries.Count == 0) { section.Visibility = Visibility.Collapsed; return; }
            foreach (var entry in entries)
            {
                var card = new StackPanel { Width = 110, Spacing = 4 };
                card.Children.Add(Artwork(entry, kind, 110, active));
                card.Children.Add(new TextBlock { Text = entry.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
                if (kind != "artists") card.Children.Add(new TextBlock { Text = entry.Artist, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("TextFillColorSecondaryBrush") });
                var link = Clickable(card, entry.Url);
                ToolTipService.SetToolTip(link, entry.Name);
                strip.Children.Add(link);
            }
            holder.Children.Clear();
            holder.Children.Add(new ScrollViewer { Content = strip, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
    }

    private FrameworkElement Artwork(ChartEntry entry, string kind, double size, Func<bool> active)
    {
        var image = new Image { Stretch = Stretch.UniformToFill };
        var frame = new Grid { Width = size, Height = size, CornerRadius = new CornerRadius(size > 60 ? 10 : 6), Background = Brush("CardBackgroundFillColorDefaultBrush") };
        frame.Children.Add(new FontIcon { Glyph = kind switch { "artists" => "", "albums" => "", _ => "" }, FontSize = size / 3, Foreground = Brush("TextFillColorTertiaryBrush") });
        frame.Children.Add(image);
        if (kind == "artists") _ = PhotoAsync(image, entry.Name, active);
        else _ = CoverAsync(image, entry, kind, active);
        return frame;
    }

    private async Task CoverAsync(Image image, ChartEntry entry, string kind, Func<bool> active)
    {
        var urls = entry.Images;
        if (urls.Length == 0)
        {
            await artworkLookups.WaitAsync();
            try
            {
                if (!active()) return;
                urls = kind == "tracks" ? await ProfileCharts.TrackArtworkAsync(data.RequestAsync, entry.Artist, entry.Name) : await ProfileCharts.AlbumArtworkAsync(data.RequestAsync, entry.Artist, entry.Name);
            }
            finally { artworkLookups.Release(); }
        }
        if (urls.Length > 0) await LoadArtworkAsync(image, urls, active);
    }

    private async Task LoadArtworkAsync(Image image, IEnumerable<Uri> urls, Func<bool> active)
    {
        var bitmap = await ArtworkLoader.LoadAsync(urls, false, false, fetch, active);
        if (active() && bitmap != null) image.Source = bitmap;
    }

    private async Task PhotoAsync(Image image, string artist, Func<bool> active)
    {
        try
        {
            var bytes = await artistImages.PhotoAsync(artist, active);
            if (active() && bytes != null) image.Source = await ArtworkLoader.FromBytesAsync(bytes);
        }
        catch { }
    }

    /// One bar per month for the last 12 months, labelled with the month's first letter. The busiest month is
    /// highlighted, and the scale on the right has at most three values.
    private FrameworkElement MonthlyChart(List<MonthlyCount> months)
    {
        const double plot = 110;
        var ticks = MusicPresentation.AxisTicks(months.Count == 0 ? 0 : months.Max(m => m.Count));
        var top = (double)ticks[^1];
        var peak = months.Count > 0 && months.Max(m => m.Count) > 0 ? months.FindIndex(m => m.Count == months.Max(x => x.Count)) : -1;
        var chart = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 6, 0, 6) };
        chart.ColumnDefinitions.Add(new ColumnDefinition());
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = new GridLength(plot) });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var lines = new Grid();
        var axis = new Grid { Height = plot };
        foreach (var tick in ticks)
        {
            var offset = tick / top * plot;
            lines.Children.Add(new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, offset), Fill = Brush("DividerStrokeColorDefaultBrush") });
            axis.Children.Add(new TextBlock { Text = tick.ToString("N0", CultureInfo.CurrentCulture), FontSize = 11, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, Math.Max(0, offset - 7)), Foreground = Brush("TextFillColorSecondaryBrush") });
        }
        chart.Children.Add(lines);
        Grid.SetColumn(axis, 1); chart.Children.Add(axis);
        var bars = new Grid();
        var labels = new Grid();
        var accent = Brush("AccentFillColorDefaultBrush");
        for (var i = 0; i < months.Count; i++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            labels.ColumnDefinitions.Add(new ColumnDefinition());
            var month = months[i];
            var bar = new Rectangle
            {
                Height = Math.Max(month.Count > 0 ? 2 : 0, month.Count / top * plot), VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(3, 0, 3, 0), RadiusX = 2, RadiusY = 2, Fill = accent, Opacity = i == peak ? 1 : .35
            };
            var hit = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { bar } };
            var tip = $"{month.Start.ToString("MMMM yyyy", CultureInfo.CurrentCulture)}: {month.Count:N0} scrobbles";
            ToolTipService.SetToolTip(hit, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(hit, tip);
            Grid.SetColumn(hit, i); bars.Children.Add(hit);
            var letter = new TextBlock { Text = CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(month.Start.Month)[..1].ToUpper(CultureInfo.CurrentCulture), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush") };
            Grid.SetColumn(letter, i); labels.Children.Add(letter);
        }
        chart.Children.Add(bars);
        Grid.SetRow(labels, 1); chart.Children.Add(labels);
        return chart;
    }

    // Building blocks

    private static FrameworkElement Section(string title, FrameworkElement body) => new StackPanel
    {
        Spacing = 10,
        Children = { new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, body }
    };

    private static ProgressRing Spinner() => new() { IsActive = true, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center };

    private Button Clickable(FrameworkElement body, Uri url)
    {
        var button = new Button
        {
            Content = body, Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0)
        };
        button.Click += (_, _) => Open(url);
        return button;
    }

    /// 1,234 → 1.2K, 1,234,567 → 1.2M.
    public static string Compact(long value) => value switch
    {
        >= 1_000_000_000 => (value / 1e9).ToString("0.#", CultureInfo.CurrentCulture) + "B",
        >= 1_000_000 => (value / 1e6).ToString("0.#", CultureInfo.CurrentCulture) + "M",
        >= 1_000 => (value / 1e3).ToString("0.#", CultureInfo.CurrentCulture) + "K",
        _ => value.ToString(CultureInfo.CurrentCulture)
    };

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
