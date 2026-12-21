using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace Scrap;

public sealed partial class MainWindow
{
    /// Small white-on-black "last.fm pro" tag after the name, for Pro subscribers.
    private static FrameworkElement ProBadge()
    {
        var badge = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Black), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 2),
            Child = new TextBlock { Text = "last.fm pro", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(badge, "last.fm Pro member");
        return badge;
    }

    // Period pace: This week, This month and This year compared with the whole previous one.

    private Border AddPaceCard()
    {
        var card = new Border
        {
            Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(10), Background = Resource("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Resource("ControlStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
            Child = new ProgressRing { IsActive = true, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center }
        };
        ResultsPanel.Children.Add(card);
        return card;
    }

    private async Task FillPaceAsync(Border card, string user, string key, Func<bool> active)
    {
        PeriodPace? pace;
        try { pace = await PeriodPace.LoadAsync(Request, user, key, DateTime.Now); }
        catch { pace = null; }
        if (!active()) return;
        if (pace == null)
        {
            card.Child = new TextBlock { Text = "Couldn't load your scrobbles for this period.", Foreground = Resource("TextFillColorSecondaryBrush") };
            return;
        }
        var panel = new StackPanel { Spacing = 12 };
        var count = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        count.Children.Add(new TextBlock { Text = pace.CurrentCount.ToString("N0", CultureInfo.CurrentCulture), FontSize = 36, FontWeight = FontWeights.Bold });
        count.Children.Add(new TextBlock { Text = "scrobbles", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8), Foreground = Resource("TextFillColorSecondaryBrush") });
        panel.Children.Add(new StackPanel { Spacing = 2, Children = { count, new TextBlock { Text = pace.Summary, TextWrapping = TextWrapping.Wrap } } });
        var bars = new StackPanel { Spacing = 10 };
        bars.Children.Add(new TextBlock { Text = "Avg. scrobbles per day", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Resource("TextFillColorSecondaryBrush") });
        var top = Math.Max(Math.Max(pace.CurrentAverage, pace.PreviousAverage), 0.1);
        bars.Children.Add(PaceBar(pace.CurrentLabel, pace.CurrentAverage, pace.CurrentAverage / top, true));
        bars.Children.Add(PaceBar(pace.PreviousLabel, pace.PreviousAverage, pace.PreviousAverage / top, false));
        panel.Children.Add(bars);
        card.Child = panel;
    }

    private FrameworkElement PaceBar(string label, double value, double fraction, bool highlighted)
    {
        var text = value.ToString("0.#", CultureInfo.CurrentCulture);
        var fill = Math.Clamp(fraction, 0.02, 1);
        var track = new Grid { Height = 12, VerticalAlignment = VerticalAlignment.Center };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fill, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - fill + 0.0001, GridUnitType.Star) });
        track.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = Resource(highlighted ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDisabledBrush") });
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        row.Children.Add(track);
        var number = new TextBlock
        {
            Text = text, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = Resource(highlighted ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush")
        };
        Grid.SetColumn(number, 1); row.Children.Add(number);
        var bar = new StackPanel { Spacing = 5 };
        bar.Children.Add(new TextBlock
        {
            Text = label, FontWeight = highlighted ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Resource(highlighted ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush")
        });
        bar.Children.Add(row);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, $"{label}, {text} scrobbles per day");
        return bar;
    }

    // Friends

    /// "Now playing" with a small animated waveform right next to it.
    private FrameworkElement NowPlayingLine()
    {
        var accent = Resource("AccentTextFillColorPrimaryBrush");
        var wave = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        var animate = !ArtworkTilt.AnimationsOff;
        var board = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        var heights = new[] { 0.5, 1.0, 0.7, 0.9 };
        for (var i = 0; i < heights.Length; i++)
        {
            var scale = new ScaleTransform { ScaleY = heights[i] };
            wave.Children.Add(new Rectangle
            {
                Width = 2.5, Height = 12, RadiusX = 1.25, RadiusY = 1.25, Fill = accent, VerticalAlignment = VerticalAlignment.Bottom,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 1), RenderTransform = scale
            });
            if (!animate) continue;
            var animation = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(i * 140), RepeatBehavior = RepeatBehavior.Forever };
            animation.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = heights[i] });
            animation.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(320), Value = 0.25 });
            animation.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(640), Value = 1 });
            animation.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(960), Value = heights[i] });
            Storyboard.SetTarget(animation, scale);
            Storyboard.SetTargetProperty(animation, "ScaleY");
            board.Children.Add(animation);
        }
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        line.Children.Add(wave);
        line.Children.Add(new TextBlock { Text = "Now playing", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = accent });
        if (animate)
        {
            line.Loaded += (_, _) => board.Begin();
            line.Unloaded += (_, _) => board.Stop();
        }
        return line;
    }
}
