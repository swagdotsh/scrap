using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json.Nodes;

namespace Scrap;

public sealed partial class MainWindow
{
    private readonly HttpClient artworkHttp = new() { Timeout = TimeSpan.FromSeconds(12) };
    private ArtistImages artistImages = null!;

    /// What the About section shows for one artist (or a whole collaboration's credit).
    private sealed record ArtistAbout(string Name, string Biography, long? UserPlays, long? TotalPlays, List<string> Tags,
        List<ChartEntry> TopTracks, List<ChartEntry> TopAlbums, List<string> Similar);

    /// About sections loaded for the current track, by artist. Each artist tab loads the first time it's opened.
    private readonly Dictionary<string, Task<ArtistAbout>> abouts = new(StringComparer.OrdinalIgnoreCase);
    private string aboutCredit = "";
    private int aboutRevision;
    private bool changingArtistTab;

    private void ClearDetails()
    {
        AlbumArtwork.Source = null;
        ArtistPortrait.Source = null;
        ArtistPortrait.Visibility = Visibility.Collapsed;
        ArtistSection.Visibility = Visibility.Collapsed;
        TrackDetails.Text = ""; ArtistHeading.Text = ""; ArtistBiography.Text = "";
        ArtistLinks.Children.Clear(); DetailsStatus.Text = "";
        TrackTags.Children.Clear(); ArtistTags.Children.Clear();
        ArtistTopTracks.Children.Clear(); ArtistTopAlbums.Children.Clear(); SimilarArtists.Children.Clear();
        SimilarScroll.ChangeView(0, null, null, true);
        abouts.Clear(); aboutCredit = "";
        changingArtistTab = true;
        ArtistTabs.Items.Clear();
        changingArtistTab = false;
        ArtistTabsScroll.Visibility = Visibility.Collapsed;
    }

    private async Task LoadDetailsAsync(int version)
    {
        var track = shown;
        if (track == null) { ClearDetails(); return; }
        var isRemote = shownRemote;
        var thumbnail = isRemote ? null : listener.Thumbnail;
        var remoteImages = isRemote && remote is { } other ? other.Images : [];
        ArtistSection.Visibility = Visibility.Visible;
        bool Active() => !closed && revision == version && shownRemote == isRemote && shown?.Title == track.Title && shown?.Artist == track.Artist && shown?.Album == track.Album;
        TrackDetails.Text = "Loading your listening history…";
        TrackTags.Children.Clear();
        long? artistCount = null, trackCount = null;
        var artistFinished = false; var trackFinished = false;
        void UpdateSummary()
        {
            if (Active() && artistFinished && trackFinished)
                TrackDetails.Text = MusicPresentation.ListeningSummary(track, artistCount, trackCount);
        }
        DetailsStatus.Text = "";

        async Task Part(string name, Func<Task> load)
        {
            try { await load(); }
            catch (Exception)
            {
                if (!Active()) return;
                DetailsStatus.Text += (DetailsStatus.Text.Length == 0 ? "" : "\n") + name + " unavailable. Use Refresh to retry.";
                if (name == "Artist biography") { ArtistBiography.Text = "Biography unavailable."; artistFinished = true; UpdateSummary(); }
                if (name == "Listening history") { trackFinished = true; UpdateSummary(); }
            }
        }

        var coverTask = Part("Album artwork", async () =>
        {
            BitmapImage? deviceCover = null;
            // With "last.fm artwork in Now Playing" on, last.fm's cover replaces the app's own, which is still used
            // when last.fm doesn't have one.
            var preferLastFm = lastFmArtwork;
            if (thumbnail != null)
            {
                try
                {
                    using var stream = await thumbnail.OpenReadAsync();
                    if (stream.Size > 0)
                    {
                        deviceCover = new BitmapImage { AutoPlay = animatedCovers };
                        await deviceCover.SetSourceAsync(stream);
                        if (!preferLastFm)
                        {
                            if (Active()) AlbumArtwork.Source = deviceCover;
                            if (animatedCovers && deviceCover.IsAnimatedBitmap) return;
                            if (!animatedCovers && !deviceCover.IsAnimatedBitmap) return;
                        }
                    }
                }
                catch { }
            }
            if (!Active() || !client.Configured || string.IsNullOrWhiteSpace(track.Album) && remoteImages.Length == 0)
            {
                if (preferLastFm && deviceCover != null && Active()) AlbumArtwork.Source = deviceCover;
                return;
            }
            var candidates = new List<Uri>();
            if (!string.IsNullOrWhiteSpace(track.Album))
            {
                try
                {
                    var album = await client.RequestAsync(new() { ["method"] = "album.getInfo", ["artist"] = track.Artist, ["album"] = track.Album });
                    candidates.AddRange(PreferredCovers.Prepend(MusicPresentation.ImageUrls(album["album"]?["image"]), track.Artist, track.Album));
                }
                catch when (remoteImages.Length > 0 || deviceCover != null) { }
            }
            candidates.AddRange(remoteImages);
            var bitmap = await ArtworkLoader.LoadAsync(candidates,
                animatedCovers, animatedCovers && preferAnimatedCovers, artworkHttp.GetByteArrayAsync, Active);
            if (Active()) AlbumArtwork.Source = bitmap ?? deviceCover;
        });

        // Collaborations get a tab per credited artist above About.
        aboutCredit = track.Artist;
        aboutRevision = version;
        var credited = MetadataCleanup.CreditedArtists(track.Artist, cleanup.ArtistsToPreserve);
        changingArtistTab = true;
        ArtistTabs.Items.Clear();
        if (credited.Count > 1)
        {
            ArtistTabs.Items.Add(new SelectorBarItem { Text = "All artists", Tag = "" });
            foreach (var name in credited) ArtistTabs.Items.Add(new SelectorBarItem { Text = name, Tag = name });
            ArtistTabs.SelectedItem = ArtistTabs.Items[0];
        }
        changingArtistTab = false;
        ArtistTabsScroll.Visibility = credited.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ShowAboutLoading(track.Artist);

        if (!client.Configured)
        {
            ArtistBiography.Text = "Add last.fm app credentials to load the biography.";
            TrackDetails.Text = "Listening history unavailable.";
            await coverTask;
            return;
        }
        var user = client.Username;
        var historyTask = Part("Listening history", async () =>
        {
            var args = new Dictionary<string, string> { ["method"] = "track.getInfo", ["artist"] = track.Artist, ["track"] = track.Title, ["autocorrect"] = "1" };
            if (user != null) args["username"] = user;
            var result = await client.RequestAsync(args);
            if (!Active()) return;
            trackCount = MusicPresentation.Count(result["track"]?["userplaycount"]);
            trackFinished = true; UpdateSummary();
        });
        var biographyTask = Part("Artist biography", async () =>
        {
            var about = await About(track.Artist);
            if (!Active()) return;
            artistCount = about.UserPlays;
            artistFinished = true; UpdateSummary();
            // When last.fm has no bio for the combined credit, open on the first artist's tab.
            if (credited.Count > 1 && about.Biography.Length == 0 && SelectedArtistTab() == "") ArtistTabs.SelectedItem = ArtistTabs.Items[1];
            else if (SelectedArtistTab() == "") RenderAbout(about);
        });
        var tagsTask = Part("Song tags", async () =>
        {
            var args = new Dictionary<string, string> { ["method"] = "track.getTopTags", ["artist"] = track.Artist, ["track"] = track.Title, ["autocorrect"] = "1" };
            var result = await client.RequestAsync(args);
            if (Active()) FillTags(TrackTags, result["toptags"]?["tag"]);
        });
        await Task.WhenAll(coverTask, historyTask, biographyTask, tagsTask);
    }

    private string SelectedArtistTab() => (ArtistTabs.SelectedItem as SelectorBarItem)?.Tag as string ?? "";

    private Task<ArtistAbout> About(string artist)
    {
        if (!abouts.TryGetValue(artist, out var task)) abouts[artist] = task = LoadAboutAsync(artist);
        return task;
    }

    private async void ArtistTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (changingArtistTab || sender.SelectedItem == null) return;
        var tab = SelectedArtistTab();
        var artist = tab.Length == 0 ? aboutCredit : tab;
        var version = aboutRevision;
        ShowAboutLoading(artist);
        try
        {
            var about = await About(artist);
            if (!closed && aboutRevision == version && SelectedArtistTab() == tab) RenderAbout(about);
        }
        catch (Exception)
        {
            if (!closed && aboutRevision == version && SelectedArtistTab() == tab) ArtistBiography.Text = "Biography unavailable. Use Refresh to retry.";
        }
    }

    /// An artist's bio, plays, tags, top tracks, top albums and similar artists.
    private async Task<ArtistAbout> LoadAboutAsync(string artist)
    {
        Dictionary<string, string> Query(string method, string? limit = null)
        {
            var args = new Dictionary<string, string> { ["method"] = method, ["artist"] = artist, ["autocorrect"] = "1" };
            if (client.Username is { } user) args["username"] = user;
            if (limit != null) args["limit"] = limit;
            return args;
        }
        async Task<JsonNode?> Optional(Dictionary<string, string> args) { try { return await client.RequestAsync(args); } catch { return null; } }
        var infoTask = client.RequestAsync(Query("artist.getInfo"));
        var tracksTask = Optional(Query("artist.getTopTracks", "5"));
        var albumsTask = Optional(Query("artist.getTopAlbums", "10"));
        var similarTask = Optional(Query("artist.getSimilar", "10"));
        var info = await infoTask;
        var row = info["artist"];
        var tracks = ProfileCharts.Entries((await tracksTask)?["toptracks"]?["track"], "tracks", 5);
        // Top albums leave out versions of an album already listed, like "(Deluxe)" or "[Explicit]".
        var albums = MusicPresentation.DistinctAlbums(ProfileCharts.Entries((await albumsTask)?["topalbums"]?["album"], "albums"), a => a.Name, artist).Take(5)
            .Select(a => a with { Images = PreferredCovers.Prepend(a.Images, a.Artist.Length > 0 ? a.Artist : artist, a.Name) }).ToList();
        for (var i = 0; i < tracks.Count; i++)
            if (tracks[i].Images.Length == 0) tracks[i] = tracks[i] with { Images = await ProfileCharts.TrackArtworkAsync(Request, tracks[i].Artist.Length > 0 ? tracks[i].Artist : artist, tracks[i].Name) };
        for (var i = 0; i < albums.Count; i++)
            if (albums[i].Images.Length == 0) albums[i] = albums[i] with { Images = await ProfileCharts.AlbumArtworkAsync(Request, albums[i].Artist.Length > 0 ? albums[i].Artist : artist, albums[i].Name) };
        var similar = LastFmClient.Rows((await similarTask)?["similarartists"]?["artist"]).Select(a => LastFmClient.Text(a["name"])).Where(n => n.Length > 0).ToList();
        var tags = LastFmClient.Rows(row?["tags"]?["tag"]).Select(t => LastFmClient.Text(t["name"])).Where(t => t.Length > 0).Take(7).ToList();
        return new(artist, MusicPresentation.Biography(LastFmClient.Text(row?["bio"]?["summary"])),
            MusicPresentation.Count(row?["stats"]?["userplaycount"]), MusicPresentation.Count(row?["stats"]?["playcount"]), tags, tracks, albums, similar);
    }

    private void ShowAboutLoading(string artist)
    {
        ArtistHeading.Text = "About " + artist;
        ArtistBiography.Text = "Loading artist biography…";
        ArtistPortrait.Source = null; ArtistPortrait.Visibility = Visibility.Collapsed;
        ArtistLinks.Children.Clear(); ArtistTags.Children.Clear();
        ArtistTopTracks.Children.Clear(); ArtistTopAlbums.Children.Clear(); SimilarArtists.Children.Clear();
        SimilarScroll.ChangeView(0, null, null, true);
    }

    private void RenderAbout(ArtistAbout about)
    {
        var version = aboutRevision;
        var tab = SelectedArtistTab();
        bool Active() => !closed && aboutRevision == version && SelectedArtistTab() == tab;
        ShowAboutLoading(about.Name);
        ArtistBiography.Text = about.Biography.Length > 0 ? about.Biography : "No biography available for this artist.";
        _ = LoadArtistPhotoAsync(about.Name, Active);
        var more = new HyperlinkButton { Content = "More about " + about.Name };
        more.Click += (_, _) => ShowPage(MusicItem.ForArtist(about.Name));
        ArtistLinks.Children.Add(more);
        if (about.TotalPlays is { } plays) ArtistLinks.Children.Add(new TextBlock { Text = $"{plays:N0} total plays on last.fm", VerticalAlignment = VerticalAlignment.Center, Opacity = .65 });
        if (artistImages.Configured) ArtistLinks.Children.Add(new HyperlinkButton { Content = "Artist images from Spotify", NavigateUri = new Uri("https://open.spotify.com/") });
        FillTags(ArtistTags, about.Tags);
        FillTop(ArtistTopTracks, about.TopTracks, "tracks", Active);
        FillTop(ArtistTopAlbums, about.TopAlbums, "albums", Active);
        foreach (var name in about.Similar)
        {
            var image = new Image { Width = 112, Height = 112, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
            var placeholder = new Grid { Width = 112, Height = 112, Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] };
            placeholder.Children.Add(new FontIcon { Glyph = "", FontSize = 36 }); placeholder.Children.Add(image);
            var card = new StackPanel { Width = 112, Spacing = 8 };
            card.Children.Add(placeholder);
            card.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
            var link = MusicLink(name, MusicPresentation.ArtistUrl(name)); link.Content = card;
            SimilarArtists.Children.Add(link);
            _ = LoadPortraitAsync(image, name, Active);
        }
        if (about.Similar.Count == 0) SimilarArtists.Children.Add(new TextBlock { Text = "No similar artists available.", Opacity = .65 });
    }

    private async Task LoadArtistPhotoAsync(string artist, Func<bool> active)
    {
        try
        {
            var image = await artistImages.PhotoAsync(artist, active);
            if (!active() || image == null) return;
            ArtistPortrait.Source = await ArtworkLoader.FromBytesAsync(image);
            ArtistPortrait.Visibility = Visibility.Visible;
        }
        catch { }
    }

    /// Top tracks or albums with their covers. Long names are left-aligned and cut off after 2 lines.
    private void FillTop(StackPanel panel, List<ChartEntry> entries, string kind, Func<bool> active)
    {
        foreach (var entry in entries)
        {
            var link = MusicLink(entry.Name, entry.Url);
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var cover = new Image { Width = 44, Height = 44, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
            var frame = new Grid { Width = 44, Height = 44, CornerRadius = new CornerRadius(4), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] };
            frame.Children.Add(new FontIcon { Glyph = kind == "albums" ? "" : "", FontSize = 16, Opacity = .5 });
            frame.Children.Add(cover);
            row.Children.Add(frame);
            if (entry.Images.Length > 0) _ = LoadStillArtworkAsync(cover, entry.Images, active);
            var name = new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Left };
            Grid.SetColumn(name, 1); row.Children.Add(name);
            link.Content = row;
            link.HorizontalContentAlignment = HorizontalAlignment.Left;
            panel.Children.Add(link);
        }
        if (panel.Children.Count == 0) panel.Children.Add(new TextBlock { Text = "No top " + kind + " available.", Opacity = .65 });
    }

    private async Task LoadStillArtworkAsync(Image image, IEnumerable<Uri> urls, Func<bool> active)
    {
        var bitmap = await ArtworkLoader.LoadAsync(urls, false, false, artworkHttp.GetByteArrayAsync, active);
        if (active()) image.Source = bitmap;
    }

    private HyperlinkButton MusicLink(string label, Uri destination)
    {
        var link = new HyperlinkButton
        {
            Content = label, HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6), Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
        };
        link.Click += (_, _) => OpenLink(destination);
        return link;
    }

    private void FillTags(StackPanel panel, JsonNode? tags) =>
        FillTags(panel, LastFmClient.Rows(tags).Select(t => LastFmClient.Text(t["name"])).Where(n => n.Length > 0).Take(7));

    private void FillTags(StackPanel panel, IEnumerable<string> tags)
    {
        panel.Children.Clear();
        foreach (var name in tags) panel.Children.Add(MusicLink(name, MusicPresentation.TagUrl(name)));
        if (panel.Children.Count == 0) panel.Children.Add(new TextBlock { Text = "No tags available.", Opacity = .65 });
    }
    private void PreviousSimilar(object sender, RoutedEventArgs e) => SimilarScroll.ChangeView(Math.Max(0, SimilarScroll.HorizontalOffset - 372), null, null);
    private void NextSimilar(object sender, RoutedEventArgs e) => SimilarScroll.ChangeView(Math.Min(SimilarScroll.ScrollableWidth, SimilarScroll.HorizontalOffset + 372), null, null);
}
