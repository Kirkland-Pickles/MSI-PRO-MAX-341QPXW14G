using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;
using System.Text;
using System.Text.Json;
using System.Windows.Input;
using Forms = System.Windows.Forms;
using PixelRect = System.Drawing.Rectangle;

namespace MonitorControl;

internal sealed record GKeyBinding(string Kind, string Target, int? Value = null);
internal sealed record Shortcut(uint Modifiers, uint Key, string Caption);
internal sealed record WindowPlacementIssue(string Message, bool NeedsElevation = false);
internal sealed record LinkedProfile(string FileName, JsonElement Profile);
internal sealed record NamedPreset(Guid Id, string Name, JsonElement Profile);
internal sealed record DesktopPreferences(string GKey, Dictionary<string, Shortcut> Shortcuts, string Layout,
    Dictionary<string, LinkedProfile>? LinkedProfiles = null,
    List<NamedPreset>? Presets = null, Dictionary<string, Guid>? PresetLinks = null, string? LastPage = null, string[]? ExpandedGroups = null, GKeyBinding? GKeyBinding = null)
{
    private static readonly string Pathname = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenMonitorControl", "desktop.json");
    private static readonly string PresetPathname = Path.Combine(Path.GetDirectoryName(Pathname)!, "presets.json");
    private sealed record PresetLibrary(List<NamedPreset> Presets, Dictionary<string, Guid> PresetLinks);

    public static DesktopPreferences Load()
    {
        var settings = ReadDesktop();
        var library = LoadPresetLibrary(PresetPathname, settings);
        return settings with { Presets = library.Presets, PresetLinks = library.PresetLinks };
    }

    private static DesktopPreferences ReadDesktop()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<DesktopPreferences>(File.ReadAllText(Pathname));
            if (settings is { Shortcuts: not null, GKey: not null, Layout: not null })
            {
                foreach (var (name, shortcut) in settings.Shortcuts.ToArray())
                    if (shortcut is null || shortcut.Key is 0 or > 254 || shortcut.Modifiers is 0 or > 15 ||
                        string.IsNullOrWhiteSpace(shortcut.Caption))
                        settings.Shortcuts.Remove(name);
                return settings with { GKey = settings.GKey == "Toggle refresh rate indicator" ? "Info on screen" : settings.GKey };
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        return new("Off", new(), "Two columns");
    }

    private static PresetLibrary LoadPresetLibrary(string pathname, DesktopPreferences settings)
    {
        PresetLibrary? saved;
        try { saved = ReadPresetLibrary(pathname); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new([], new(StringComparer.OrdinalIgnoreCase));
        }

        var presets = (saved?.Presets ?? settings.Presets ?? []).Where(preset => preset is not null && preset.Id != Guid.Empty &&
            !string.IsNullOrWhiteSpace(preset.Name) && preset.Profile.ValueKind == JsonValueKind.Object)
            .DistinctBy(preset => preset.Id).ToList();
        var ids = presets.Select(preset => preset.Id).ToHashSet();
        var links = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var (executable, id) in saved?.PresetLinks ?? settings.PresetLinks ?? [])
            if (!string.IsNullOrWhiteSpace(executable) && ids.Contains(id))
                links[executable] = id;

        if (saved is null)
        {
            MigrateProfileLinks(settings.LinkedProfiles, presets, links);
            if (presets.Count > 0)
            {
                try { WriteFile(pathname, new PresetLibrary(presets, links)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        return new(presets, links);
    }

    private static PresetLibrary? ReadPresetLibrary(string pathname)
    {
        try
        {
            var library = JsonSerializer.Deserialize<PresetLibrary>(File.ReadAllText(pathname));
            return library is { Presets: not null, PresetLinks: not null } ? library :
                throw new InvalidDataException("The presets file is incomplete. Its contents were kept.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (JsonException error) { throw new InvalidDataException("The presets file is unreadable. Its contents were kept.", error); }
    }

    private static void MigrateProfileLinks(Dictionary<string, LinkedProfile>? previous, List<NamedPreset> presets,
        Dictionary<string, Guid> links)
    {
        var migrated = new Dictionary<(string, string), Guid>();
        foreach (var (executable, link) in previous ?? [])
        {
            if (links.ContainsKey(executable) || string.IsNullOrWhiteSpace(executable) || link is null ||
                link.Profile.ValueKind != JsonValueKind.Object)
                continue;
            var label = Path.GetFileNameWithoutExtension(link.FileName)?.Trim();
            if (string.IsNullOrWhiteSpace(label))
                label = "Imported preset";
            var key = (label, link.Profile.GetRawText());
            if (!migrated.TryGetValue(key, out var id))
            {
                var name = label;
                for (int suffix = 2; presets.Any(preset => StringComparer.OrdinalIgnoreCase.Equals(preset.Name, name)); suffix++)
                    name = $"{label} ({suffix})";
                id = Guid.NewGuid();
                presets.Add(new(id, name, link.Profile));
                migrated.Add(key, id);
            }
            links[executable] = id;
        }
    }

    public void Save()
    {
        if (Presets?.Count > 0 && !File.Exists(PresetPathname))
            SavePresets();
        WriteFile(Pathname, new { GKey, Shortcuts, Layout, LinkedProfiles, LastPage, ExpandedGroups, GKeyBinding });
    }

    public void SavePresets()
    {
        ReadPresetLibrary(PresetPathname);
        WriteFile(PresetPathname, new PresetLibrary(Presets ?? [], PresetLinks ?? new(StringComparer.OrdinalIgnoreCase)));
    }

    private static void WriteFile<T>(string pathname, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pathname)!);
        var temporary = pathname + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value));
        File.Move(temporary, pathname, true);
    }
}

internal static partial class DesktopSettings
{
    private const uint PersistAndNotify = 3;
    private const uint QueryLimitedInformation = 0x1000;
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValue = "Open Monitor Control";
    private const string PreviousStartupValue = "Productivity Intelligence Concept";

    public static bool LaunchAtSignIn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
            var command = StartupCommand();
            return new[] { StartupValue, PreviousStartupValue }.Any(name =>
                string.Equals(key?.GetValue(name) as string, command, StringComparison.OrdinalIgnoreCase));
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
            if (!value)
            {
                key.DeleteValue(StartupValue, throwOnMissingValue: false);
                key.DeleteValue(PreviousStartupValue, throwOnMissingValue: false);
                return;
            }
            var command = StartupCommand();
            if (command.Length > 260)
                throw new IOException("This app path is too long for Windows Startup. Move the executable to a shorter path.");
            key.SetValue(StartupValue, command, RegistryValueKind.String);
            key.DeleteValue(PreviousStartupValue, throwOnMissingValue: false);
        }
    }

    public static bool SignInBlockedByWindows
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(StartupKey);
            using var states = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
            var entries = new[] { StartupValue, PreviousStartupValue }.Where(name =>
                string.Equals(run?.GetValue(name) as string, StartupCommand(), StringComparison.OrdinalIgnoreCase)).ToArray();
            return entries.Length > 0 && entries.All(name => states?.GetValue(name) is byte[] { Length: > 0 } status &&
                status[0] is 3 or 7);
        }
    }

    private static string StartupCommand() =>
        $"\"{Environment.ProcessPath ?? throw new IOException("The app executable could not be located.")}\" --startup";

    public static uint PointerSpeed => ReadParameter(0x0070);
    public static uint ScrollLines => ReadParameter(0x0068);
    public static uint DoubleClickTime => GetDoubleClickTime();

    public static void SetPointerSpeed(uint value) => SetParameter(0x0071, 0, (IntPtr)value);
    public static void SetScrollLines(uint value) => SetParameter(0x0069, value, IntPtr.Zero);
    public static void SetDoubleClickTime(uint value) => SetParameter(0x0020, value, IntPtr.Zero);

    private static uint ReadParameter(uint action)
    {
        if (!GetParameter(action, 0, out uint value, 0))
            throw new Win32Exception();
        return value;
    }

    private static void SetParameter(uint action, uint value, IntPtr argument)
    {
        if (!SystemParametersInfo(action, value, argument, PersistAndNotify))
            throw new Win32Exception();
    }

    public static void Open(string destination) => Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true });

    public static void Project(uint topology)
    {
        var result = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, 0x80 | topology);
        if (result != 0)
            throw new Win32Exception(result);
    }

    public static Shortcut? ReadShortcut(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        uint modifiers = (uint)Keyboard.Modifiers;
        if (vk <= 0 || modifiers == 0 || key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return null;
        var names = new List<string>();
        if ((modifiers & 2) != 0) names.Add("Ctrl");
        if ((modifiers & 1) != 0) names.Add("Alt");
        if ((modifiers & 4) != 0) names.Add("Shift");
        if ((modifiers & 8) != 0) names.Add("Win");
        names.Add(vk is >= 48 and <= 57 ? ((char)vk).ToString() : key.ToString());
        return new(modifiers, (uint)vk, string.Join(" + ", names));
    }

    public static bool IsMsiTarget(Forms.Screen display)
    {
        var monitor = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint index = 0; EnumDisplayDevices(display.DeviceName, index, ref monitor, 0); index++)
        {
            if (monitor.DeviceId?.StartsWith(@"MONITOR\CND30FB\", StringComparison.OrdinalIgnoreCase) == true)
                return true;
            monitor.Size = Marshal.SizeOf<DisplayDevice>();
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    public static IReadOnlyList<(IntPtr Handle, string Name)> OpenWindows(IntPtr own)
    {
        var windows = new List<(IntPtr, string)>();
        var caption = new StringBuilder(256);
        var className = new StringBuilder(256);
        var shell = GetShellWindow();
        EnumWindows((window, _) =>
        {
            if (window != own && window != shell && WindowOwner(window) != Environment.ProcessId &&
                GetClassName(window, className, className.Capacity) != 0 &&
                className.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") &&
                (GetWindowLongW(window, -20) & 0x80) == 0 && IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero &&
                !IsCloaked(window) && GetWindowText(window, caption, caption.Capacity) > 0)
                windows.Add((window, caption.ToString()));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public static string? ForegroundApplication()
    {
        return ApplicationPath(GetForegroundWindow());
    }

    internal static string? ApplicationPath(IntPtr window)
    {
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var processId) == 0 || processId == Environment.ProcessId)
            return null;
        using var process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process.IsInvalid)
            return null;
        var path = new StringBuilder(260);
        uint length = (uint)path.Capacity;
        if (QueryFullProcessImageName(process, 0, path, ref length))
            return path.ToString();
        if (Marshal.GetLastWin32Error() != 122)
            return null;
        path.EnsureCapacity(32768);
        length = (uint)path.Capacity;
        return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
    }

    public static async Task<WindowPlacementIssue?[]> ArrangeAsync(IReadOnlyList<IntPtr> windows, string layout, Forms.Screen display)
    {
        var area = display.WorkingArea;
        if (!WindowLayouts.TryGet(layout, out var zones) || windows.Count != zones.Length)
            throw new InvalidOperationException("The display layout changed. Select the layout again.");
        var results = new WindowPlacementIssue?[windows.Count];
        for (int zone = 0; zone < windows.Count; zone++)
        {
            var window = windows[zone];
            if (window == IntPtr.Zero)
                continue;
            var target = WindowLayouts.Place(zones[zone], area);
            results[zone] = await Task.Run(() => PlaceWindow(window, target));
        }
        return results;
    }

    internal static uint WindowOwner(IntPtr window) => GetWindowThreadProcessId(window, out uint owner) != 0 ? owner : 0;

    private static WindowPlacementIssue? PlaceWindow(IntPtr window, PixelRect target)
    {
        const int restore = 9, showNormal = 1, thickFrame = 0x00040000;
        var owner = WindowOwner(window);
        if (owner == 0)
            return new("The window closed. Refresh the window list.");
        if (IsIconic(window))
            ShowWindow(window, restore);

        var current = window;
        while (current != IntPtr.Zero)
        {
            if (IsHungAppWindow(current))
                return new("This window is not responding.");
            var parent = GetParent(current);
            bool hasVisibleParent = parent != IntPtr.Zero && parent != GetShellWindow() && IsWindowVisible(parent);
            bool wasMaximized = IsZoomed(current);
            Thread.Sleep(100);
            ShowWindow(current, showNormal);
            if (!GetWindowRect(current, out var bounds))
                return new("The window closed. Refresh the window list.");
            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            if ((GetWindowLongW(current, -16) & thickFrame) != 0)
            {
                width = !hasVisibleParent || wasMaximized ? target.Width : Math.Min(width, target.Width);
                height = !hasVisibleParent || wasMaximized ? target.Height : Math.Min(height, target.Height);
            }
            if (!MoveWindow(current, target.Left, target.Top, width, height, true) ||
                IsIconic(current) || IsZoomed(current))
            {
                return IsElevatedProcess(owner) ? new("Windows restricted access to this window.", true) :
                    new("Windows could not place this window.");
            }
            current = hasVisibleParent ? parent : IntPtr.Zero;
        }
        SetForegroundWindow(window);
        return null;
    }

    private static bool IsElevatedProcess(uint owner)
    {
        using var process = OpenProcess(QueryLimitedInformation, false, owner);
        if (process.IsInvalid || !OpenProcessToken(process, 0x0008, out var token))
            return false;
        using (token)
            return GetTokenInformation(token, 20, out int elevated, sizeof(int), out _) && elevated != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;

    }

    private static bool IsCloaked(IntPtr window) => DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    [DllImport("user32")] private static extern IntPtr GetShellWindow();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32")] private static extern int GetWindowLongW(IntPtr window, int index);

    private delegate bool WindowEnumerator(IntPtr window, IntPtr context);
    [DllImport("user32", SetLastError = true)] internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32", SetLastError = true)] internal static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32", EntryPoint = "SystemParametersInfoW", SetLastError = true)] private static extern bool GetParameter(uint action, uint value, out uint argument, uint flags);
    [DllImport("user32", EntryPoint = "SystemParametersInfoW", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint value, IntPtr argument, uint flags);
    [DllImport("user32")] private static extern uint GetDoubleClickTime();
    [DllImport("user32")] private static extern int SetDisplayConfig(uint paths, IntPtr pathInfo, uint modes, IntPtr modeInfo, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice result, uint flags);
    [DllImport("user32")] private static extern bool EnumWindows(WindowEnumerator callback, IntPtr context);
    [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] internal static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
    [DllImport("user32")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32")] private static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr window, out WindowRect bounds);
    [DllImport("kernel32")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);
    [DllImport("advapi32")] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass,
        out int value, int length, out int returned);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
