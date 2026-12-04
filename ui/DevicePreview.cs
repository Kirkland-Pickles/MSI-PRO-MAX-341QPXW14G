using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace MonitorControl;

internal static class DevicePreview
{
    private const string FrontPhoto = "MonitorControl.Gallery.gallery-1.png";
    private static readonly Lazy<BitmapSource?> FrontFrame = new(() =>
        ReadPhoto(FrontPhoto) is { PixelWidth: 1800, PixelHeight: 1440 } front
            ? new CroppedBitmap(front, new Int32Rect(76, 225, 1648, 1032)) : null);

    public static FrameworkElement CreateLayout(string primary, string? secondary, double? split, int insetPosition, int insetSize,
        Point? customInset)
    {
        var screen = new Canvas { Width = 400, Height = 167 };
        double primaryWidth = screen.Width * (split ?? 1);
        AddArea(screen, primary, 0, 0, primaryWidth, screen.Height, "#273D52");
        if (secondary is not null)
        {
            double width = split.HasValue ? screen.Width - primaryWidth : Math.Clamp(insetSize, 0, 2) * 25 + 92;
            double height = split.HasValue ? screen.Height : width * 9 / 16;
            double left = split.HasValue ? primaryWidth : insetPosition is 1 or 3 ? screen.Width - width - 9 : 9;
            double top = split.HasValue ? 0 : insetPosition is 2 or 3 ? screen.Height - height - 9 : 9;
            if (!split.HasValue && insetPosition == 4 && customInset is { } position)
            {
                left = Math.Clamp(position.X / 50d, 0, 1) * (screen.Width - width);
                top = Math.Clamp(position.Y / 100d, 0, 1) * (screen.Height - height);
            }
            AddArea(screen, secondary, left, top, width, height, "#DB32485D");
        }
        return Frame(new Viewbox { Child = screen, Stretch = Stretch.Fill }, 3440d / 1440, true, 270);
    }

    public static FrameworkElement Frame(FrameworkElement screen, double aspect, bool useMonitorPhoto, double maxHeight)
    {
        FrameworkElement frame;
        if (useMonitorPhoto && FrontFrame.Value is { } photo)
        {
            const double scale = 640d / 1648;
            var canvas = new Canvas { Width = 640, Height = 1032 * scale };
            canvas.Children.Add(new Image { Source = photo, Width = canvas.Width, Height = canvas.Height, Stretch = Stretch.Fill });
            screen.Width = 1612 * scale;
            screen.Height = 677 * scale;
            Canvas.SetLeft(screen, 18 * scale);
            Canvas.SetTop(screen, 20 * scale);
            canvas.Children.Add(screen);
            frame = canvas;
        }
        else
        {
            screen.Width = 620;
            screen.Height = 620 / aspect;
            var cabinet = new Border { Child = screen, Padding = new Thickness(3), BorderThickness = new Thickness(1, 1, 1, 4),
            BorderBrush = new SolidColorBrush(Color.FromRgb(224, 225, 228)), CornerRadius = new CornerRadius(4) };
            var stand = new StackPanel();
            stand.Children.Add(cabinet);
            stand.Children.Add(new Rectangle { Width = 17, Height = 30, Fill = Brushes.Gainsboro });
            stand.Children.Add(new Rectangle { Width = 104, Height = 6, Fill = Brushes.Silver, RadiusX = 2, RadiusY = 2 });
            frame = stand;
        }
        return new Viewbox { Child = frame, MaxHeight = maxHeight, StretchDirection = StretchDirection.DownOnly };
    }

    private static void AddArea(Canvas screen, string title, double x, double y, double width, double height, string color)
    {
        var block = new Border
        {
            Width = width, Height = height, Background = (Brush)new BrushConverter().ConvertFromString(color)!,
            Child = new TextBlock { Text = title, Foreground = Brushes.White, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center }
        };
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        screen.Children.Add(block);
    }

    private static BitmapImage? ReadPhoto(string resource)
    {
        using var stream = typeof(DevicePreview).Assembly.GetManifestResourceStream(resource);
        if (stream is null)
            return null;
        var asset = new BitmapImage();
        asset.BeginInit();
        asset.CacheOption = BitmapCacheOption.OnLoad;
        asset.StreamSource = stream;
        asset.EndInit();
        asset.Freeze();
        return asset;
    }

    public static Image ConnectionPhoto() => new()
    {
        Source = FrontFrame.Value, MaxHeight = 156, Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 6)
    };
}
