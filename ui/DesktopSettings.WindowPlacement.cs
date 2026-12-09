using System.Runtime.InteropServices;
using System.Security.Principal;
using Forms = System.Windows.Forms;
using PixelRect = System.Drawing.Rectangle;

namespace MonitorControl;

internal static partial class DesktopSettings
{
    private const uint PositionFlags = 0x4000 | 0x0010 | 0x0004;
    private const int AccessDenied = 5;

    public static async Task<WindowPlacementIssue?[]> ArrangeAsync(IReadOnlyList<IntPtr> windows, string layout,
        Forms.Screen display, IReadOnlyList<uint> owners)
    {
        if (!WindowLayouts.TryGet(layout, out var zones) || windows.Count != zones.Length || owners.Count != windows.Count)
            throw new InvalidOperationException("The display layout changed. Select the layout again.");

        var workingArea = InPhysicalPixels(() => ReadWorkingArea(display.DeviceName));
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var results = new WindowPlacementIssue?[windows.Count];
        int last = -1;
        for (int zone = 0; zone < windows.Count; zone++)
        {
            if (windows[zone] == IntPtr.Zero)
                continue;
            results[zone] = await PlaceWindowAsync(windows[zone], owners[zone], WindowLayouts.Place(zones[zone], workingArea),
                workingArea, elevated);
            last = zone;
        }
        if (last >= 0 && results.All(result => result is null) && WindowOwner(windows[last]) == owners[last])
            SetForegroundWindow(windows[last]);
        return results;
    }

    private static async Task<WindowPlacementIssue?> PlaceWindowAsync(IntPtr window, uint owner, PixelRect zone,
        PixelRect workingArea, bool elevated)
    {
        const int showNormal = 1, thickFrame = 0x00040000;
        if (owner == 0 || WindowOwner(window) != owner)
            return new("The window closed. Refresh the window list.");
        if (IsHungAppWindow(window))
            return new("This window is not responding.");

        if (IsIconic(window) || IsZoomed(window))
        {
            if (!ShowWindowAsync(window, showNormal))
                return Failure("Windows could not restore the window.", Marshal.GetLastPInvokeError());
            for (int attempt = 0; attempt < 25 && WindowOwner(window) == owner &&
                (IsIconic(window) || IsZoomed(window)); attempt++)
                await Task.Delay(30);
            if (IsIconic(window) || IsZoomed(window))
                return Failure("The window did not leave its minimized or maximized state.");
        }
        if (WindowOwner(window) != owner || ReadWindowBounds(window) is not { } before)
            return new("The window closed. Refresh the window list.");

        bool resizable = (GetWindowLongW(window, -16) & thickFrame) != 0;
        var expected = resizable ? zone : FitOnDisplay(new(zone.Location, before.Size), workingArea);
        uint originalDpi = GetDpiForWindow(window);
        var applied = await MoveAndVerifyAsync(window, owner, expected);
        uint currentDpi = GetDpiForWindow(window);
        if (applied.Error == 0 && applied.Bounds is { } first && !Matches(first, expected) &&
            currentDpi != 0 && currentDpi != originalDpi && WindowOwner(window) == owner)
        {
            if (!resizable)
                expected = FitOnDisplay(new(zone.Location, first.Size), workingArea);
            applied = await MoveAndVerifyAsync(window, owner, expected);
        }

        if (WindowOwner(window) != owner)
            return new("The window closed. Refresh the window list.");
        if (applied.Bounds is { } actual && Matches(actual, expected) && !IsIconic(window) && !IsZoomed(window))
            return actual.Width <= zone.Width + 2 && actual.Height <= zone.Height + 2 ? null :
                new("This fixed-size window is too large for the zone. Choose a larger zone.");
        if (applied.Error != 0 || applied.Bounds is null)
            return Failure("Windows could not move the window.", applied.Error);
        if (!elevated && IsElevatedProcess(owner))
            return Failure("Windows could not move the window.");

        var observed = applied.Bounds.Value;
        var reachable = FitOnDisplay(observed, workingArea);
        if (reachable.Location != observed.Location && WindowOwner(window) == owner)
            await MoveAndVerifyAsync(window, owner, reachable);
        if (observed.Width > expected.Width + 2 || observed.Height > expected.Height + 2)
            return new("The window is too large for this zone. Choose a larger zone.");
        return new("The window did not stay in the requested zone.");

        WindowPlacementIssue Failure(string message, int error = 0) =>
            !elevated && (error == AccessDenied || IsElevatedProcess(owner))
                ? new("Windows requires administrator permission to move this window.", true)
                : new(message);
    }

    private static async Task<(PixelRect? Bounds, int Error)> MoveAndVerifyAsync(IntPtr window, uint owner, PixelRect expected)
    {
        if (WindowOwner(window) != owner)
            return (null, 0);
        int error = PositionWindow(window, expected);
        if (error != 0)
            return (null, error);
        PixelRect? actual = null;
        for (int attempt = 0; attempt < 25 && WindowOwner(window) == owner; attempt++)
        {
            actual = ReadWindowBounds(window);
            if (actual is { } rect && Matches(rect, expected) && !IsIconic(window) && !IsZoomed(window))
                break;
            await Task.Delay(30);
        }
        return (actual, 0);
    }

    private static int PositionWindow(IntPtr window, PixelRect target) => InPhysicalPixels(() =>
        SetWindowPos(window, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, PositionFlags)
            ? 0 : Math.Max(1, Marshal.GetLastPInvokeError()));

    private static PixelRect? ReadWindowBounds(IntPtr window) => InPhysicalPixels<PixelRect?>(() =>
        GetWindowRect(window, out var bounds) ? bounds.Rectangle : null);

    private static bool Matches(PixelRect a, PixelRect b) => Math.Abs(a.Left - b.Left) <= 2 &&
        Math.Abs(a.Top - b.Top) <= 2 && Math.Abs(a.Right - b.Right) <= 2 && Math.Abs(a.Bottom - b.Bottom) <= 2;

    private static PixelRect FitOnDisplay(PixelRect window, PixelRect area) => new(
        Math.Clamp(window.X, area.Left, Math.Max(area.Left, area.Right - window.Width)),
        Math.Clamp(window.Y, area.Top, Math.Max(area.Top, area.Bottom - window.Height)), window.Width, window.Height);

    private static PixelRect ReadWorkingArea(string display)
    {
        PixelRect? result = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new PlacementMonitorInfo { Size = Marshal.SizeOf<PlacementMonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info) || !string.Equals(info.Device, display, StringComparison.OrdinalIgnoreCase))
                return true;
            result = info.Work.Rectangle;
            return false;
        }, IntPtr.Zero);
        return result is { Width: > 0, Height: > 0 } area ? area :
            throw new InvalidOperationException("The target display is unavailable. Choose an active display.");
    }

    private static T InPhysicalPixels<T>(Func<T> action)
    {
        var previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try { return action(); }
        finally
        {
            if (previous != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previous);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PlacementRect
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect Rectangle => PixelRect.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PlacementMonitorInfo
    {
        public int Size;
        public PlacementRect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    private delegate bool MonitorEnumerator(IntPtr monitor, IntPtr hdc, IntPtr bounds, IntPtr context);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumerator callback, IntPtr context);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref PlacementMonitorInfo info);
    [DllImport("user32")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32", SetLastError = true)] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr window, out PlacementRect bounds);
}
