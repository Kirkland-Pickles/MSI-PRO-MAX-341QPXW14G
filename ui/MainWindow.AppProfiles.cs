using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;

namespace MonitorControl;

public partial class MainWindow
{
    private Guid? presetWithOpenLinks;
    private bool presetEditorOpen;
    private string presetNameDraft = "";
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

    private string lastLinkedActivity = "";
    private TextBlock? linkedActivityView;

    private void SetLinkedActivity(string message)
    {
        lastLinkedActivity = message;
        if (linkedActivityView is { } view)
        {
            view.Text = message;
            view.Visibility = Visibility.Visible;
        }
    }

    private void RenderNamedPresets()
    {
        ProfileGroupHeading("Named presets");
        linkedActivityView = Text(lastLinkedActivity, 12, "Muted");
        linkedActivityView.Visibility = lastLinkedActivity.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        linkedActivityView.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetLiveSetting(linkedActivityView, AutomationLiveSetting.Polite);
        PageBody.Children.Add(linkedActivityView);
        RenderPresetCapture();
        foreach (var preset in (preferences.Presets ?? []).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
            RenderPresetCard(preset);
    }

    private void RenderPresetCapture()
    {
        var input = new TextBox
        {
            MinWidth = 96, MinHeight = 32, Padding = new Thickness(8, 3, 8, 3), MaxLength = 64,
            Text = presetNameDraft, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(input, "Preset name");
        var save = ActionButton("Save", () => CaptureNamedPreset(presetNameDraft));
        save.Margin = new Thickness(8, 0, 0, 0);
        save.IsEnabled = IsOnline && !string.IsNullOrWhiteSpace(presetNameDraft);
        input.TextChanged += (_, _) =>
        {
            presetNameDraft = input.Text;
            save.IsEnabled = IsOnline && !string.IsNullOrWhiteSpace(presetNameDraft);
        };

        var add = new Button { Content = "New preset…", IsEnabled = IsOnline, VerticalAlignment = VerticalAlignment.Center };
        var card = ProfileCard("\uE74E", "Save current settings", IsOnline
            ? "Capture the current picture mode, display settings and audio."
            : "Connect the monitor over USB to capture its settings.", add);
        var editor = new Grid { Margin = new Thickness(48, 4, 16, 12) };
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 300 });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Text("Preset name");
        label.Margin = new Thickness(0, 0, 12, 0);
        var cancel = new Button { Content = "Cancel", VerticalAlignment = VerticalAlignment.Center };
        cancel.Margin = new Thickness(8, 0, 0, 0);
        Put(editor, label, 0);
        Put(editor, input, 1);
        Put(editor, save, 2);
        Put(editor, cancel, 3);
        card.Children.Add(editor);
        editor.Visibility = presetEditorOpen ? Visibility.Visible : Visibility.Collapsed;
        add.Visibility = presetEditorOpen ? Visibility.Hidden : Visibility.Visible;
        add.Click += (_, _) => SetEditorOpen(true);
        cancel.Click += (_, _) => SetEditorOpen(false);

        input.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && save.IsEnabled)
                CaptureNamedPreset(presetNameDraft);
            else if (args.Key == Key.Escape)
                SetEditorOpen(false);
            else
                return;
            args.Handled = true;
        };

        void SetEditorOpen(bool open)
        {
            presetEditorOpen = open;
            editor.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            add.Visibility = open ? Visibility.Hidden : Visibility.Visible;
            if (open)
            {
                FluentMotion.Enter(editor, 4);
                input.Focus();
            }
            else
            {
                input.Clear();
                add.Focus();
            }
        }
    }

    private void RenderPresetCard(NamedPreset preset)
    {
        var linked = (preferences.PresetLinks ?? []).Where(link => link.Value == preset.Id)
            .Select(link => link.Key).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToArray();
        ProfileRestore? profile = null;
        string? applyNote = null;
        try
        {
            profile = ReadProfileRestore(preset.Profile);
            if (!IsOnline)
                applyNote = "Connect the monitor over USB to apply this preset.";
            else if (!CanRestoreProfile(profile))
                applyNote = $"Switch the display to {(profile.Hdr == true ? "HDR" : "SDR")} to apply this preset.";
        }
        catch (JsonException error)
        {
            applyNote = error.Message;
        }

        var apply = ActionButton("Apply", () =>
        {
            if (profile is not null && CanRestoreProfile(profile) && !firmwareBusy && !resettingMonitor)
            {
                Flush();
                Enqueue(PresetRequest(profile, preset.Name));
            }
        });
        apply.IsEnabled = profile is not null && CanRestoreProfile(profile);
        AutomationProperties.SetName(apply, $"Apply {preset.Name}");
        if (applyNote is not null)
        {
            apply.ToolTip = applyNote;
            ToolTipService.SetShowOnDisabled(apply, true);
        }

        var more = new Button { Content = Glyph("\uE712", 16), VerticalAlignment = VerticalAlignment.Center };
        more.Width = 32;
        more.Height = 32;
        more.Padding = new Thickness(0);
        more.Margin = new Thickness(6, 0, 0, 0);
        more.Background = System.Windows.Media.Brushes.Transparent;
        more.BorderThickness = new Thickness(0);
        more.HorizontalContentAlignment = HorizontalAlignment.Center;
        more.ToolTip = "More options";
        AutomationProperties.SetName(more, $"More options for {preset.Name}");
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("SettingsActionMenu"),
            PlacementTarget = more,
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (size, target, _) => PlacePresetMenu(more, size, target)
        };
        AddMenuItem("Rename…", "\uE8AC", () => RenamePreset(preset));
        AddMenuItem("Link app…", "\uE71B", () => AddLinkedPreset(preset));
        if (linked.Length > 0)
            AddMenuItem(presetWithOpenLinks == preset.Id ? "Hide linked apps" : "Manage linked apps", "\uE8A7", () =>
            {
                presetWithOpenLinks = presetWithOpenLinks == preset.Id ? null : preset.Id;
                Render();
            });
        AddMenuItem("Update from monitor", "\uE72C", () => CaptureNamedPreset(preset.Name, preset.Id), IsOnline);
        menu.Items.Add(new Separator { Style = (Style)FindResource("SettingsActionMenuSeparator") });
        AddMenuItem("Delete preset…", "\uE74D", () => DeleteNamedPreset(preset));
        more.ContextMenu = menu;
        more.Click += (_, _) => menu.IsOpen = true;
        more.Unloaded += (_, _) => menu.IsOpen = false;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(apply);
        buttons.Children.Add(more);
        string signal = profile?.Hdr switch { true => "HDR", false => "SDR", _ => "Saved settings" };
        string apps = linked.Length switch { 0 => "No linked apps", 1 => "1 linked app", _ => $"{linked.Length} linked apps" };
        var card = ProfileCard("\uE8B7", preset.Name, $"{signal} · {apps}", buttons);
        if (presetWithOpenLinks == preset.Id)
            foreach (var path in linked)
            {
                var app = Row(card, Path.GetFileName(path));
                app.ToolTip = path;
                Put(app, ProfileButton("Unlink", () => RemovePresetLink(path)), 1);
            }

        void AddMenuItem(string title, string icon, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = title, Icon = Glyph(icon, 14), IsEnabled = enabled,
                Style = (Style)FindResource("SettingsActionMenuItem") };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private CustomPopupPlacement[] PlacePresetMenu(FrameworkElement anchor, Size popup, Size target)
    {
        const double gap = 4;
        const double inset = 8;
        var origin = anchor.TranslatePoint(new Point(), Viewport);
        double left = inset - origin.X;
        double right = Math.Max(left, Viewport.ActualWidth - inset - origin.X - popup.Width);
        double top = inset - origin.Y;
        double bottom = Math.Max(top, Viewport.ActualHeight - inset - origin.Y - popup.Height);
        double x = Math.Clamp(target.Width - popup.Width, left, right);
        double below = target.Height + gap;
        double y = Math.Clamp(below <= bottom ? below : -popup.Height - gap, top, bottom);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.None)];
    }

    private bool PresetNameAvailable(string name, Guid? except = null) =>
        preferences.Presets?.Any(item => item.Id != except && StringComparer.OrdinalIgnoreCase.Equals(item.Name, name)) != true;

    private void CaptureNamedPreset(string name, Guid? id = null)
    {
        name = name.Trim();
        if (!IsOnline || firmwareBusy || resettingMonitor || writing?.CapturePreset is not null ||
            requests.Any(request => request.CapturePreset is not null))
            return;
        if (string.IsNullOrWhiteSpace(name))
            return;
        if (id is null && !PresetNameAvailable(name))
        {
            Report("That preset name is already in use. Choose another name or update the existing preset.", true);
            return;
        }

        Flush();
        Enqueue(new(CapturePreset: new(id ?? Guid.NewGuid(), name, id.HasValue)));
    }

    private void SaveCapturedPreset(PresetCapture capture, JsonElement profile)
    {
        ParseProfile(profile);
        var presets = (preferences.Presets ?? []).ToList();
        int existing = presets.FindIndex(preset => preset.Id == capture.Id);
        if (capture.Replacing && existing < 0)
            return;
        if (existing < 0 && !PresetNameAvailable(capture.Name))
        {
            Report("That preset name is already in use. Choose another name or update the existing preset.", true);
            return;
        }
        var preset = new NamedPreset(capture.Id, existing < 0 ? capture.Name : presets[existing].Name, profile);
        if (existing < 0)
            presets.Add(preset);
        else
            presets[existing] = preset;
        if (!SavePreferences(preferences with { Presets = presets }, presetsOnly: true))
            return;
        if (!capture.Replacing && string.Equals(presetNameDraft.Trim(), capture.Name, StringComparison.Ordinal))
        {
            presetNameDraft = "";
            presetEditorOpen = false;
        }
        ResetLinkedProfile();
        if (page.Name == Settings.SavedSettingsPage)
            Render();
        Report(capture.Replacing ? $"Updated {preset.Name}" : $"Saved {preset.Name}");
    }

    private void RenamePreset(NamedPreset preset)
    {
        var name = AskName("Rename preset", "Preset name", preset.Name, candidate => PresetNameAvailable(candidate, preset.Id));
        if (name is null || name == preset.Name) return;
        var presets = (preferences.Presets ?? []).Select(item => item.Id == preset.Id ? item with { Name = name } : item).ToList();
        if (SavePreferences(preferences with { Presets = presets }, presetsOnly: true))
            Render();
    }

    private void AddLinkedPreset(NamedPreset preset)
    {
        var path = ChooseRunningApp(preset.Name);
        if (path is null) return;
        if (!string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            Report("Choose a Windows executable (.exe).", true);
            return;
        }
        var links = new Dictionary<string, Guid>(preferences.PresetLinks ?? [], StringComparer.OrdinalIgnoreCase);
        if (links.TryGetValue(path, out var previous))
        {
            if (previous == preset.Id)
                return;
            var other = preferences.Presets?.Find(item => item.Id == previous)?.Name;
            if (MessageBox.Show(this, $"Link {Path.GetFileName(path)} to {preset.Name} instead of {other}?",
                    "Change app link", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
        }
        links[path] = preset.Id;
        if (SavePreferences(preferences with { PresetLinks = links }, presetsOnly: true))
        {
            presetWithOpenLinks = preset.Id;
            ResetLinkedProfile();
            Render();
            Report($"Linked {Path.GetFileName(path)} to {preset.Name}");
        }
    }

    private void RemovePresetLink(string path)
    {
        var links = new Dictionary<string, Guid>(preferences.PresetLinks ?? [], StringComparer.OrdinalIgnoreCase);
        if (links.Remove(path) && SavePreferences(preferences with { PresetLinks = links }, presetsOnly: true))
        {
            ResetLinkedProfile();
            Render();
        }
    }

    private void DeleteNamedPreset(NamedPreset preset)
    {
        bool linked = preferences.PresetLinks?.ContainsValue(preset.Id) == true;
        var question = linked ? $"Delete {preset.Name} and remove its app links?" : $"Delete {preset.Name}?";
        if (MessageBox.Show(this, question, "Delete preset", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var presets = (preferences.Presets ?? []).Where(item => item.Id != preset.Id).ToList();
        var links = (preferences.PresetLinks ?? []).Where(link => link.Value != preset.Id)
            .ToDictionary(link => link.Key, link => link.Value, StringComparer.OrdinalIgnoreCase);
        if (SavePreferences(preferences with { Presets = presets, PresetLinks = links }, presetsOnly: true))
        {
            ResetLinkedProfile();
            Render();
        }
    }

    private static MonitorRequest PresetRequest(ProfileRestore profile, string label) => profile.Mode is null
        ? new(profile.Values, PresetLabel: label) : new(SavedMode: profile.Mode, PresetLabel: label);

    private void CheckLinkedProfile()
    {
        if (preferences.PresetLinks is not { Count: > 0 } links || !IsOnline || snapshot is null || firmwareBusy ||
            running || drafts.Count > 0 || closed || exiting)
            return;

        ApplyForegroundProfile(DesktopSettings.ForegroundApplication(), links, snapshot);
    }

    private void ApplyForegroundProfile(string? active, Dictionary<string, Guid> links, MonitorSnapshot current)
    {
        if (!string.Equals(active, foregroundProfileApp, StringComparison.OrdinalIgnoreCase))
        {
            ResetLinkedProfile();
            foregroundProfileApp = active;
        }

        if (linkedProfileApplied || active is null || !links.TryGetValue(active, out var presetId) ||
            preferences.Presets?.Find(preset => preset.Id == presetId) is not { } selected)
            return;

        bool signalReady = linkedProfileSignal is bool expected && current.Hdr == expected;
        long now = Environment.TickCount64;
        if (now < linkedProfileRetryAt && !signalReady)
            return;
        try
        {
            var profile = ReadProfileRestore(selected.Profile);
            if (profile.Hdr is bool hdr && current.Hdr != hdr)
            {
                SetLinkedActivity($"Waiting for {(hdr ? "HDR" : "SDR")} · {selected.Name} · {Path.GetFileName(active)}");
                linkedProfileSignal = hdr;
                linkedProfileNeedsRefresh = false;
                linkedProfileRetryAt = now + 4000;
                Enqueue(new());
                return;
            }
            linkedProfileSignal = null;
            if (linkedProfileNeedsRefresh)
            {
                linkedProfileNeedsRefresh = false;
                Enqueue(new());
                return;
            }
            linkedProfileRequest = PresetRequest(profile, selected.Name);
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
        SetLinkedActivity($"{(applied ? "Applied" : "Could not apply")} {request.PresetLabel} · {Path.GetFileName(foregroundProfileApp)} · {DateTime.Now:t}");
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
