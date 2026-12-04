using System.Text.RegularExpressions;

namespace MonitorControl;

internal sealed record Section(string Title, string[] Keys, string? Tab = null);
internal sealed record Page(string Name, string Hint, string Icon, Section[] Sections);

internal static class Settings
{
    public const string SavedSettingsPage = "Saved settings";
    public const string InputsPage = "Inputs & KVM";
    public static readonly Dictionary<string, string[]> PictureModes = new()
    {
        ["CreatorMode"] = ["Eco", "Native", "Premium Color", "FPS", "Racing", "RTS", "RPG", "Black & White", "sRGB",
            "Adobe RGB", "Display P3", "DCI-P3 Cinema", "BT.709", "BT.2020", "DICOM"],
        ["HDRMode"] = ["PQ-D65 (User 1)", "PQ-D65 (User 2)", "PQ-D65 (True Black)", "PQ-D65 (Peak Bri.)",
            "PQ P3-DCI", "PQ BT.2100", "HLG P3-D65", "HLG P3-DCI", "HLG BT.2100"]
    };
    public static readonly int[] CreatorSlots = [0, 1, 8, 9, 10, 11, 12, 13, 14, 7];

    public static readonly Page[] Pages =
    [
        new("Image", "", "E7F8",
        [
            new("Picture adjustments", ["ScreenSize", "Brightness", "SDRBrightness", "CornerUniformity",
                "Contrast", "Sharpness", "ImageEnhancement", "LowBlueLightOnOff"], "Picture"),
            new("Automatic picture", ["AIVisionOnOff", "AIBrightnessOnOff", "AIBrightnessCustomize", "AILightSensorOnOff"], "Picture"),
            new("Color", ["Gamma", "Saturation", "Hue", "MColor", "ColorWeaknessSetting", "ColorWeaknessProtanopia",
                "ColorWeaknessDeuteranopia", "ColorWeaknessTritanopia"], "Color"),
            new("White balance", ["ColorTemp", "ColorTempCusR", "ColorTempCusG", "ColorTempCusB"], "Color"),
            new("Six-axis color", ["SixAxisCusR", "SixAxisCusG", "SixAxisCusB", "SixAxisCusC", "SixAxisCusM", "SixAxisCusY"], "Color"),
            new("Dual Gamut View", ["DualGamutViewOnOff", "DualGamutViewLeft", "DualGamutViewRight"], "Color"),
            new("HDR", ["DisplayHDR"], "HDR")
        ]),
        new(InputsPage, "Choose the video source and the USB port that receives your connected devices.", "E968",
        [
            new("Video input", ["InputSource", "AutoScan", "TypeCPDCharge", "HDMI2_1", "DSCOnOff", "AdaptiveSyncOnOff", "HDMICECOnOff"]),
        ]),
        new("PIP/PBP", "Configure the inset or split-screen source.", "E8A9",
        [
            new("Picture in picture", ["PIPOnOff", "PIPSubInput", "PIPSubSize", "PIPSubRatio", "PIPShowOn"]),
            new("Picture by picture", ["PBPOnOff", "PBPSubInput", "PBPLayOut"])
        ]),
        new("OLED Care", "Manage screen protection and dimming.", "E72E",
        [
            new("Panel protection", ["PixelShift", "ProtectNotice", "FlickerReduction"], "Panel care"),
            new("Static screen", ["StaticScreenDetectionOnOff", "StaticScreenDetectionStartingIn",
                "StaticScreenDetectionTimeRequired", "StaticScreenDetectionReducingLevel"], "Panel care"),
            new("Static elements", ["MultiLogoDetectionOnOff", "MultiLogoDetectionReducingLevel", "TaskbarDetectionOnOff",
                "TaskbarDetectionReducingLevel", "BoundaryDetectionOnOff", "BoundaryDetectionReducingLevel",
                "MultiIconDetectionOnOff", "MultiIconDetectionReducingLevel", "VSplitDetectionOnOff", "VSplitterReducingLevel"], "Dimming"),
            new("Automatic dimming", ["AutoDimControlOnOff", "AutoDimStartingSpeed", "AutoDimReducingSpeed", "AutoDimReducingLevel"], "Dimming")
        ]),
        new("Presence sensor", "Choose how the monitor responds when you approach, leave, or look away.", "E77B",
        [
            new("AI Care", ["AICareOnOff", "AICareActMode", "AICareWoAOnOff", "AICareWoATimeSetting",
                "AICareLockonLeaveOnOff", "AICareLockonLeaveTimeSetting", "MSIWidgetOutOfSeat", "AICareAdaptiveDimOnOff"]),
        ]),
        new("On-screen display", "Set up the monitor menu, timer, widgets and visual guides.", "E7F4",
        [
            new("Monitor menu", ["OSDTransparency", "OSDTimeOut", "Information"], "Menu & indicators"),
            new("Refresh rate counter", ["RefreshRateOnOff", "RefreshRateShowOn"], "Menu & indicators"),
            new("Timer", ["TimerOnOff", "TimerAdjSelection", "TimerShowOn",
                "TimerAdjTimer1Min", "TimerAdjTimer1Sec", "TimerAdjTimer2Min", "TimerAdjTimer2Sec",
                "TimerAdjTimer3Min", "TimerAdjTimer3Sec", "TimerAdjTimer4Min", "TimerAdjTimer4Sec"], "Timer & widgets"),
            new("Monitor widgets", ["MSIWidgetImageHold", "MSIWidgetPomodorosOnOff", "MSIWidgetPomodorosWorkTime",
                "MSIWidgetPomodorosBreakTime", "MSIWidgetKidsModeOnOff", "MSIWidgetKidsModeLearnTime",
                "MSIWidgetKidsModeFunTime", "MSIWidgetProtectInform", "MSIWidgetShowcase"], "Timer & widgets"),
            new("Composition guides", ["StandardGuides", "GoldenRatio", "PhotographyGrids", "LayoutGrids"], "Composition guides")
        ]),
        new("General", "Set app, audio, and monitor power preferences.", "E713",
        [
            new("Audio", ["AudioVolume", "AudioMute"]),
            new("Power", ["PowerLEDOnOff", "UltraLowPowerOnOff"])
        ]),
        new("Shortcuts", "", "E765", [new("Navi Key", ["NaviKeyUp", "NaviKeyDown", "NavKeyLeft", "NavKeyRight"])]),
        new("Windows settings", "", "E8A7", []),
        new(SavedSettingsPage, "Save presets, link apps and manage picture profiles.", "E8A5", []),
        new("Firmware", "", "E896", [])
    ];

    public static readonly Dictionary<string, string> Inputs = new()
    {
        ["hdmi1"] = "HDMI 1", ["hdmi2"] = "HDMI 2", ["dp"] = "DisplayPort",
        ["usb-c1"] = "USB-C 1", ["usb-c2"] = "USB-C 2"
    };

    public static readonly Dictionary<string, string> Ports = new()
    {
        ["usb-b"] = "USB-B", ["usb-c1"] = "USB-C 1", ["usb-c2"] = "USB-C 2"
    };

    public static readonly Dictionary<string, string> Help = new()
    {
        ["DualGamutViewOnOff"] = "Compare two color gamuts on the same screen.",
        ["SDRBrightness"] = "Dynamic brightness varies with how much of the screen is bright. Uniform keeps brightness steady.",
        ["CornerUniformity"] = "Adjust how evenly the screen is lit from the center to the corners.",
        ["MColor"] = "Adjust the monitor’s colors for a closer match to a MacBook display.",
        ["ColorWeaknessSetting"] = "Choose a color filter for red, green, or blue color vision.",
        ["DisplayHDR"] = "Choose how the panel handles highlights with an HDR signal.",
        ["AdaptiveSyncOnOff"] = "Synchronize refresh timing with compatible sources.",
        ["PIPOnOff"] = "Show a second input inside the primary image.",
        ["AutoScan"] = "Looks for a live video signal when the current input goes idle.",
        ["HDMICECOnOff"] = "Lets compatible HDMI devices coordinate power with the monitor.",
        ["AICareAdaptiveDimOnOff"] = "Dims the panel when the sensor detects that you looked away.",
        ["PBPOnOff"] = "Show two inputs side by side.",
        ["Information"] = "Shows the active input and signal details on the monitor.",
        ["AICareActMode"] = "Choose whether the monitor or Windows handles presence actions.",
        ["PixelShift"] = "Sets how often the panel shifts the image to distribute wear.",
        ["ProtectNotice"] = "Auto shows the reminder after 4 hours of accumulated panel use. Usage 24 hrs shows it after 24 hours.",
        ["DSCOnOff"] = "Display Stream Compression helps carry high-resolution, high-refresh video. Turn it off to use PIP or PBP.",
        ["FlickerReduction"] = "OLED Anti-Flicker PRO narrows the variable refresh range to reduce noticeable flicker.",
        ["StaticScreenDetectionOnOff"] = "Lowers panel brightness when an image stays still.",
        ["MultiLogoDetectionOnOff"] = "Dims persistent logos to reduce uneven OLED wear.",
        ["BoundaryDetectionOnOff"] = "Reduces brightness around persistent borders between areas of the screen.",
        ["MultiIconDetectionOnOff"] = "Reduces the brightness of icons that remain in the same place.",
        ["VSplitDetectionOnOff"] = "Reduces brightness around a persistent vertical boundary, such as between tiled windows.",
        ["AIBrightnessOnOff"] = "Adjusts brightness using the monitor’s ambient light sensor. Custom adjusts the automatic curve.",
        ["AILightSensorOnOff"] = "Adjusts the display’s color temperature to match the light around the monitor.",
        ["MSIWidgetImageHold"] = "Freezes the current frame on the monitor. Turn it off to return to live video.",
        ["MSIWidgetPomodorosOnOff"] = "Alternates work and break timers. Hold the center of the Navi Key for about three seconds to exit.",
        ["MSIWidgetKidsModeOnOff"] = "Alternates Learn Time and Fun Time. Hold the center of the Navi Key for about three seconds to exit.",
        ["MSIWidgetProtectInform"] = "Shows a notice after the monitor finishes panel protection in power-saving mode.",
        ["MSIWidgetOutOfSeat"] = "Shows an out-of-seat message when the presence sensor’s Lock on Leave is active.",
        ["MSIWidgetShowcase"] = "Plays the built-in monitor demo. Hold the center of the Navi Key for about three seconds to exit."
    };

    public static readonly string[] AvailabilityInputs = ["DSCOnOff", "PIPOnOff", "PBPOnOff", "AdaptiveSyncOnOff",
        "ColorTemp", "ColorWeaknessSetting", "AICareOnOff", "AICareActMode", "AIBrightnessOnOff", "AILightSensorOnOff",
        "TimerOnOff", "RefreshRateOnOff", "MSIWidgetKidsModeOnOff", "MSIWidgetPomodorosOnOff", "AutoDimControlOnOff",
        "AICareWoAOnOff", "AICareLockonLeaveOnOff", "DualGamutViewOnOff", "StaticScreenDetectionOnOff",
        "MultiLogoDetectionOnOff", "MultiIconDetectionOnOff", "TaskbarDetectionOnOff", "BoundaryDetectionOnOff",
        "VSplitDetectionOnOff", "PIPShowOn", "PBPLayOut", "TimerShowOn", "RefreshRateShowOn"];

    public static readonly Dictionary<string, string> DependentControls = new()
    {
        ["DualGamutViewLeft"] = "DualGamutViewOnOff", ["DualGamutViewRight"] = "DualGamutViewOnOff",
        ["StaticScreenDetectionStartingIn"] = "StaticScreenDetectionOnOff",
        ["StaticScreenDetectionTimeRequired"] = "StaticScreenDetectionOnOff",
        ["StaticScreenDetectionReducingLevel"] = "StaticScreenDetectionOnOff",
        ["MultiLogoDetectionReducingLevel"] = "MultiLogoDetectionOnOff",
        ["MultiIconDetectionReducingLevel"] = "MultiIconDetectionOnOff",
        ["TaskbarDetectionReducingLevel"] = "TaskbarDetectionOnOff",
        ["BoundaryDetectionReducingLevel"] = "BoundaryDetectionOnOff",
        ["VSplitterReducingLevel"] = "VSplitDetectionOnOff", ["AutoDimReducingLevel"] = "AutoDimControlOnOff"
    };

    public static string WhyUnavailable(string key, MonitorSnapshot snapshot)
    {
        int? ValueOf(string field) => snapshot.Values.GetValueOrDefault(field);
        if (DependentControls.TryGetValue(key, out var parent) && ValueOf(parent) == 0)
            return $"Turn on {Label(parent)} to change this setting.";
        var picture = key.StartsWith("PIP", StringComparison.Ordinal) || key.StartsWith("PBP", StringComparison.Ordinal);
        if (picture && ValueOf("DSCOnOff") == 1)
            return $"Display Stream Compression is on. Turn off DSC under {InputsPage} to use PIP or PBP.";
        if (picture && !key.EndsWith("OnOff", StringComparison.Ordinal))
        {
            var mode = key[..3];
            if (ValueOf(mode + "OnOff") == 0)
                return $"Turn on {mode} to change this setting.";
        }
        if (key == "PIPOnOff" && ValueOf("PBPOnOff") == 1)
            return "Turn off PBP before enabling PIP.";
        if (key == "PBPOnOff" && ValueOf("PIPOnOff") == 1)
            return "Turn off PIP before enabling PBP.";
        return key switch
        {
            "PIPOnOff" or "PBPOnOff" => "This layout is unavailable with the current signal. Check DSC and the other picture layout.",
            "DisplayHDR" when snapshot.Hdr == false => "Enable HDR for this display in Windows. The monitor is receiving SDR.",
            "DisplayHDR" => "DisplayHDR requires an HDR input signal.",
            "FlickerReduction" when ValueOf("AdaptiveSyncOnOff") == 0 => "Turn on Adaptive-Sync to use OLED Anti-Flicker PRO.",
            "ColorTempCusR" or "ColorTempCusG" or "ColorTempCusB" when ValueOf("ColorTemp") is not 7 => "Select Custom color temperature to adjust individual gains.",
            "Brightness" when ValueOf("AIBrightnessOnOff") is > 0 => "AI Brightness is adjusting brightness automatically. Turn it off for manual control.",
            "ColorTemp" or "LowBlueLightOnOff" when ValueOf("AILightSensorOnOff") == 1 => "Turn off AI Light Sensor to adjust this setting.",
            "Hue" or "Saturation" when ValueOf("ColorWeaknessSetting") is > 0 => "Turn off Color Weakness to adjust hue or saturation.",
            "AICareAdaptiveDimOnOff" when ValueOf("AICareActMode") == 0 => "Adaptive dimming is controlled by Windows in System Mode. Switch to Monitor Mode to set it here.",
            "AICareWoATimeSetting" when ValueOf("AICareWoAOnOff") == 0 => "Turn on Wake on approach to set its delay.",
            "AICareLockonLeaveTimeSetting" when ValueOf("AICareLockonLeaveOnOff") == 0 => "Turn on Lock on leave to set its delay.",
            "MSIWidgetOutOfSeat" when ValueOf("AICareLockonLeaveOnOff") == 0 => "Turn on Lock on leave to use the out-of-seat message.",
            _ when key.StartsWith("AICare", StringComparison.Ordinal) && ValueOf("AICareOnOff") == 0 => "Turn on Presence detection to access this setting.",
            "AIBrightnessCustomize" when ValueOf("AIBrightnessOnOff") != 2 => "Set AI Brightness to Custom to adjust its curve.",
            "MSIWidgetKidsModeLearnTime" or "MSIWidgetKidsModeFunTime" when ValueOf("MSIWidgetKidsModeOnOff") == 0 => "Turn on Kids Mode to edit its timers.",
            "MSIWidgetPomodorosWorkTime" or "MSIWidgetPomodorosBreakTime" when ValueOf("MSIWidgetPomodorosOnOff") == 0 => "Turn on Pomodoros to edit its timers.",
            "AutoDimStartingSpeed" or "AutoDimReducingSpeed" when ValueOf("AutoDimControlOnOff") == 0 => "Turn on automatic dimming to change its speed.",
            "RefreshRateShowOn" when ValueOf("RefreshRateOnOff") == 0 => "Turn on the refresh rate indicator to choose its position.",
            "TimerShowOn" when ValueOf("TimerOnOff") == 0 => "Turn on the timer to choose its position.",
            "AdaptiveSyncOnOff" or "HDMICECOnOff" when ValueOf("PIPOnOff") == 1 || ValueOf("PBPOnOff") == 1 => "Turn off PIP or PBP to use this control.",
            _ => "The monitor has disabled this setting. Availability can change with the active input, picture mode, or related settings."
        };
    }

    public static bool IsToggle(string key) => key is not ("AICareActMode" or "HDMI2_1" or "PIPSubRatio" or
        "ProtectNotice" or "AutoDimStartingSpeed" or "AutoDimReducingSpeed" or "SDRBrightness" or
        "StaticScreenDetectionStartingIn" or "StaticScreenDetectionTimeRequired");

    public static bool IsNaviKey(string key) => key is "NaviKeyUp" or "NaviKeyDown" or "NavKeyLeft" or "NavKeyRight";

    public static string SectionIcon(string title) => title switch
    {
        "Picture adjustments" => "\uEB9F",
        "Color" or "Six-axis color" or "White balance" => "\uE790",
        "HDR" => "\uE706",
        "Timer" => "\uE916",
        "Composition guides" => "\uE80A",
        "AI Care" => "\uE77B",
        "Audio" => "\uE767",
        "Panel protection" => "\uE72E",
        "Video input" or "Picture in picture" or "Picture by picture" => "\uE7F8",
        "USB upstream assignments" => "\uE88E",
        "Installed version" => "\uE896",
        _ => "\uE713"
    };

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["NaviKeyUp"] = "Up", ["NaviKeyDown"] = "Down", ["NavKeyLeft"] = "Left", ["NavKeyRight"] = "Right",
        ["TimerAdjSelection"] = "Timer preset",
        ["DSCOnOff"] = "Display Stream Compression (DSC)", ["FlickerReduction"] = "OLED Anti-Flicker PRO",
        ["LowBlueLightOnOff"] = "Low blue light", ["ColorTempCusR"] = "Red gain",
        ["ColorTempCusG"] = "Green gain", ["ColorTempCusB"] = "Blue gain",
        ["SixAxisCusR"] = "Red", ["SixAxisCusG"] = "Green", ["SixAxisCusB"] = "Blue",
        ["SixAxisCusC"] = "Cyan", ["SixAxisCusM"] = "Magenta", ["SixAxisCusY"] = "Yellow",
        ["AICareOnOff"] = "Presence detection", ["AICareActMode"] = "Active mode",
        ["AICareWoAOnOff"] = "Wake on approach", ["AICareWoATimeSetting"] = "Wake delay",
        ["AICareLockonLeaveOnOff"] = "Lock on leave", ["AICareLockonLeaveTimeSetting"] = "Lock delay",
        ["AICareAdaptiveDimOnOff"] = "Adaptive dimming", ["AIVisionOnOff"] = "AI Vision (Sharpening)",
        ["AIBrightnessOnOff"] = "AI brightness mode", ["AIBrightnessCustomize"] = "Custom AI brightness",
        ["AILightSensorOnOff"] = "Ambient light sensor", ["OSDTimeOut"] = "Menu timeout",
        ["OSDTransparency"] = "Menu transparency", ["AudioVolume"] = "Speaker volume",
        ["AudioMute"] = "Mute speakers", ["PowerLEDOnOff"] = "Power indicator",
        ["InputSource"] = "Active input", ["TypeCPDCharge"] = "USB-C charging",
        ["PIPOnOff"] = "Enable picture in picture", ["PBPOnOff"] = "Enable picture by picture",
        ["PIPSubSize"] = "Inset size", ["PIPSubInput"] = "Inset input", ["PBPSubInput"] = "Secondary input",
        ["PIPSubRatio"] = "Inset aspect ratio", ["PIPShowOn"] = "Inset position",
        ["ScreenSize"] = "Aspect ratio", ["ColorTemp"] = "Color temperature", ["DisplayHDR"] = "DisplayHDR",
        ["PBPLayOut"] = "Split layout", ["HDMI2_1"] = "HDMI compatibility", ["Information"] = "Info on screen",
        ["ProtectNotice"] = "Panel protection reminder", ["HDMICECOnOff"] = "HDMI-CEC",
        ["DSCOnOff"] = "Display Stream Compression", ["RefreshRateOnOff"] = "Refresh rate counter",
        ["RefreshRateShowOn"] = "Counter position",
        ["SDRBrightness"] = "SDR brightness behavior", ["MColor"] = "M-Color", ["CornerUniformity"] = "Corner uniformity",
        ["DualGamutViewLeft"] = "Current gamut (left)", ["DualGamutViewRight"] = "Reference gamut (right)",
        ["ColorWeaknessSetting"] = "Color Weakness",
        ["StaticScreenDetectionStartingIn"] = "Detection delay", ["StaticScreenDetectionTimeRequired"] = "Dimming duration",
        ["StaticScreenDetectionReducingLevel"] = "Static screen reduction", ["MultiLogoDetectionReducingLevel"] = "Logo reduction",
        ["TaskbarDetectionReducingLevel"] = "Taskbar reduction", ["BoundaryDetectionReducingLevel"] = "Boundary reduction",
        ["MultiIconDetectionReducingLevel"] = "Icon reduction", ["VSplitterReducingLevel"] = "Vertical split reduction",
        ["AutoDimReducingLevel"] = "Dimming level",
        ["TimerShowOn"] = "Timer position", ["MSIWidgetPomodorosOnOff"] = "Focus timer",
        ["MSIWidgetOutOfSeat"] = "Out of seat",
        ["MSIWidgetPomodorosWorkTime"] = "Focus duration", ["MSIWidgetPomodorosBreakTime"] = "Break duration",
        ["MSIWidgetKidsModeLearnTime"] = "Study duration", ["MSIWidgetKidsModeFunTime"] = "Play duration"
    };

    private static readonly Dictionary<string, string[]> Options = new()
    {
        ["InputSource"] = [.. Inputs.Values], ["PIPSubInput"] = [.. Inputs.Values], ["PBPSubInput"] = [.. Inputs.Values],
        ["AICareActMode"] = ["System Mode", "Monitor Mode"],
        ["AIBrightnessOnOff"] = ["Off", "Auto", "Custom"],
        ["PIPSubSize"] = ["Small", "Medium", "Large"], ["PixelShift"] = ["Slow", "Normal", "Fast"],
        ["ProtectNotice"] = ["Auto", "Usage 24 hrs"],
        ["PIPShowOn"] = ["Top left", "Top right", "Bottom left", "Bottom right", "Custom"],
        ["RefreshRateShowOn"] = ["Top left", "Top right", "Bottom left", "Bottom right", "Custom"],
        ["TimerShowOn"] = ["Top left", "Top right", "Bottom left", "Bottom right", "Custom"],
        ["AutoDimStartingSpeed"] = ["Slow", "Fast"], ["AutoDimReducingSpeed"] = ["Slow", "Fast"],
        ["TimerAdjSelection"] = ["", "Timer 1", "Timer 2", "Timer 3", "Timer 4"],
        ["HDMI2_1"] = ["PC", "Console"],
        ["PBPLayOut"] = ["1:1", "3:1", "Custom"], ["PIPSubRatio"] = ["Auto", "Full screen"],
        ["ColorTemp"] = ["5000 K", "6300 K", "6500 K", "7000 K", "7500 K", "9300 K", "10000 K", "Custom"],
        ["Gamma"] = ["", "1.8", "2.0", "2.2", "2.4", "2.6", "sRGB", "BT.1886"],
        ["ScreenSize"] = ["Auto", "4:3", "16:9", "1:1 by pixel", "21:9"],
        ["DisplayHDR"] = ["True Black 500", "Peak 1300 nits", "EOTF Boost", "Custom True Black 500", "Custom Peak 1300"],
        ["SDRBrightness"] = ["Dynamic", "Uniform"],
        ["ColorWeaknessSetting"] = ["Off", "Protanopia", "Deuteranopia", "Tritanopia"],
        ["DualGamutViewLeft"] = ["sRGB", "Adobe RGB", "Display P3", "DCI-P3 Cinema", "BT.709", "BT.2020"],
        ["DualGamutViewRight"] = ["sRGB", "Adobe RGB", "Display P3", "DCI-P3 Cinema", "BT.709", "BT.2020"],
        ["StaticScreenDetectionStartingIn"] = ["50 s", "100 s"],
        ["StaticScreenDetectionTimeRequired"] = ["120 s", "240 s"],
        ["StandardGuides"] = ["Off", "Rule of Thirds", "Diagonal Lines", "Center Cross", "Center Circle"],
        ["GoldenRatio"] = ["Off", "Golden Rectangle", "Golden Spiral", "Golden Triangle", "Golden Circles"],
        ["PhotographyGrids"] = ["Off", "Central Composition", "Golden Points", "Triangle Composition"],
        ["LayoutGrids"] = ["Off", "Modular Grid", "Column Grid", "Baseline Grid", "Tschichold Canon"]
    };

    private static readonly string[] NaviActions = ["Off", "Brightness", "Picture mode", "Input source", "AI Care Sensor",
        "AI Vision", "Timer", "Refresh rate", "PIP/PBP", "Volume", "Info on screen", "MSI Widget"];

    public static string Label(string key)
    {
        if (Labels.TryGetValue(key, out var label))
            return label;
        if (key.StartsWith("TimerAdjTimer", StringComparison.Ordinal))
            return $"Preset {key["TimerAdjTimer".Length]} {(key.EndsWith("Min") ? "minutes" : "seconds")}";
        var name = key.Replace("MSIWidget", "").Replace("OnOff", "");
        return Regex.Replace(name, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
    }

    public static string Value(string key, int value, int[]? range = null)
    {
        if (PictureModes.TryGetValue(key, out var modes) && (uint)value < modes.Length)
            return modes[value];
        if (IsNaviKey(key) && (uint)value < NaviActions.Length)
            return NaviActions[value];
        if (Options.TryGetValue(key, out var choices) && value >= 0 && value < choices.Length)
            return choices[value];
        if (key == "CornerUniformity" || key.EndsWith("ReducingLevel"))
            return $"Level {value + 1}";
        if (key.StartsWith("TimerAdjTimer", StringComparison.Ordinal))
            return $"{value} {(key.EndsWith("Min") ? "min" : "s")}";
        if (range is [0, 1] && key is not ("ProtectNotice" or "HDMI2_1" or "PIPSubRatio"))
            return value == 0 ? "Off" : "On";
        if (key is "Brightness" or "Contrast" or "AudioVolume")
            return $"{value}%";
        if (key is "OSDTimeOut" or "AICareWoATimeSetting" or "AICareLockonLeaveTimeSetting")
            return $"{value} s";
        if (key.EndsWith("Time") && key.StartsWith("MSIWidget"))
            return $"{value} min";
        return value.ToString();
    }
}
