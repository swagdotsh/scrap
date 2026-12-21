using Microsoft.UI.Xaml;
using Windows.System.Power;

namespace Scrap;

public sealed partial class MainWindow
{
    private bool lastFmArtwork;

    // Settings > General: Your listens, Tilt artwork and last.fm artwork in Now Playing

    private void InitializeListens()
    {
        YourListens.Shared.CustomNames = () => cleanup.ArtistsToPreserve;
        YourListens.Shared.Changed += banner => DispatcherQueue.TryEnqueue(() => { if (!closed) { RenderListensBanner(banner); RenderListensSettings(); } });
        PreferredCovers.CurrentUser = () => client.Connected ? client.Username : null;
        if (notifier != null) ListensReminderCheck.IsChecked = notifier.ListensReminders;
        lastFmArtwork = LocalStore.Load("lastfm-now-playing-artwork.json", false);
        LastFmArtworkCheck.IsChecked = lastFmArtwork;
        TiltArtworkCheck.IsChecked = ArtworkTilt.Enabled;
        try { PowerManager.EnergySaverStatusChanged += (_, _) => DispatcherQueue.TryEnqueue(RenderTiltNote); } catch { }
        RenderTiltNote();
        RenderListensSettings();
        RefreshPreferredCovers();
    }

    private void RenderListensSettings()
    {
        var index = YourListens.Shared.Index(client.Connected ? client.Username : null);
        ListensScanButton.Content = YourListens.Shared.IsScanning ? "Scanning…" : index == null ? "Scan library" : "Rescan library";
        ListensScanButton.IsEnabled = !YourListens.Shared.IsScanning && client.Connected;
        ListensScannedText.Text = index == null ? "" : "Last scanned " + index.ScannedAt.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
    }

    private async void ScanListens(object sender, RoutedEventArgs e)
    {
        if (!client.Connected || client.Username is not { } user) return;
        await YourListens.Shared.ScanAsync(Request, user);
    }

    /// The capsule at the top of the window while the library is scanned, then "Your listens are ready" or
    /// "Couldn't scan your library" for a moment.
    private void RenderListensBanner(YourListens.Banner? banner)
    {
        ListensBanner.Visibility = banner == null ? Visibility.Collapsed : Visibility.Visible;
        if (banner == null) return;
        var scanning = banner.Kind == YourListens.BannerKind.Scanning;
        ListensBannerRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        ListensBannerRing.Value = banner.Progress;
        ListensBannerIcon.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible;
        ListensBannerIcon.Glyph = banner.Kind == YourListens.BannerKind.Done ? "\uE73E" : "\uE7BA";
        ListensBannerIcon.Foreground = Resource(banner.Kind == YourListens.BannerKind.Done ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush");
        ListensBannerText.Text = banner.Kind switch
        {
            YourListens.BannerKind.Scanning => $"Scanning your library… {(int)(banner.Progress * 100)}%",
            YourListens.BannerKind.Done => "Your listens are ready",
            _ => "Couldn't scan your library"
        };
    }

    private void TiltPreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        try { ArtworkTilt.Enabled = TiltArtworkCheck.IsChecked == true; } catch (Exception ex) { ShowError(ex); }
    }

    private void RenderTiltNote()
    {
        if (closed) return;
        var batterySaver = ArtworkTilt.BatterySaver;
        var animationsOff = ArtworkTilt.AnimationsOff;
        TiltArtworkCheck.IsEnabled = !batterySaver && !animationsOff;
        TiltArtworkNote.Text = batterySaver ? "Unavailable while battery saver is on."
            : animationsOff ? "Unavailable while animation effects are off in Windows settings."
            : "Album covers and artist photos on artist, album, song and tag pages turn in 3D toward your pointer.";
    }

    /// last.fm Pro members' preferred album covers, refreshed every 6 hours.
    private void RefreshPreferredCovers()
    {
        if (client.Connected && client.Username is { } user) _ = PreferredCovers.LoadAsync(Request, user);
    }
}
