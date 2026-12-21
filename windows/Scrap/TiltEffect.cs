using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System.Power;

namespace Scrap;

/// The big cover or artist photo on artist, album, song and tag pages turns in 3D toward the pointer while it's over
/// it, with a glare that follows, and springs back flat when the pointer leaves. Off when Settings > General > Tilt
/// artwork is off, while battery saver is on, and when animation effects are off in Windows.
public static class ArtworkTilt
{
    public const double MaxAngle = 12;
    private static bool? enabled;

    public static bool Enabled
    {
        get => enabled ??= LocalStore.Load("tilt-artwork.json", true);
        set { enabled = value; LocalStore.Save("tilt-artwork.json", value); }
    }

    public static bool BatterySaver
    {
        get { try { return PowerManager.EnergySaverStatus == EnergySaverStatus.On; } catch { return false; } }
    }

    public static bool AnimationsOff
    {
        get { try { return !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch { return false; } }
    }

    public static bool Active => Enabled && !BatterySaver && !AnimationsOff;

    /// Puts `frame` in a hover area that stays still while the frame turns underneath it, so the tilt doesn't
    /// flicker at the edges.
    public static FrameworkElement Wrap(Grid frame)
    {
        var area = new Grid { HorizontalAlignment = frame.HorizontalAlignment, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        area.Children.Add(frame);
        var projection = new PlaneProjection();
        frame.Projection = projection;
        var glare = new Rectangle
        {
            IsHitTestVisible = false, Opacity = 0,
            Fill = new LinearGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(56, 255, 255, 255), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 255, 255, 255), Offset = 0.55 }
                }
            }
        };
        frame.Children.Add(glare);
        // A spring that runs every frame, so the artwork always moves on from where it is. (Restarting a
        // storyboard on every pointer move snapped it back to flat first.)
        double angleX = 0, angleY = 0, speedX = 0, speedY = 0, targetX = 0, targetY = 0;
        var hovering = false;
        var animating = false;
        var lastFrame = TimeSpan.Zero;

        void Step(object? sender, object args)
        {
            var now = ((RenderingEventArgs)args).RenderingTime;
            var dt = lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - lastFrame).TotalSeconds, 0, 1 / 30.0);
            lastFrame = now;
            // Quick and steady while following the pointer; slower and a little bouncy when settling back flat.
            var stiffness = hovering ? 320.0 : 170.0;
            var damping = 2 * Math.Sqrt(stiffness) * (hovering ? 0.9 : 0.55);
            speedX += (stiffness * (targetX - angleX) - damping * speedX) * dt;
            speedY += (stiffness * (targetY - angleY) - damping * speedY) * dt;
            angleX += speedX * dt;
            angleY += speedY * dt;
            var settled = Math.Abs(targetX - angleX) < 0.02 && Math.Abs(targetY - angleY) < 0.02 && Math.Abs(speedX) < 0.05 && Math.Abs(speedY) < 0.05;
            if (settled) { angleX = targetX; angleY = targetY; speedX = speedY = 0; }
            projection.RotationX = angleX;
            projection.RotationY = angleY;
            glare.Opacity = Math.Min(1, Math.Max(Math.Abs(angleX), Math.Abs(angleY)) / MaxAngle * 1.5);
            if (settled && !hovering) Stop();
        }

        void Start()
        {
            if (animating) return;
            animating = true;
            lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += Step;
        }

        void Stop()
        {
            if (!animating) return;
            animating = false;
            CompositionTarget.Rendering -= Step;
        }

        void Release()
        {
            hovering = false;
            targetX = targetY = 0;
            Start();
        }

        area.PointerMoved += (_, e) =>
        {
            if (!Active || area.ActualWidth <= 0 || area.ActualHeight <= 0) { if (hovering) Release(); return; }
            // Measured against the hover area, which doesn't turn, so the tilt can't feed back into itself.
            var point = e.GetCurrentPoint(area).Position;
            var x = Math.Clamp(point.X / area.ActualWidth * 2 - 1, -1, 1);
            var y = Math.Clamp(point.Y / area.ActualHeight * 2 - 1, -1, 1);
            hovering = true;
            // The side under the pointer turns away, like pressing on the artwork.
            targetX = -y * MaxAngle;
            targetY = x * MaxAngle;
            if (glare.Fill is LinearGradientBrush brush)
            {
                brush.StartPoint = new Point(0.5 - x * 0.5, 0.5 - y * 0.5 - 0.5);
                brush.EndPoint = new Point(1.1 - x * 0.5, 1.1 - y * 0.5);
            }
            Start();
        };
        area.PointerExited += (_, _) => Release();
        area.PointerCanceled += (_, _) => Release();
        area.PointerCaptureLost += (_, _) => Release();
        area.Unloaded += (_, _) =>
        {
            Stop();
            hovering = false;
            angleX = angleY = speedX = speedY = targetX = targetY = 0;
            projection.RotationX = projection.RotationY = 0;
            glare.Opacity = 0;
        };
        return area;
    }
}
