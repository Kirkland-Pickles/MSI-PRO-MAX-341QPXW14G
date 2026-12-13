using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace MonitorControl;

public partial class MainWindow
{
    private static readonly Dictionary<string, string[]> ProfileFields = LoadProfileFields();

    private static Dictionary<string, string[]> LoadProfileFields()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("MonitorControl.ProfileFields")!;
        return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)!;
    }

    private const string ProfileCollectionFormat = "monitor-profiles-v1";
    private PictureProfile[]? exportProfiles;
    private readonly HashSet<int> exportSelection = [];
    private ProfileRestore[]? importProfiles;
    private int selectedImport;

    private sealed record ProfileRestore(string Name, Dictionary<string, int> Values, JsonElement? Mode, bool? Hdr);

    private void Profiles()
    {
        RenderNamedPresets();
        ProfileGroupHeading("Profile files", 24);
        var exportButton = ActionButton("Export…", BeginProfileExport);
        exportButton.IsEnabled = IsOnline;
        ProfileCard("\uE896", "Export picture profiles", "Choose the picture modes to include in one file.", exportButton);
        var importButton = ActionButton("Import…", LoadProfile);
        importButton.IsEnabled = IsOnline;
        ProfileCard("\uE8E5", "Import picture profiles", "Open a profile file and choose which picture mode to restore.", importButton);

        if (exportProfiles is { Length: > 0 } choices)
            RenderProfileExport(choices);
        if (importProfiles is { Length: > 0 } imported)
            RenderProfileImport(imported, imported[selectedImport]);
    }

    private void ProfileGroupHeading(string title, double top = 10)
    {
        var heading = Text(title, 14, weight: FontWeights.SemiBold);
        heading.Margin = new Thickness(0, top, 0, 8);
        PageBody.Children.Add(heading);
    }

    private StackPanel ProfileCard(string symbol, string title, string detail, FrameworkElement actions)
    {
        var card = new StackPanel();
        var row = new Grid { MinHeight = 62, Margin = new Thickness(16, 0, 16, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Put(row, Glyph(symbol, 18), 0);
        var copy = new StackPanel { Margin = new Thickness(0, 9, 16, 9), VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(Text(title));
        var caption = Text(detail, 12, "Muted");
        caption.Margin = new Thickness(0, 2, 0, 0);
        copy.Children.Add(caption);
        Put(row, copy, 1);
        actions.VerticalAlignment = VerticalAlignment.Center;
        Put(row, actions, 2);
        card.Children.Add(row);
        searchAnchors[title] = row;
        PageBody.Children.Add(new Border
        {
            Child = card, Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), Background = Brush("CardFill"), BorderBrush = Brush("CardStroke")
        });
        return card;
    }

    private Button ProfileButton(string label, Action action)
    {
        var button = ActionButton(label, action);
        button.HorizontalAlignment = HorizontalAlignment.Right;
        return button;
    }

    private void BeginProfileExport()
    {
        if (!IsOnline || firmwareBusy || resettingMonitor || writing?.ReadProfiles == true || requests.Any(request => request.ReadProfiles))
            return;

        Flush();
        Enqueue(new(ReadProfiles: true));
    }

    private void SetProfileExport(PictureProfile[] profiles)
    {
        exportProfiles = profiles;
        importProfiles = null;
        exportSelection.Clear();
        for (int i = 0; i < profiles.Length; i++)
            if (profiles[i].Source == "current")
                exportSelection.Add(i);
    }

    private void RenderProfileExport(PictureProfile[] choices)
    {
        var card = Card("Choose profiles to export");
        int available = choices.Count(choice => choice.Source != "unavailable");
        var allRow = Row(card, "All profiles", subtitle: available == choices.Length
            ? "Includes SDR and HDR. Modes without saved settings use known defaults."
            : "Unreadable saved modes are skipped. Other modes can still be exported.");
        var all = new CheckBox { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        all.IsEnabled = available > 0;
        AutomationProperties.SetName(all, "Select all picture profiles");
        Put(allRow, all, 1);

        var groups = new UniformGrid { Columns = 2, Margin = new Thickness(18, 10, 18, 8) };
        card.Children.Add(groups);
        var checks = new CheckBox[choices.Length];
        var save = ProfileButton("Export…", SaveProfileCollection);
        var count = Text("", 13, "Muted");
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            var candidate = choices[index];
            var mode = candidate.Profile.GetProperty("mode").EnumerateObject().Single();
            string name = Settings.Value(mode.Name, mode.Value.GetInt32());
            string? status = candidate.Source switch
            {
                "current" => "Current",
                "defaults" => "Defaults",
                "unavailable" => "Unreadable",
                _ => null
            };
            var caption = Text(status is null ? name : $"{name} · {status}");
            caption.TextWrapping = TextWrapping.Wrap;
            var check = new CheckBox
            {
                Content = caption, IsChecked = exportSelection.Contains(index),
                IsEnabled = candidate.Source != "unavailable",
                MinHeight = 33, Margin = new Thickness(0, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(check, status is null ? name : $"{name}, {status}");
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true)
                    exportSelection.Add(index);
                else
                    exportSelection.Remove(index);
                SyncSelection();
            };
            checks[index] = check;
        }

        foreach (var (field, title) in new[] { ("CreatorMode", "SDR"), ("HDRMode", "HDR") })
        {
            var column = new StackPanel();
            var heading = Text(title, 13, "Muted", FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 0, 0, 6);
            column.Children.Add(heading);
            for (int i = 0; i < choices.Length; i++)
                if (choices[i].Profile.GetProperty("mode").TryGetProperty(field, out _))
                    column.Children.Add(checks[i]);
            groups.Children.Add(column);
        }

        AddProfileActions(card, save, () => { exportProfiles = null; Render(); }, count);

        all.Click += (_, _) =>
        {
            bool selectAll = exportSelection.Count < available;
            exportSelection.Clear();
            for (int i = 0; i < checks.Length; i++)
            {
                checks[i].IsChecked = selectAll && checks[i].IsEnabled;
                if (checks[i].IsChecked == true)
                    exportSelection.Add(i);
            }
            SyncSelection();
        };
        SyncSelection();

        void SyncSelection()
        {
            count.Text = $"{exportSelection.Count} of {available} selected";
            all.IsChecked = exportSelection.Count == 0 ? false : exportSelection.Count == available ? true : null;
            save.IsEnabled = exportSelection.Count > 0;
        }
    }

    private void SaveProfileCollection()
    {
        if (exportProfiles is null || exportSelection.Count == 0)
            return;
        var profiles = exportSelection.Order().Select(index => exportProfiles[index].Profile).ToArray();
        var dialog = new SaveFileDialog
        {
            Filter = "Picture profiles (*.json)|*.json", AddExtension = true,
            DefaultExt = ".json", FileName = "Monitor profiles.json"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var file = new { format = ProfileCollectionFormat, profiles };
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
            exportProfiles = null;
            Render();
            Report(profiles.Length == 1 ? "1 profile exported" : $"{profiles.Length} profiles exported");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Report(error.Message, true);
        }
    }

    private void LoadProfile()
    {
        var dialog = new OpenFileDialog { Filter = "Picture profiles (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var file = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(dialog.FileName),
                new JsonSerializerOptions { AllowDuplicateProperties = false });
            JsonElement[] profiles = [file];
            if (file.ValueKind == JsonValueKind.Object && file.TryGetProperty("format", out var format) &&
                format.ValueKind == JsonValueKind.String && format.GetString() == ProfileCollectionFormat)
            {
                if (!file.TryGetProperty("profiles", out var entries) || entries.ValueKind != JsonValueKind.Array ||
                    entries.GetArrayLength() == 0)
                    throw new JsonException("The file does not contain any picture profiles.");
                profiles = entries.EnumerateArray().ToArray();
            }
            var imported = profiles.Select(ReadProfileRestore).ToArray();
            if (profiles.Length > 1 && (imported.Any(profile => profile.Mode is null) ||
                imported.Select(profile => profile.Name).Distinct().Count() != imported.Length))
                throw new JsonException("A profile collection must contain distinct picture modes.");

            exportProfiles = null;
            importProfiles = imported;
            selectedImport = Math.Max(0, Array.FindIndex(imported, CanRestoreProfile));
            Render();
            Report("");
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            Report(error.Message, true);
        }
    }

    private ProfileRestore ReadProfileRestore(JsonElement file)
    {
        var (values, mode) = ParseProfile(file);
        if (mode is not { } saved)
            return new("Settings backup", values, null, null);
        var selector = saved.GetProperty("mode").EnumerateObject().Single();
        bool hdr = selector.Name == "HDRMode";
        return new($"{Settings.Value(selector.Name, selector.Value.GetInt32())} ({(hdr ? "HDR" : "SDR")})", values, mode, hdr);
    }

    private bool CanRestoreProfile(ProfileRestore profile) => IsOnline && (profile.Hdr is null || profile.Hdr == snapshot?.Hdr);

    private void RenderProfileImport(ProfileRestore[] choices, ProfileRestore profile)
    {
        var card = Card("Review profile");
        var summary = Row(card, choices.Length == 1 ? profile.Name : "Picture profile",
            subtitle: !IsOnline ? "Connect the monitor over USB to restore this profile." :
                CanRestoreProfile(profile) ? $"{profile.Values.Count} saved values" :
                $"Switch the display to {(profile.Hdr == true ? "HDR" : "SDR")} to apply this profile.");
        if (choices.Length > 1)
        {
            var choice = Choose("Picture profile to restore", choices.Select(option => option.Name).ToArray(), selectedImport);
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex < 0)
                    return;
                selectedImport = choice.SelectedIndex;
                Render();
            };
            Put(summary, choice, 1);
        }

        if (snapshot is { } current)
        {
            var changes = profile.Values.Where(pair => current.Values.GetValueOrDefault(pair.Key) != pair.Value).ToArray();
            if (changes.Length > 0)
            {
                var review = Card("Settings in this profile", collapsible: true, expandedByDefault: false, host: card);
                foreach (var (key, value) in changes)
                {
                    var row = Row(review, Settings.Label(key));
                    var range = current.Limits.GetValueOrDefault(key);
                    var previous = current.Values.GetValueOrDefault(key);
                    var before = previous is int number ? Settings.Value(key, number, range) : "Unavailable";
                    var change = Text($"{before}  →  {Settings.Value(key, value, range)}", 14, "Accent");
                    change.HorizontalAlignment = HorizontalAlignment.Right;
                    Put(row, change, 1);
                }
            }
        }

        var restore = ActionButton("Apply profile", () =>
        {
            if (!CanRestoreProfile(profile) || firmwareBusy || resettingMonitor)
                return;
            importProfiles = null;
            Flush();
            Enqueue(profile.Mode is null ? new(profile.Values) : new(SavedMode: profile.Mode));
            Render();
        });
        restore.IsEnabled = CanRestoreProfile(profile);
        AddProfileActions(card, restore, () => { importProfiles = null; Render(); });
    }

    private void AddProfileActions(Panel card, Button primary, Action onCancel, TextBlock? count = null)
    {
        var footer = new DockPanel { Margin = new Thickness(18, 8, 18, 6), LastChildFill = false };
        if (count is not null)
            footer.Children.Add(count);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = ActionButton("Cancel", onCancel);
        cancel.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(primary);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        card.Children.Add(footer);
    }

    private (Dictionary<string, int> Settings, JsonElement? Mode) ParseProfile(JsonElement profile)
    {
        if (profile.ValueKind == JsonValueKind.Object &&
            profile.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String)
        {
            if (format.GetString() is not ("monitor-mode-v1" or "monitor-preset-v1") || !profile.TryGetProperty("mode", out var mode) ||
                mode.ValueKind != JsonValueKind.Object || mode.EnumerateObject().Count() != 1)
                throw new JsonException("The file does not specify one supported monitor mode.");
            var selector = mode.EnumerateObject().Single();
            if (!Settings.PictureModes.TryGetValue(selector.Name, out var slots) ||
                selector.Value.ValueKind != JsonValueKind.Number || !selector.Value.TryGetInt32(out int index) ||
                index < 0 || index >= slots.Length || selector.Name == "CreatorMode" && !Settings.CreatorSlots.Contains(index))
                throw new JsonException("The saved monitor mode is invalid.");
            if (!profile.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object ||
                settings.Deserialize<Dictionary<string, int>>() is not { Count: > 0 } saved)
                throw new JsonException("The file has no saved mode settings.");
            foreach (var (key, value) in saved)
            {
                if (!ProfileFields["picture"].Contains(key) && !(format.GetString() == "monitor-preset-v1" && ProfileFields["additional"].Contains(key)) ||
                    key == "DisplayHDR" && selector.Name != "HDRMode" ||
                    snapshot is not null && (!snapshot.Limits.TryGetValue(key, out var range) || value < range[0] || value > range[1]))
                    throw new JsonException($"Invalid saved setting: {key} ({value}).");
            }
            ValidateGuides(saved);
            return (saved, profile);
        }
        var values = profile.Deserialize<Dictionary<string, int>>();
        if (values is null || values.Count == 0 || values.Any(pair =>
            snapshot is null || !snapshot.Limits.TryGetValue(pair.Key, out var limits) || pair.Value < limits[0] || pair.Value > limits[1]))
            throw new JsonException("The profile contains an unsupported setting or value.");
        ValidateGuides(values);
        return (values, null);
    }

    private static void ValidateGuides(Dictionary<string, int> settings)
    {
        if (Settings.CompositionGuides.Count(key => settings.GetValueOrDefault(key) > 0) > 1)
            throw new JsonException("The profile enables more than one composition guide.");
    }

}
