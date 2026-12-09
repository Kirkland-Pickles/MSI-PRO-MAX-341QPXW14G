using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using Forms = System.Windows.Forms;

namespace MonitorControl;

internal static class ElevatedLayout
{
    public const string Argument = "--place-layout";
    private const int InvalidRequest = 255;
    private sealed record Request(string Layout, string Display, long[] Windows, uint[] Owners);

    public static async Task RetryAsync(IReadOnlyList<IntPtr> handles, IReadOnlyList<uint> owners, string layout,
        Forms.Screen display, WindowPlacementIssue?[] issues)
    {
        var windows = handles.Select((handle, zone) => issues[zone]?.NeedsElevation == true &&
            owners[zone] != 0 && DesktopSettings.WindowOwner(handle) == owners[zone] ? handle.ToInt64() : 0L).ToArray();
        if (windows.All(handle => handle == 0) || IsAdministrator())
            return;
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The app executable could not be located.");
        var start = new ProcessStartInfo(executable) { Verb = "runas", UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new Request(layout, display.DeviceName,
            windows, owners.ToArray()))));
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start the layout helper.");
            await process.WaitForExitAsync();
            for (int index = 0; index < windows.Length; index++)
                if (windows[index] != 0)
                    issues[index] = process.ExitCode is >= 0 and < InvalidRequest && (process.ExitCode & (1 << index)) == 0
                        ? null : new("Windows could not place this window after the elevated retry.");
        }
        catch (Win32Exception error)
        {
            for (int index = 0; index < windows.Length; index++)
                if (windows[index] != 0)
                    issues[index] = new(error.NativeErrorCode == 1223 ? "Administrator permission was declined." :
                        "Windows could not start the elevated layout helper.");
        }
    }

    public static async Task<int> RunAsync(string payload)
    {
        if (!IsAdministrator() || payload.Length > 2048)
            return InvalidRequest;
        try
        {
            var request = JsonSerializer.Deserialize<Request>(Convert.FromBase64String(payload));
            if (request is not { Layout: not null, Display: not null, Windows: not null, Owners: not null } ||
                !WindowLayouts.TryGet(request.Layout, out var zones) ||
                request.Windows.Length != zones.Length || request.Owners.Length != zones.Length)
                return InvalidRequest;
            var display = Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == request.Display);
            if (display is null)
                return InvalidRequest;
            var windows = request.Windows.Select((value, zone) => request.Owners[zone] != 0 &&
                DesktopSettings.WindowOwner((IntPtr)value) == request.Owners[zone] ? (IntPtr)value : IntPtr.Zero).ToArray();
            var issues = await DesktopSettings.ArrangeAsync(windows, request.Layout, display, request.Owners);
            int failed = 0;
            for (int index = 0; index < windows.Length; index++)
                if (request.Windows[index] != 0 && (windows[index] == IntPtr.Zero || issues[index] is not null))
                    failed |= 1 << index;
            return failed;
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
        {
            return InvalidRequest;
        }
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
