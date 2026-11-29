using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace MonitorControl;

public partial class MainWindow
{
    private string? foregroundProfileApp;
    private bool linkedProfileApplied;
    private MonitorRequest? linkedProfileRequest;
    private bool? linkedProfileSignal;
    private long linkedProfileRetryAt;
    private int linkedProfileFailures;
    private bool linkedProfileNeedsRefresh;

    private string LinkedProfileSignalStatus => linkedProfileSignal is bool hdr && snapshot?.Hdr != hdr
        ? $"Waiting for an {(hdr ? "HDR" : "SDR")} signal to apply the app-linked profile."
        : "";

    private void RenderLinkedProfiles()
    {
        var card = Card("App-linked profiles", collapsible: true, expandedByDefault: false);
        var setup = Row(card, "Switch profiles by application",
            subtitle: "Apply a saved monitor profile when its Windows app comes to the foreground.");
        var add = ActionButton("Add link…", AddLinkedProfile);
        add.HorizontalAlignment = HorizontalAlignment.Right;
        Put(setup, add, 1);
        foreach (var (executable, link) in preferences.LinkedProfiles ?? [])
        {
            var row = Row(card, Path.GetFileNameWithoutExtension(executable), subtitle: link.FileName);
            var remove = ActionButton("Remove", () =>
            {
                var links = new Dictionary<string, LinkedProfile>(preferences.LinkedProfiles!, StringComparer.OrdinalIgnoreCase);
                links.Remove(executable);
                if (SavePreferences(preferences with { LinkedProfiles = links }))
                {
                    ResetLinkedProfile();
                    Render();
                }
            });
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            Put(row, remove, 1);
        }
    }

    private void AddLinkedProfile()
    {
        var executable = new OpenFileDialog { Title = "Choose the Windows app", Filter = "Windows executable|*.exe" };
        if (executable.ShowDialog(this) != true)
            return;
        var selected = new OpenFileDialog { Title = "Choose the saved monitor profile", Filter = "Settings profile|*.json" };
        if (selected.ShowDialog(this) != true)
            return;
        try
        {
            var profile = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(selected.FileName));
            ParseProfile(profile);
            var links = new Dictionary<string, LinkedProfile>(preferences.LinkedProfiles ?? [], StringComparer.OrdinalIgnoreCase)
            {
                [executable.FileName] = new(Path.GetFileName(selected.FileName), profile)
            };
            if (SavePreferences(preferences with { LinkedProfiles = links }))
            {
                ResetLinkedProfile();
                Render();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Report(error.Message, true);
        }
    }

    private void CheckLinkedProfile()
    {
        if (preferences.LinkedProfiles is not { Count: > 0 } links || !IsOnline || snapshot is null || firmwareBusy ||
            running || drafts.Count > 0 || closed || exiting)
            return;

        ApplyForegroundProfile(DesktopSettings.ForegroundApplication(), links, snapshot);
    }

    private void ApplyForegroundProfile(string? active, Dictionary<string, LinkedProfile> links, MonitorSnapshot current)
    {
        if (!string.Equals(active, foregroundProfileApp, StringComparison.OrdinalIgnoreCase))
        {
            ResetLinkedProfile();
            foregroundProfileApp = active;
        }

        if (linkedProfileApplied || active is null || !links.TryGetValue(active, out var link))
            return;

        bool signalReady = linkedProfileSignal is bool expected && current.Hdr == expected;
        long now = Environment.TickCount64;
        if (now < linkedProfileRetryAt && !signalReady)
            return;
        try
        {
            var (settings, mode) = ParseProfile(link.Profile);
            if (mode is { } saved)
            {
                var field = saved.GetProperty("mode").EnumerateObject().Single().Name;
                bool hdr = field == "HDRMode";
                if (current.Hdr != hdr)
                {
                    linkedProfileSignal = hdr;
                    linkedProfileNeedsRefresh = false;
                    linkedProfileRetryAt = now + 4000;
                    Enqueue(new());
                    return;
                }
            }
            linkedProfileSignal = null;
            if (linkedProfileNeedsRefresh)
            {
                linkedProfileNeedsRefresh = false;
                Enqueue(new());
                return;
            }
            linkedProfileRequest = mode is null ? new(settings) : new(SavedMode: mode);
            Enqueue(linkedProfileRequest);
        }
        catch (JsonException error)
        {
            linkedProfileRetryAt = long.MaxValue;
            Report(error.Message, true);
        }
    }

    private void CompleteLinkedProfile(MonitorRequest request, bool applied)
    {
        if (!ReferenceEquals(linkedProfileRequest, request))
            return;
        linkedProfileRequest = null;
        linkedProfileApplied = applied;
        if (applied)
            return;

        linkedProfileRetryAt = Environment.TickCount64 + (2000L << linkedProfileFailures);
        linkedProfileFailures = Math.Min(linkedProfileFailures + 1, 4);
        linkedProfileNeedsRefresh = true;
    }

    private void ResetLinkedProfile()
    {
        if (linkedProfileSignal is not null && Status.Text == LinkedProfileSignalStatus)
            Report("");
        foregroundProfileApp = null;
        linkedProfileApplied = false;
        linkedProfileRequest = null;
        linkedProfileSignal = null;
        linkedProfileRetryAt = 0;
        linkedProfileFailures = 0;
        linkedProfileNeedsRefresh = false;
    }
}
