using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MonitorControl;

public partial class MainWindow
{
    private void RenderHdrCurve()
    {
        if (!IsOnline || snapshot?.Curve is not { } curve ||
            curve.Points.Length != 14 || curve.Levels.Length != 14 || curve.Limits.Length != 14)
            return;

        var card = Card("Custom HDR curve", collapsible: true);
        var body = new StackPanel { Margin = new Thickness(16, 10, 16, 14) };
        card.Children.Add(body);
        var hint = Text("Adjust luminance for each window size. The graph starts with your last curve sent from this app, or MSI’s defaults.", 13, "Muted");
        hint.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(hint);
        var graph = new Canvas { Height = 155, Background = Brush("Background"), ClipToBounds = true };
        AutomationProperties.SetName(graph, "Preview of HDR luminance by window size");
        body.Children.Add(graph);
        var limits = new Polyline { Stroke = Brush("Muted"), StrokeThickness = 1, StrokeDashArray = new([3, 4]) };
        var response = new Polyline { Stroke = Brush("Accent"), StrokeThickness = 2 };
        graph.Children.Add(limits);
        graph.Children.Add(response);
        var sliders = new List<Slider>();
        var controls = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 10, -4, 0) };
        body.Children.Add(controls);
        for (int index = 0; index < curve.Levels.Length; index++)
        {
            var row = new Grid { Margin = new Thickness(4, 4, 4, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            var label = Text($"{curve.Levels[index]}%", 12);
            label.VerticalAlignment = VerticalAlignment.Center;
            Put(row, label, 0);
            var slider = new Slider { Minimum = 311, Maximum = curve.Limits[index], Value = curve.Points[index],
                TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 10 };
            AutomationProperties.SetName(slider, $"Luminance at {curve.Levels[index]} percent window size");
            var number = Text($"{slider.Value:0} nits", 12, "Muted");
            number.HorizontalAlignment = HorizontalAlignment.Right;
            number.VerticalAlignment = VerticalAlignment.Center;
            slider.ValueChanged += (_, _) =>
            {
                number.Text = $"{slider.Value:0} nits";
                Redraw();
            };
            sliders.Add(slider);
            Put(row, slider, 1);
            Put(row, number, 2);
            controls.Children.Add(row);
        }
        graph.SizeChanged += (_, _) => Redraw();

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(ActionButton("Reset points", () =>
        {
            for (int index = 0; index < sliders.Count; index++)
                sliders[index].Value = curve.Limits[index];
        }));
        var save = ActionButton("Apply HDR curve", () =>
        {
            if (closed || closeWhenSaved || PictureModePending || !IsOnline ||
                writing?.HdrCurve is not null || requests.Any(request => request.HdrCurve is not null))
                return;
            Flush();
            Enqueue(new(HdrCurve: new(curve.Kind, sliders.Select(slider => (int)slider.Value).ToArray())));
        });
        save.Margin = new Thickness(8, 0, 0, 0);
        footer.Children.Add(save);
        body.Children.Add(footer);

        void Redraw()
        {
            double width = Math.Max(0, graph.ActualWidth - 24);
            double height = Math.Max(0, graph.ActualHeight - 18);
            double maximum = curve.Limits.Max();
            Point Position(int index, double luminance) => new(12 + width * curve.Levels[index] / 75,
                9 + height * (maximum - luminance) / maximum);
            limits.Points = new PointCollection(curve.Limits.Select((value, index) => Position(index, value)));
            response.Points = new PointCollection(sliders.Select((slider, index) => Position(index, slider.Value)));
        }
    }
}
