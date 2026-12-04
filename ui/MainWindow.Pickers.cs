using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MonitorControl;

public partial class MainWindow
{
    private Window PickerWindow(string title, FrameworkElement content) => new()
    {
        Owner = this, Title = title, Content = content, ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 440,
        SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
        Background = Brush("Surface"), Icon = Icon
    };

    private string? AskName(string title, string label, string initial, Func<string, bool> available)
    {
        var body = new StackPanel { Margin = new Thickness(20) };
        var dialog = PickerWindow(title, body);
        body.Children.Add(Text(label));
        var input = new TextBox { Text = initial, MaxLength = 64, Margin = new Thickness(0, 6, 0, 8) };
        AutomationProperties.SetName(input, label);
        body.Children.Add(input);
        var error = Text("That name is already in use.", 12, "Error");
        body.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var save = new Button { Content = "Save", IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        body.Children.Add(buttons);
        void Validate()
        {
            var value = input.Text.Trim();
            var duplicate = value.Length > 0 && !available(value);
            error.Visibility = duplicate ? Visibility.Visible : Visibility.Collapsed;
            save.IsEnabled = value.Length > 0 && !duplicate;
        }
        Validate();
        input.TextChanged += (_, _) => Validate();
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private string? ChooseRunningApp(string name)
    {
        var body = new StackPanel { Margin = new Thickness(20) };
        var dialog = PickerWindow($"Link an app to {name}", body);
        body.Children.Add(Text("Running apps", 16, weight: FontWeights.SemiBold));
        var list = new StackPanel();
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320, Margin = new Thickness(0, 10, 0, 12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        string? selected = null;
        var own = new WindowInteropHelper(this).Handle;
        var paths = DesktopSettings.OpenWindows(own).Select(item => DesktopSettings.ApplicationPath(item.Handle))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase);
        foreach (var path in paths)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            try
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is not null)
                    row.Children.Add(new Image { Source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(20, 20)), Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0) });
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            row.Children.Add(Text(Path.GetFileNameWithoutExtension(path)));
            var button = ActionButton(row, () => { selected = path; dialog.DialogResult = true; });
            AutomationProperties.SetName(button, Path.GetFileName(path));
            button.ToolTip = path;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            list.Children.Add(button);
        }
        if (list.Children.Count == 0) list.Children.Add(Text("No running apps found.", 13, "Muted"));
        body.Children.Add(ActionButton("Browse for EXE…", () =>
        {
            var file = new OpenFileDialog { Filter = "Windows executable (*.exe)|*.exe" };
            if (file.ShowDialog(dialog) == true) { selected = file.FileName; dialog.DialogResult = true; }
        }));
        return dialog.ShowDialog() == true ? selected : null;
    }
}
