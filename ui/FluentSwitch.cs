using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MonitorControl;

internal sealed class FluentSwitch : CheckBox
{
    private TranslateTransform? offset;
    private double Position => IsChecked == true ? 20 : 0;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("Knob") is FrameworkElement knob)
            knob.RenderTransform = offset = new TranslateTransform(Position, 0);
    }

    protected override void OnChecked(RoutedEventArgs e)
    {
        base.OnChecked(e);
        UpdateKnob();
    }

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        base.OnUnchecked(e);
        UpdateKnob();
    }

    private void UpdateKnob()
    {
        if (offset is null)
            return;
        double start = offset.X;
        offset.X = Position;
        if (SystemParameters.ClientAreaAnimation && IsLoaded && IsVisible)
            offset.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(start, Position, TimeSpan.FromMilliseconds(145))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        else
            offset.BeginAnimation(TranslateTransform.XProperty, null);
    }
}
