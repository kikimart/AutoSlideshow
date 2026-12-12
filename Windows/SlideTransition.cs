using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AutoSlideshow.Desktop;

internal sealed class SlideTransition
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(420);
    private readonly FrameworkElement front;
    private readonly Image current;
    private readonly FrameworkElement back;
    private readonly Image previous;
    private readonly Image currentSecond;
    private readonly Image previousSecond;
    private readonly DispatcherTimer settle = new() { Interval = Duration };

    public SlideTransition(FrameworkElement front, Image current, Image currentSecond,
        FrameworkElement back, Image previous, Image previousSecond)
    {
        this.front = front;
        this.current = current;
        this.back = back;
        this.previous = previous;
        this.currentSecond = currentSecond;
        this.previousSecond = previousSecond;
        settle.Tick += (_, _) => Finish();
    }

    public TimeSpan Present(ImageSource source, ImageSource? second, SlideEffect effect, int direction)
    {
        Finish();
        var outgoing = current.Source;
        var outgoingSecond = currentSecond.Source;
        current.Source = source;
        currentSecond.Source = second;
        if (outgoing is null || effect == SlideEffect.None)
            return TimeSpan.Zero;

        previous.Source = outgoing;
        previousSecond.Source = outgoingSecond;
        back.Visibility = Visibility.Visible;
        switch (effect)
        {
            case SlideEffect.PageTurn:
                // Hinge the outgoing page at its left or right edge as the incoming page is revealed.
                var scale = new ScaleTransform(1, 1);
                var skew = new SkewTransform();
                var fold = new TransformGroup();
                fold.Children.Add(scale);
                fold.Children.Add(skew);
                back.RenderTransformOrigin = new Point(direction > 0 ? 0 : 1, 0.5);
                back.RenderTransform = fold;
                Panel.SetZIndex(back, 1);
                Animate(scale, ScaleTransform.ScaleXProperty, 1, 0.035);
                Animate(skew, SkewTransform.AngleYProperty, 0, 12 * direction);
                Animate(back, UIElement.OpacityProperty, 1, 0);
                break;
            case SlideEffect.SlideUp:
                Slide(0, front.ActualHeight);
                break;
            case SlideEffect.SlideDown:
                Slide(0, -front.ActualHeight);
                break;
            case SlideEffect.SlideRight:
                Slide(-front.ActualWidth, 0);
                break;
            case SlideEffect.SlideLeft:
                Slide(front.ActualWidth, 0);
                break;
            case SlideEffect.Fade:
                Animate(front, UIElement.OpacityProperty, 0, 1);
                break;
            case SlideEffect.Zoom:
                var zoom = new ScaleTransform(1, 1);
                front.RenderTransformOrigin = new Point(0.5, 0.5);
                front.RenderTransform = zoom;
                Animate(zoom, ScaleTransform.ScaleXProperty, 0.90, 1);
                Animate(zoom, ScaleTransform.ScaleYProperty, 0.90, 1);
                Animate(front, UIElement.OpacityProperty, 0, 1);
                break;
        }
        settle.Start();
        return Duration;
    }

    public bool Finish()
    {
        if (!settle.IsEnabled)
            return false;

        settle.Stop();
        Reset(front);
        Reset(back);
        Panel.SetZIndex(back, 0);
        back.Visibility = Visibility.Collapsed;
        previous.Source = null;
        previousSecond.Source = null;
        return true;
    }

    public void Clear()
    {
        Finish();
        current.Source = null;
        currentSecond.Source = null;
    }

    private void Slide(double x, double y)
    {
        var transform = new TranslateTransform();
        front.RenderTransform = transform;
        if (x != 0)
            Animate(transform, TranslateTransform.XProperty, x, 0);
        if (y != 0)
            Animate(transform, TranslateTransform.YProperty, y, 0);
    }

    private static void Animate(IAnimatable target, DependencyProperty property, double from, double to) =>
        target.BeginAnimation(property, new DoubleAnimation(from, to, Duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });

    private static void Reset(FrameworkElement layer)
    {
        layer.BeginAnimation(UIElement.OpacityProperty, null);
        layer.RenderTransform = Transform.Identity;
        layer.RenderTransformOrigin = default;
    }
}
