using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace MonitorControl;

public partial class MainWindow
{
    private static readonly string[] GKeyWindowsActions = ["Toggle Windows HDR", "Lock Windows", "Open Windows display settings",
        "Open Windows sound settings", "Play / pause media", "Next track", "Previous track", "Mute Windows audio", "Mute Windows microphone",
        "Raise Windows volume", "Lower Windows volume"];

    private void RenderGKey()
    {
        var card = Card("G Key");
        var row = Row(card, "Action", subtitle: "Runs when you press the monitor’s G Key while this app is in the tray.");
        var actions = new[] { "Off", "Monitor setting", "Picture mode", "Named preset", "Saved window layout", "Monitor action", "Windows action", "Open an app" }
            .Concat(GKeyActions.Skip(1)).Distinct().ToArray();
        var initial = preferences.GKeyBinding?.Kind ?? preferences.GKey;
        var choice = Choose("G Key action", actions, Math.Max(0, Array.IndexOf(actions, initial)));
        Put(row, choice, 1);
        var options = new StackPanel();
        card.Children.Add(options);

        void Save(string action, GKeyBinding? binding = null)
        {
            if (!SavePreferences(preferences with { GKey = action, GKeyBinding = binding })) return;
            gKeyTimer.IsEnabled = action != "Off";
            Report("G Key action saved");
        }

        void ShowOptions()
        {
            options.Children.Clear();
            if (choice.SelectedItem is not string kind) return;
            var existing = preferences.GKeyBinding is { } binding && binding.Kind == kind ? binding : null;
            if (kind == "Open an app")
            {
                var open = Row(options, "Executable", subtitle: existing?.Target);
                Put(open, ActionButton("Choose app…", () =>
                {
                    var dialog = new OpenFileDialog { Filter = "Windows executable (*.exe)|*.exe" };
                    if (dialog.ShowDialog(this) == true)
                    {
                        Save(kind, new(kind, dialog.FileName));
                        ShowOptions();
                    }
                }), 1);
                return;
            }

            (string Id, string Label)[] targets = kind switch
            {
                "Monitor setting" when snapshot is { } state =>
                    Settings.Pages.SelectMany(page => page.Sections.SelectMany(section => section.Keys.Select(key =>
                    (Id: key, Label: $"{Settings.Label(key)} · {section.Title}"))))
                    .Where(item => state.Limits.ContainsKey(item.Id)).DistinctBy(item => item.Id).OrderBy(item => item.Label).ToArray(),
                "Picture mode" => Settings.CreatorSlots.Select(i => (Id: $"CreatorMode:{i}", Label: $"SDR · {Settings.Value("CreatorMode", i)}"))
                    .Concat(Settings.PictureModes["HDRMode"].Select((label, i) => ($"HDRMode:{i}", $"HDR · {label}"))).ToArray(),
                "Named preset" => (preferences.Presets ?? []).OrderBy(item => item.Name).Select(item => (item.Id.ToString(), item.Name)).ToArray(),
                "Saved window layout" => ReadLayoutLibrary().Keys.Order().Select(name => (name, name)).ToArray(),
                "Monitor action" => [("PIPDisplaySwap", "Swap PIP/PBP video sources"), ("PIPAudioSwap", "Switch PIP/PBP audio source"),
                    ("DualGamutViewGamutSwap", "Swap Dual Gamut View sides")],
                "Windows action" => GKeyWindowsActions.Select(name => (name, name)).ToArray(),
                _ => []
            };
            if (targets.Length == 0)
            {
                if (kind is "Monitor setting" or "Named preset" or "Saved window layout")
                    Row(options, kind == "Monitor setting" ? "Connect USB to choose a monitor setting" :
                        kind == "Named preset" ? "Save a named preset first" : "Save a window layout first");
                return;
            }

            var target = Choose("G Key target", targets.Select(item => item.Label).ToArray(), Array.FindIndex(targets, item => item.Id == existing?.Target));
            target.MaxWidth = 240;
            Put(Row(options, kind), target, 1);
            var valuePanel = new StackPanel();
            options.Children.Add(valuePanel);
            var save = ActionButton("Save action", () => { });
            save.HorizontalAlignment = HorizontalAlignment.Right;
            Put(Row(options, "Assignment"), save, 1);
            int? value = null;

            void UpdateValues()
            {
                valuePanel.Children.Clear();
                save.IsEnabled = target.SelectedIndex >= 0;
                if (!save.IsEnabled || kind != "Monitor setting" || snapshot is null) return;
                var key = targets[target.SelectedIndex].Id;
                var range = snapshot.Limits[key];
                var values = Enumerable.Range(range[0], range[1] - range[0] + 1).ToArray();
                var labels = values.Select(number => Settings.Value(key, number, range)).Prepend(
                    range is [0, 1] && Settings.IsToggle(key) ? "Toggle" : "Cycle values").ToArray();
                var selected = existing?.Target == key && existing.Value is int saved ? Array.IndexOf(values, saved) + 1 : 0;
                var choose = Choose("G Key value", labels, selected);
                value = selected > 0 ? values[selected - 1] : null;
                choose.SelectionChanged += (_, _) => value = choose.SelectedIndex <= 0 ? null : values[choose.SelectedIndex - 1];
                Put(Row(valuePanel, "Value"), choose, 1);
            }

            target.SelectionChanged += (_, _) => UpdateValues();
            save.Click += (_, _) => Save(kind, new(kind, targets[target.SelectedIndex].Id, value));
            UpdateValues();
        }

        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedItem is string action && GKeyActions.Contains(action)) Save(action);
            ShowOptions();
        };
        ShowOptions();
    }

    private async Task RunGKeyAsync()
    {
        if (preferences.GKeyBinding is not { Target: not null } binding)
        {
            RunShortcut(preferences.GKey);
            return;
        }
        try
        {
            switch (binding.Kind)
            {
                case "Monitor setting":
                    if (snapshot is not { } state || PresentValue(binding.Target) is not int current ||
                        !state.Limits.TryGetValue(binding.Target, out var range) ||
                        state.Availability.GetValueOrDefault(binding.Target, 1) != 1)
                        throw new InvalidOperationException("The assigned setting is unavailable in the current monitor mode.");
                    int value = binding.Value ?? (current >= range[1] || current < range[0] ? range[0] : current + 1);
                    if (value < range[0] || value > range[1])
                        throw new InvalidOperationException("Choose a new value for the assigned monitor setting.");
                    Stage(binding.Target, value);
                    break;
                case "Picture mode":
                    var mode = binding.Target.Split(':');
                    var field = snapshot?.Hdr == true ? "HDRMode" : "CreatorMode";
                    if (snapshot?.Hdr is null || mode.Length != 2 || mode[0] != field || !int.TryParse(mode[1], out var slot))
                        throw new InvalidOperationException("Switch to the assigned SDR or HDR signal first.");
                    Flush();
                    Enqueue(new(PictureMode: new() { [field] = slot }));
                    break;
                case "Named preset":
                    var preset = preferences.Presets?.Find(item => item.Id.ToString() == binding.Target)
                        ?? throw new InvalidOperationException("The assigned preset is unavailable.");
                    var restore = ReadProfileRestore(preset.Profile);
                    if (!CanRestoreProfile(restore))
                        throw new InvalidOperationException("Switch to the preset’s SDR or HDR signal first.");
                    Flush();
                    Enqueue(PresetRequest(restore, preset.Name));
                    break;
                case "Saved window layout":
                    await ApplyGKeyLayout(binding.Target);
                    break;
                case "Open an app":
                    if (!File.Exists(binding.Target) || !Path.GetExtension(binding.Target).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The assigned executable is unavailable.");
                    DesktopSettings.Open(binding.Target);
                    break;
                case "Monitor action":
                    if (binding.Target is not ("PIPDisplaySwap" or "PIPAudioSwap" or "DualGamutViewGamutSwap"))
                        throw new InvalidOperationException("The assigned monitor action is unavailable.");
                    Flush();
                    Enqueue(new(MonitorAction: binding.Target));
                    break;
                case "Windows action":
                    await Task.Run(() => DesktopSettings.RunGKeyWindowsAction(binding.Target));
                    if (binding.Target == "Toggle Windows HDR")
                        RefreshConnection();
                    break;
            }
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or JsonException or System.Runtime.InteropServices.COMException)
        {
            Report(error.Message, true);
        }
    }

    private async Task ApplyGKeyLayout(string name)
    {
        if (!ReadLayoutLibrary().TryGetValue(name, out var saved))
            throw new InvalidOperationException("The assigned window layout is unavailable.");
        var display = Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == saved.Display)
            ?? throw new InvalidOperationException("The saved layout’s display is unavailable.");
        var windows = ResolveSavedWindows(saved, DesktopSettings.OpenWindows(new WindowInteropHelper(this).Handle));
        if (windows.All(handle => handle == IntPtr.Zero))
            throw new InvalidOperationException("Open the layout’s assigned apps first.");
        var issues = await PlaceLayoutAsync(windows, saved.Shape, display);
        var failure = issues.FirstOrDefault(issue => issue is not null);
        int assigned = saved.Apps.Count(path => path is not null);
        int placed = windows.Where((window, zone) => window != IntPtr.Zero && issues[zone] is null).Count();
        if (failure is not null)
            Report($"{placed} of {assigned} windows placed. {failure.Message}", true);
        else if (placed < assigned)
            Report($"{placed} of {assigned} windows placed. Some assigned apps are closed.", true);
        else
            Report($"Applied {name}");
    }
}
