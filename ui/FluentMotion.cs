using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MonitorControl;

internal static class FluentMotion
{
    public static void Enter(FrameworkElement element, double offset = 8)
    {
        if (!SystemParameters.ClientAreaAnimation)
            return;
        var shift = new TranslateTransform();
        element.RenderTransform = shift;
        var move = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        move.KeyFrames.Add(new DiscreteDoubleKeyFrame(offset, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        move.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(155)),
            new KeySpline(.08, .65, .26, 1)));
        shift.BeginAnimation(TranslateTransform.YProperty, move);
        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(.3, 1, TimeSpan.FromMilliseconds(110)) { FillBehavior = FillBehavior.Stop });
    }
}
