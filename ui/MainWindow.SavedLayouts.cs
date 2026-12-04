using System.IO;
using System.Text.Json;

namespace MonitorControl;

public partial class MainWindow
{
    private sealed record SavedWindowLayout(string Shape, string Display, string?[] Apps, bool VendorOrder = false);
    private static readonly string LayoutsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenMonitorControl", "layouts.json");
    private bool layoutLibraryUnavailable;

    private Dictionary<string, SavedWindowLayout> ReadLayoutLibrary()
    {
        layoutLibraryUnavailable = false;
        try
        {
            var entries = JsonSerializer.Deserialize<Dictionary<string, SavedWindowLayout>>(File.ReadAllText(LayoutsFile));
            if (entries is null || entries.Any(pair => string.IsNullOrWhiteSpace(pair.Key) ||
                pair.Value is not { Shape: not null, Display: not null, Apps: not null } item ||
                !WindowLayouts.TryGet(item.Shape, out var zones) || item.Apps.Length != zones.Length))
                throw new JsonException();
            return new(entries, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            layoutLibraryUnavailable = true;
            Report("Windows could not read your saved layouts. The file has been preserved.", true);
        }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static IntPtr[] ResolveSavedWindows(SavedWindowLayout saved, IEnumerable<(IntPtr Handle, string Name)> windows)
    {
        var candidates = windows.Select(item => (item.Handle, Path: DesktopSettings.ApplicationPath(item.Handle))).ToArray();
        var apps = saved.Shape == "Large right" && !saved.VendorOrder ? [saved.Apps[1], saved.Apps[2], saved.Apps[0]] : saved.Apps;
        var handles = new IntPtr[apps.Length];
        for (int i = 0; i < apps.Length; i++)
            if (apps[i] is string path)
                handles[i] = candidates.FirstOrDefault(candidate => StringComparer.OrdinalIgnoreCase.Equals(path, candidate.Path) &&
                    !handles.Contains(candidate.Handle)).Handle;
        return handles;
    }

    private bool StoreLayoutLibrary(Dictionary<string, SavedWindowLayout> layouts)
    {
        if (layoutLibraryUnavailable)
        {
            Report("Resolve the saved layouts file error before saving a layout.", true);
            return false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutsFile)!);
            File.WriteAllText(LayoutsFile + ".tmp", JsonSerializer.Serialize(layouts));
            File.Move(LayoutsFile + ".tmp", LayoutsFile, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report("Windows could not save your window layouts.", true);
            return false;
        }
    }
}
