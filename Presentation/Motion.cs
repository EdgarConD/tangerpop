using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ChineseView.Presentation;

/// <summary>
/// The short animations of the windows. Each one starts away from the final state and ends in it,
/// so without them, as Windows can ask, everything is already in its place.
/// </summary>
public static class Motion
{
    private static readonly IEasingFunction Settle = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static bool _isHeld;

    /// <summary>Goes a little too far, and comes back.</summary>
    public static readonly IEasingFunction Bounce = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };

    /// <summary>For the tests, in place of what Windows says.</summary>
    public static bool? Simulated { get; set; }

    /// <summary>For the recordings of the tests, which need more time for each picture. Twice as slow is 2.</summary>
    public static double Pace { get; set; } = 1;

    public static TimeSpan Last(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds * Pace);

    public static bool IsOn => !_isHeld && (Simulated ?? SystemParameters.ClientAreaAnimation);

    /// <summary>What the action shows is in its place at once.</summary>
    public static void Hold(Action action)
    {
        _isHeld = true;
        try
        {
            action();
        }
        finally
        {
            _isHeld = false;
        }
    }

    /// <summary>Fades in while it rises to its place.</summary>
    public static void Appear(UIElement element, double rise = 8, int delay = 0)
    {
        if (!IsOn) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, Create(rise, 0, 220, delay));
        element.BeginAnimation(UIElement.OpacityProperty, Create(0, 1, 180, delay));
    }

    /// <summary>The next page comes from one side.</summary>
    public static void Enter(UIElement element, double distance)
    {
        if (!IsOn) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.XProperty, Create(distance, 0, 340));
        element.BeginAnimation(UIElement.OpacityProperty, Create(0, 1, 260, 60));
    }

    /// <summary>The previous page goes to the other side. Without animations, it is gone at once.</summary>
    public static void Leave(UIElement element, double distance, Action gone)
    {
        if (!IsOn)
        {
            gone();
            return;
        }

        var move = new TranslateTransform();
        element.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.XProperty, Create(0, distance, 200));
        // The last page that left also ended hidden.
        element.BeginAnimation(UIElement.OpacityProperty, null);
        Hide(element, 160, gone);
    }

    /// <summary>Goes away, changes and comes back from below. A later change can come before this one ends.</summary>
    public static void Swap(UIElement element, Action change)
    {
        if (!IsOn)
        {
            change();
            return;
        }

        var move = new TranslateTransform();
        element.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, Create(0, -10, 150));
        Hide(element, 140, () =>
        {
            change();
            Appear(element, 14);
        });
    }

    private static void Hide(UIElement element, int duration, Action hidden)
    {
        // It stays hidden until the next animation.
        var hide = new DoubleAnimation(0, Last(duration));
        hide.Completed += (_, _) => hidden();
        element.BeginAnimation(UIElement.OpacityProperty, hide);
    }

    /// <summary>Several steps, each with its time from the start in milliseconds.</summary>
    /// <param name="ease">Of the last step. The others settle.</param>
    public static void Play(IAnimatable target, DependencyProperty property, IEasingFunction? ease, params (int Time, double Value)[] steps)
    {
        if (!IsOn) return;
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        var last = -1;
        for (var index = 0; index < steps.Length; index++)
        {
            var (time, value) = steps[index];
            if (time == last) continue;
            last = time;
            var at = KeyTime.FromTimeSpan(Last(time));
            animation.KeyFrames.Add(index == 0
                ? new DiscreteDoubleKeyFrame(value, at)
                : new EasingDoubleKeyFrame(value, at, index == steps.Length - 1 ? ease ?? Settle : Settle));
        }

        target.BeginAnimation(property, animation);
    }

    /// <summary>Moves from where it was. The element is already in its new place.</summary>
    public static void SlideFrom(UIElement element, double distance)
    {
        if (!IsOn) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.XProperty, Create(distance, 0, 170));
    }

    public static void Fade(UIElement element, double from, double to, int duration = 220)
    {
        if (IsOn) element.BeginAnimation(UIElement.OpacityProperty, Create(from, to, duration));
    }

    /// <summary>Grows, or shrinks, to its size.</summary>
    public static void ScaleFrom(UIElement element, double from, int duration = 260, bool bounces = false)
    {
        if (!IsOn) return;
        var scale = new ScaleTransform();
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;
        var ease = bounces ? Bounce : Settle;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Create(from, 1, duration, ease: ease));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Create(from, 1, duration, ease: ease));
    }

    /// <summary>A bar that grows from its base.</summary>
    public static void Grow(UIElement bar, int delay)
    {
        if (!IsOn) return;
        var scale = new ScaleTransform();
        bar.RenderTransformOrigin = new Point(0.5, 1);
        bar.RenderTransform = scale;
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Create(0, 1, 420, delay));
    }

    /// <summary>A ring that leaves the element and disappears. The rest of the time it is not visible.</summary>
    public static void Pulse(UIElement ring)
    {
        if (!IsOn) return;
        var scale = new ScaleTransform();
        ring.RenderTransformOrigin = new Point(0.5, 0.5);
        ring.RenderTransform = scale;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Create(1, 1.35, 520));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Create(1, 1.35, 520));
        ring.BeginAnimation(UIElement.OpacityProperty, Create(0.7, 0, 520));
    }

    /// <summary>The parts of a template that change, once it is on the screen.</summary>
    public static T? FindPart<T>(Control control, string name) where T : class => control.Template?.FindName(name, control) as T;

    private static DoubleAnimationUsingKeyFrames Create(double from, double to, int duration, int delay = 0, IEasingFunction? ease = null)
    {
        // Waiting is part of the animation: before a delayed one, the final state would be seen for a moment.
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0) animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(Last(delay))));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(Last(delay + duration)), ease ?? Settle));
        return animation;
    }
}
