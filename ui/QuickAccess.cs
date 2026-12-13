using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace MonitorControl;

internal sealed class QuickAccess : IDisposable
{
    private readonly MainWindow settings;
    private readonly Window panel;
    private readonly Forms.NotifyIcon icon;
    private System.Drawing.Icon glyph;
    private string iconName = Appearance.TrayIcon;
    private readonly StackPanel controls = new();
    private readonly TextBlock status = new();
    private readonly TextBlock connection = new();
    private readonly Dictionary<string, Action<int?>> editors = new();
    private System.Drawing.Point anchor;
    private bool disposed;

    public QuickAccess(MainWindow settings)
    {
        this.settings = settings;
        panel = new Window
        {
            Title = "Monitor quick access", Width = 350, SizeToContent = SizeToContent.Height,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true,
            Style = (Style)Application.Current.FindResource(typeof(Window))
        };
        panel.Deactivated += (_, _) => { if (!disposed) Hide(); };
        panel.SizeChanged += (_, _) =>
        {
            if (panel.IsVisible && panel.Opacity > 0)
                PositionPanel();
        };
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                panel.Hide();
        };
        var content = new StackPanel();
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(16, 14, 16, 9) };
        var monitor = settings.Glyph("\uE7F4", 16);
        monitor.Margin = new Thickness(0, 0, 8, 0);
        header.Children.Add(monitor);
        header.Children.Add(new TextBlock { Text = "PRO MAX 341QPXW14G", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(header);
        content.Children.Add(new Border { Child = controls, Background = Resource("Surface"), BorderBrush = Resource("Border"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Margin = new Thickness(12, 0, 12, 12) });
        status.Foreground = Resource("Muted");
        status.FontSize = 12;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        status.TextWrapping = TextWrapping.NoWrap;
        status.Margin = new Thickness(16, 0, 16, 8);
        status.Visibility = Visibility.Collapsed;
        content.Children.Add(status);
        var footer = new DockPanel { LastChildFill = true, Margin = new Thickness(10, 1, 8, 1) };
        var preferences = FooterButton("\uE713", "Open settings", settings.ShowSettings);
        var refresh = FooterButton("\uE72C", "Check USB connection", settings.RefreshConnection);
        DockPanel.SetDock(preferences, Dock.Right);
        DockPanel.SetDock(refresh, Dock.Right);
        footer.Children.Add(preferences);
        footer.Children.Add(refresh);
        connection.Margin = new Thickness(6, 0, 0, 0);
        connection.Foreground = Resource("Muted");
        connection.FontSize = 12;
        connection.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(connection);
        content.Children.Add(new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Resource("Border") });
        panel.Content = new Border { Child = content, Background = Resource("Sidebar"),
            BorderBrush = Resource("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12) };

        using var trayResource = Application.GetResourceStream(
            new Uri($"/MonitorControl;component/{Appearance.TrayIcon}", UriKind.Relative)).Stream;
        glyph = new System.Drawing.Icon(trayResource, 16, 16);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open settings", null, (_, _) => settings.ShowSettings());
        menu.Items.Add("Exit", null, (_, _) => settings.ExitApplication());
        menu.Opening += (_, _) => panel.Hide();
        icon = new Forms.NotifyIcon { Text = "Open Monitor Control", Icon = glyph, ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                Toggle();
        };
    }

    private static Brush Resource(string name) => (Brush)Application.Current.FindResource(name);

    internal bool IsVisible => panel.IsVisible;

    private Button FooterButton(string glyph, string name, Action action)
    {
        var button = new Button { Content = settings.Glyph(glyph, 15), Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent, Width = 36, Height = 32, Padding = new Thickness(0), ToolTip = name };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    internal void Toggle()
    {
        if (panel.IsVisible)
        {
            panel.Hide();
            return;
        }
        Rebuild();
        anchor = Forms.Cursor.Position;
        panel.Opacity = 0;
        panel.Show();
        panel.UpdateLayout();
        PositionPanel();
        panel.Opacity = 1;
        FluentMotion.Enter((FrameworkElement)panel.Content);
        panel.Activate();
        settings.RefreshQuickAccess();
    }

    private void PositionPanel()
    {
        var area = Forms.Screen.FromPoint(anchor).WorkingArea;
        var handle = new WindowInteropHelper(panel).Handle;
        int dpi = (int)GetDpiForWindow(handle);
        var scale = Math.Max(dpi, 96) / 96d;
        int width = (int)Math.Ceiling(panel.ActualWidth * scale);
        int height = (int)Math.Ceiling(panel.ActualHeight * scale);
        var x = Math.Clamp(anchor.X - width / 2, area.Left + 8, Math.Max(area.Left + 8, area.Right - width - 8));
        var y = anchor.Y < area.Top ? area.Top + 8 : Math.Max(area.Top + 8, area.Bottom - height - 8);
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0015);
    }

    public void Hide()
    {
        if (panel.IsVisible)
            panel.Hide();
    }

    public void Refresh(bool rebuild)
    {
        if (!panel.IsVisible)
            return;
        if (rebuild)
            Rebuild();
        else
            settings.SyncQuickEditors(editors);
    }

    public void Report(string message, bool error)
    {
        status.Text = message;
        status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        status.ToolTip = message;
        status.Foreground = Resource(error ? "Error" : "Muted");
    }

    private void Rebuild()
    {
        controls.Children.Clear();
        editors.Clear();
        connection.Text = settings.ConnectionSummary;
        if (!settings.AddQuickSettings(controls, editors))
        {
            controls.Children.Add(new TextBlock { Text = settings.ConnectionHelp,
                Foreground = Resource("Muted"), Margin = new Thickness(12) });
        }
    }

    public void UpdateIcon()
    {
        var name = Appearance.TrayIcon;
        if (disposed || name == iconName) return;
        using var stream = Application.GetResourceStream(new Uri($"/MonitorControl;component/{name}", UriKind.Relative)).Stream;
        var previous = glyph;
        glyph = new System.Drawing.Icon(stream, 16, 16);
        icon.Icon = glyph;
        iconName = name;
        previous.Dispose();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        icon.Visible = false;
        icon.ContextMenuStrip?.Dispose();
        icon.Dispose();
        glyph.Dispose();
        panel.Close();
    }

    [DllImport("user32")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
