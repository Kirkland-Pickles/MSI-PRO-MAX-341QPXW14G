using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorControl;

internal static class Appearance
{
    public static bool Dark { get; private set; } = true;
    public static bool Contrast { get; private set; }
    public static bool Changed => Dark == UsesLightTheme("AppsUseLightTheme") || Contrast != SystemParameters.HighContrast;
    public static string TrayIcon => UsesLightTheme("SystemUsesLightTheme") ? "tray-light.ico" : "tray.ico";

    private static bool UsesLightTheme(string value) =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            value, 0) is int light && light != 0;

    public static void Apply(ResourceDictionary resources)
    {
        Contrast = SystemParameters.HighContrast;
        Dark = !UsesLightTheme("AppsUseLightTheme");
        var windowIcon = Dark ? "tray.ico" : "tray-light.ico";
        resources["MonitorIcon"] = new BitmapImage(new Uri($"pack://application:,,,/MonitorControl;component/{windowIcon}"));
        (string Name, string Dark, string Light)[] palette =
        [
            ("Background", "#1B1D29", "#F3F5F9"),
            ("Sidebar", "#1D1E21", "#F3F4F6"),
            ("Surface", "#262938", "#FBFCFE"),
            ("CardFill", "#0FFFFFFF", "#B5FFFFFF"),
            ("CardStroke", "#14FFFFFF", "#16000000"),
            ("Raised", "#353744", "#FFFFFF"),
            ("Border", "#333645", "#E4E6ED"),
            ("ControlStroke", "#434654", "#DADDE5"),
            ("Text", "#F5F6FA", "#171A22"),
            ("Muted", "#C3C6D1", "#535868"),
            ("OnAccent", "#07222D", "#FFFFFF"),
            ("Error", "#FFB5A8", "#A21A16"),
            ("SliderRail", "#7F8496", "#818797"),
            ("ThumbSurface", "#383C4C", "#FFFFFF"),
            ("InputFill", "#292C3A", "#FFFFFF"),
            ("InputHover", "#2E3240", "#FFFFFF"),
            ("InputFocused", "#202331", "#FFFFFF"),
            ("InputUnderline", "#8C91A2", "#777D8D"),
            ("SearchFill", "#0FFFFFFF", "#D9FFFFFF"),
            ("SearchHover", "#15FFFFFF", "#FFFFFFFF"),
            ("SearchFocus", "#1D1E21", "#FFFFFF"),
            ("SearchStroke", "#1FFFFFFF", "#21000000"),
            ("PopupSurface", "#2C2F40", "#FCFDFF"),
            ("SwitchStroke", "#7F8493", "#6A6F7D"),
            ("SwitchThumb", "#D1D4DF", "#525969"),
            ("ScrollThumb", "#747988", "#838897"),
            ("ScrollThumbHover", "#A9AEBD", "#555C6D"),
            ("HoverFill", "#0FFFFFFF", "#0A172038"),
            ("PressedFill", "#09FFFFFF", "#10172038"),
            ("SelectionFill", "#13FFFFFF", "#0D172038"),
            ("NavigationHover", "#10FFFFFF", "#0B172038"),
            ("NavigationSelection", "#14FFFFFF", "#10172038")
        ];
        foreach (var (name, dark, light) in palette)
        {
            var color = !Contrast ? (Color)ColorConverter.ConvertFromString(Dark ? dark : light) : name switch
            {
                "Text" or "Muted" or "Error" or "InputUnderline" or "SwitchStroke" or "SwitchThumb" or "ControlStroke" or
                    "Border" or "CardStroke" or "SliderRail" or "ScrollThumb" or "ScrollThumbHover" => SystemColors.WindowTextColor,
                "OnAccent" => SystemColors.HighlightTextColor,
                "HoverFill" or "PressedFill" or "SelectionFill" or "NavigationHover" or "NavigationSelection" => SystemColors.ControlColor,
                _ => SystemColors.WindowColor
            };
            UpdateBrush(resources, name, color);
        }
        ApplyAccent(resources);

        var backdrop = new RadialGradientBrush
        {
            Center = new Point(.53, .52), GradientOrigin = new Point(.51, .62), RadiusX = .74, RadiusY = 1.05
        };
        backdrop.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(Dark ? "#1A1D32" : "#EFF2FA"), 0));
        backdrop.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(Dark ? "#1B1E29" : "#F3F5F9"), .68));
        backdrop.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(Dark ? "#1E1F22" : "#F5F6F8"), 1));
        resources["WindowBackdrop"] = Contrast ? SystemColors.WindowBrush : backdrop;
        resources["PopupTransition"] = SystemParameters.ClientAreaAnimation ? System.Windows.Controls.Primitives.PopupAnimation.Fade :
            System.Windows.Controls.Primitives.PopupAnimation.None;
    }

    public static void ApplyAccent(ResourceDictionary resources)
    {
        var accent = Contrast ? SystemColors.HighlightColor : Dark ? SystemColors.AccentColorLight2 : SystemColors.AccentColorDark1;
        var hover = Contrast ? SystemColors.HighlightColor : Dark ? SystemColors.AccentColorLight3 : SystemColors.AccentColor;
        UpdateBrush(resources, "Accent", accent);
        UpdateBrush(resources, "AccentHover", hover);
        UpdateBrush(resources, "SelectionText", Color.FromArgb(85, accent.R, accent.G, accent.B));

    }

    private static void UpdateBrush(ResourceDictionary resources, string name, Color color)
    {
            if (resources[name] is SolidColorBrush { IsFrozen: false } existing)
                existing.Color = color;
            else
                resources[name] = new SolidColorBrush(color);
    }
}
