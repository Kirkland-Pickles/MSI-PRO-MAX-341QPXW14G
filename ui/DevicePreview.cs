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
    private const string PhotoResource = "MonitorControl.Gallery.";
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

    public static FrameworkElement Explore(Action back)
    {
        var box = new DockPanel { Margin = new Thickness(34, 24, 34, 18) };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 11) };
        var backButton = Arrow("\uE72B", "Back to settings");
        backButton.Click += (_, _) => back();
        header.Children.Add(backButton);
        header.Children.Add(new TextBlock { Text = "PRO MAX 341QPXW14G", FontSize = 28, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(header, Dock.Top);
        box.Children.Add(header);

        box.Children.Add(CreateGallery());
        return box;
    }

    private static FrameworkElement CreateGallery()
    {
        (string Name, string File, Int32Rect Crop)[] views =
        [
            ("Front angle", "gallery-4.png", new(230, 58, 1340, 1326)),
            ("Front", "store-6.png", new(66, 101, 892, 619)),
            ("Side", "store-11.png", new(377, 34, 270, 754)),
            ("Rear", "gallery-3.png", new(64, 136, 1672, 1188)),
            ("Rear angle", "store-10.png", new(150, 34, 724, 754))
        ];
        var gallery = new DockPanel();
        var toolbar = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
        var viewport = new PhotoViewport();
        var zoomControls = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        AddZoomButton("−", "Zoom out", () => viewport.ZoomBy(1 / PhotoViewport.Step));
        AddZoomButton("+", "Zoom in", () => viewport.ZoomBy(PhotoViewport.Step));
        AddZoomButton("Actual size", "Actual size", viewport.ActualSize);
        AddZoomButton("Fit", "Fit to window", viewport.Fit);
        DockPanel.SetDock(zoomControls, Dock.Right);
        toolbar.Children.Add(zoomControls);
        var choices = new WrapPanel();
        toolbar.Children.Add(choices);
        DockPanel.SetDock(toolbar, Dock.Bottom);
        gallery.Children.Add(toolbar);

        var surface = new Border
        {
            Child = viewport, Padding = new Thickness(12), ClipToBounds = true,
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1)
        };
        surface.SetResourceReference(Border.BackgroundProperty, "CardFill");
        surface.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
        gallery.Children.Add(surface);

        void AddZoomButton(string label, string name, Action action)
        {
            var button = new Button
            {
                Content = label, MinWidth = 33, Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 4, 4), ToolTip = name
            };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => action();
            zoomControls.Children.Add(button);
        }

        Button? selected = null;
        foreach (var (name, file, crop) in views)
        {
            if (ReadPhoto(PhotoResource + file) is not { } original)
                continue;
            var bitmap = new CroppedBitmap(original, crop);
            bitmap.Freeze();
            var thumbnail = new Image { Source = bitmap, Width = 66, Height = 39, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(thumbnail, BitmapScalingMode.HighQuality);
            var tile = new StackPanel();
            tile.Children.Add(thumbnail);
            tile.Children.Add(new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            var button = new Button { Content = tile, Padding = new Thickness(6, 4, 6, 3), Margin = new Thickness(0, 0, 5, 4) };
            AutomationProperties.SetName(button, name);
            void Select()
            {
                if (selected is not null)
                {
                    selected.ClearValue(Control.BorderBrushProperty);
                    AutomationProperties.SetItemStatus(selected, "");
                }
                selected = button;
                button.SetResourceReference(Control.BorderBrushProperty, "Accent");
                AutomationProperties.SetItemStatus(button, "Selected");
                viewport.SetPhoto(bitmap, $"MSI PRO MAX 341QPXW14G, {name.ToLowerInvariant()}");
            }
            button.Click += (_, _) => Select();
            choices.Children.Add(button);
            if (selected is null)
                Select();
        }
        if (selected is null)
        {
            toolbar.Visibility = Visibility.Collapsed;
            surface.Child = new TextBlock
            {
                Text = "Product photos aren’t included in this build.",
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }
        return gallery;
    }

    private sealed class PhotoViewport : ScrollViewer
    {
        public const double Step = 1.25;
        private readonly Image photo = new() { Stretch = Stretch.Uniform };
        private Point dragStart;
        private Vector dragOffset;

        public PhotoViewport()
        {
            Content = photo;
            HorizontalContentAlignment = HorizontalAlignment.Center;
            VerticalContentAlignment = VerticalAlignment.Center;
            RenderOptions.SetBitmapScalingMode(photo, BitmapScalingMode.HighQuality);
            AutomationProperties.SetName(this, "Monitor photo viewer");
            AutomationProperties.SetHelpText(this, "Scroll to zoom. Drag to pan at higher magnification.");
            ScrollChanged += (_, _) => photo.Cursor = CanPan ? Cursors.Hand : Cursors.Arrow;
            photo.MouseLeftButtonDown += StartPan;
            photo.MouseMove += Pan;
            photo.MouseLeftButtonUp += (_, _) => photo.ReleaseMouseCapture();
            Fit();
        }

        private bool CanPan => ScrollableWidth > 0 || ScrollableHeight > 0;
        private Point Center => new(ActualWidth / 2, ActualHeight / 2);

        public void SetPhoto(BitmapSource bitmap, string name)
        {
            photo.Source = bitmap;
            AutomationProperties.SetName(photo, name);
            Fit();
        }

        public void Fit()
        {
            photo.ReleaseMouseCapture();
            HorizontalScrollBarVisibility = VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            photo.Width = photo.Height = double.NaN;
            ScrollToHorizontalOffset(0);
            ScrollToVerticalOffset(0);
        }

        public void ActualSize() => SetScale(1 / VisualTreeHelper.GetDpi(this).DpiScaleX, Center);

        public void ZoomBy(double factor) => ZoomBy(factor, Center);

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            ZoomBy(Math.Pow(Step, e.Delta / 120d), e.GetPosition(this));
            e.Handled = true;
        }

        private void ZoomBy(double factor, Point anchor)
        {
            if (photo.Source is not BitmapSource bitmap || photo.ActualWidth <= 0)
                return;
            double fit = Math.Min(ActualWidth / bitmap.PixelWidth, ActualHeight / bitmap.PixelHeight);
            double scale = (double.IsNaN(photo.Width) ? fit : photo.Width / bitmap.PixelWidth) * factor;
            if (factor < 1 && scale <= fit)
                Fit();
            else
                SetScale(Math.Min(scale, 4 / VisualTreeHelper.GetDpi(this).DpiScaleX), anchor);
        }

        private void SetScale(double scale, Point anchor)
        {
            if (photo.Source is not BitmapSource bitmap || photo.ActualWidth <= 0 || photo.ActualHeight <= 0)
                return;
            var point = TranslatePoint(anchor, photo);
            double x = Math.Clamp(point.X / photo.ActualWidth, 0, 1);
            double y = Math.Clamp(point.Y / photo.ActualHeight, 0, 1);
            HorizontalScrollBarVisibility = VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            photo.Width = bitmap.PixelWidth * scale;
            photo.Height = bitmap.PixelHeight * scale;
            ScrollToHorizontalOffset(x * photo.Width - anchor.X);
            ScrollToVerticalOffset(y * photo.Height - anchor.Y);
        }

        private void StartPan(object sender, MouseButtonEventArgs e)
        {
            if (!CanPan || !photo.CaptureMouse())
                return;
            dragStart = e.GetPosition(this);
            dragOffset = new(HorizontalOffset, VerticalOffset);
            e.Handled = true;
        }

        private void Pan(object sender, MouseEventArgs e)
        {
            if (!photo.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed)
                return;
            Vector delta = e.GetPosition(this) - dragStart;
            ScrollToHorizontalOffset(dragOffset.X - delta.X);
            ScrollToVerticalOffset(dragOffset.Y - delta.Y);
        }
    }

    private static Button Arrow(string glyph, string name)
    {
        var button = new Button { Content = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 12, MinWidth = 32, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0), ToolTip = name };
        AutomationProperties.SetName(button, name);
        return button;
    }
}
