using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace MonitorControl;

public partial class MainWindow
{
    private DesktopPreferences preferences = DesktopPreferences.Load();
    private readonly Dictionary<int, string> registeredShortcuts = new();
    private readonly DispatcherTimer gKeyTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer appLinkTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool recordingShortcut;
    private bool readingGKey;
    private bool gKeyWasPressed;
    private bool applyingWindowLayout;

    private static readonly string[] ShortcutActions = ["Increase brightness", "Decrease brightness", "Switch input source",
        "Toggle refresh rate indicator", "Start timer", "Stop timer", "Open quick access"];
    private static readonly string[] GKeyActions = ["Off", "Open settings", "Open window layouts", "Switch input source",
        "Toggle PIP", "Toggle PBP", "Info on screen", "Open quick access"];

    private void StartShortcuts(IntPtr window)
    {
        for (int index = 0; index < ShortcutActions.Length; index++)
        {
            var action = ShortcutActions[index];
            if (preferences.Shortcuts.TryGetValue(action, out var shortcut) &&
                DesktopSettings.RegisterHotKey(window, index + 1, shortcut.Modifiers | 0x4000, shortcut.Key))
                registeredShortcuts[index + 1] = action;
        }
        gKeyTimer.Tick += async (_, _) => await PollGKey();
        gKeyTimer.IsEnabled = preferences.GKey != "Off";
        appLinkTimer.Tick += (_, _) => CheckLinkedProfile();
        appLinkTimer.IsEnabled = preferences.PresetLinks?.Count > 0;
    }

    private async Task PollGKey()
    {
        if (closed || exiting || !IsOnline || running || firmwareBusy || readingGKey || preferences.GKey == "Off")
            return;
        readingGKey = true;
        try
        {
            var action = preferences.GKey;
            var binding = preferences.GKeyBinding;
            var reply = await monitorClient.SendAsync(new(GKey: true));
            bool pressed = reply.Pressed && !gKeyWasPressed;
            gKeyWasPressed = reply.Pressed;
            if (pressed && !closed && !exiting && !firmwareBusy && !running && IsOnline &&
                action == preferences.GKey && binding == preferences.GKeyBinding)
                await RunGKeyAsync();
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or System.Text.Json.JsonException)
        {
            gKeyWasPressed = false;
            RefreshQuickAccess();
        }
        finally
        {
            readingGKey = false;
        }
    }

    private void RunShortcut(string action)
    {
        switch (action)
        {
            case "Open settings": ShowSettings(); return;
            case "Open quick access": quickAccess.Toggle(); return;
            case "Open window layouts":
                ShowSettings();
                Navigate(Settings.Pages.Single(item => item.Name == "Windows settings"));
                return;
        }
        var change = action switch
        {
            "Increase brightness" => ("Brightness", 1),
            "Decrease brightness" => ("Brightness", -1),
            "Switch input source" => ("InputSource", 1),
            "Toggle refresh rate indicator" => ("RefreshRateOnOff", 1),
            "Info on screen" => ("Information", 1),
            "Toggle PIP" => ("PIPOnOff", 1),
            "Toggle PBP" => ("PBPOnOff", 1),
            "Start timer" => ("TimerOnOff", 1),
            "Stop timer" => ("TimerOnOff", 0),
            _ => ("", 0)
        };
        var (key, adjustment) = change;
        if (!IsOnline || snapshot is null || PresentValue(key) is not int current ||
            snapshot.Availability.GetValueOrDefault(key, 1) != 1 || !snapshot.Limits.TryGetValue(key, out var range))
            return;
        int value = key switch
        {
            "Brightness" => Math.Clamp(current + adjustment, range[0], range[1]),
            "TimerOnOff" => adjustment,
            _ => (current + adjustment) % (range[1] + 1)
        };
        if (current != value)
            Stage(key, value);
    }

    private void RenderShortcuts()
    {
        RenderGKey();

        var keyboard = Card("Keyboard shortcuts");
        for (int index = 0; index < ShortcutActions.Length; index++)
        {
            var id = index + 1;
            var action = ShortcutActions[index];
            var current = preferences.Shortcuts.GetValueOrDefault(action);
            var row = Row(keyboard, action, subtitle: current is not null && !registeredShortcuts.ContainsKey(id)
                ? "This shortcut is already in use. Choose a different combination." : null);
            var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal };
            var edit = ActionButton(current?.Caption ?? "Set shortcut");
            var clear = ActionButton("Clear", () => ChangeShortcut(id, action, null));
            clear.IsEnabled = current is not null;
            clear.Margin = new Thickness(8, 0, 0, 0);
            void EndRecording()
            {
                recordingShortcut = false;
                edit.Content = current?.Caption ?? "Set shortcut";
            }
            edit.Click += (_, _) => { edit.Focus(); recordingShortcut = true; edit.Content = "Press shortcut…"; };
            edit.LostKeyboardFocus += (_, _) => EndRecording();
            edit.PreviewKeyDown += (_, e) =>
            {
                if (!recordingShortcut)
                    return;
                e.Handled = true;
                if (e.Key == Key.Escape)
                    EndRecording();
                else if (DesktopSettings.ReadShortcut(e) is { } captured)
                {
                    EndRecording();
                    ChangeShortcut(id, action, captured);
                }
            };
            AutomationProperties.SetName(edit, $"Keyboard shortcut for {action}");
            buttons.Children.Add(edit);
            buttons.Children.Add(clear);
            Put(row, buttons, 1);
        }
    }

    private void ChangeShortcut(int id, string action, Shortcut? shortcut)
    {
        var window = new WindowInteropHelper(this).Handle;
        var old = preferences.Shortcuts.GetValueOrDefault(action);
        if (registeredShortcuts.Remove(id))
            DesktopSettings.UnregisterHotKey(window, id);
        if (shortcut is not null && !DesktopSettings.RegisterHotKey(window, id, shortcut.Modifiers | 0x4000, shortcut.Key))
        {
            RestoreOldShortcut();
            Report("That key combination is reserved or already in use.", true);
            return;
        }
        var shortcuts = new Dictionary<string, Shortcut>(preferences.Shortcuts);
        if (shortcut is null)
            shortcuts.Remove(action);
        else
            shortcuts[action] = shortcut;
        if (SavePreferences(preferences with { Shortcuts = shortcuts }))
        {
            if (shortcut is not null)
                registeredShortcuts[id] = action;
            Report("");
            Render();
        }
        else
        {
            DesktopSettings.UnregisterHotKey(window, id);
            RestoreOldShortcut();
        }

        void RestoreOldShortcut()
        {
            if (old is not null && DesktopSettings.RegisterHotKey(window, id, old.Modifiers | 0x4000, old.Key))
                registeredShortcuts[id] = action;
        }
    }

    private bool SavePreferences(DesktopPreferences updated, bool presetsOnly = false)
    {
        try
        {
            if (presetsOnly)
                updated.SavePresets();
            else
                updated.Save();
            preferences = updated;
            appLinkTimer.IsEnabled = preferences.PresetLinks?.Count > 0;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Report(error is InvalidDataException ? error.Message :
                presetsOnly ? "Windows could not save your presets." : "Windows could not save your app preferences.", true);
            return false;
        }
    }

    private void RenderWindowsSettings()
    {
        RenderWindowLayouts();
        var display = Card("Display and accessibility");
        AddWindowsButton(display, "Windows display settings", "Open", () => DesktopSettings.Open("ms-settings:display"));
        var projection = Row(display, "Projection mode");
        var modes = Choose("Projection mode", ["PC screen only", "Duplicate", "Extend", "Second screen only"], -1);
        var project = ActionButton("Apply", () => ExecuteWindows(() => DesktopSettings.Project(1u << modes.SelectedIndex)));
        project.IsEnabled = false;
        project.Margin = new Thickness(8, 0, 0, 0);
        modes.SelectionChanged += (_, _) => project.IsEnabled = modes.SelectedIndex >= 0;
        var projectionActions = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal };
        projectionActions.Children.Add(modes);
        projectionActions.Children.Add(project);
        Put(projection, projectionActions, 1);

        var mouse = Card("Mouse");
        try
        {
            WindowsSlider(mouse, "Pointer speed", DesktopSettings.PointerSpeed, 1, 20, 1, "", DesktopSettings.SetPointerSpeed);
            WindowsSlider(mouse, "Double-click interval", DesktopSettings.DoubleClickTime, 100, 5000, 50, " ms", DesktopSettings.SetDoubleClickTime);
            var scrolling = Row(mouse, "Vertical scrolling", description: "Choose how many lines the mouse wheel scrolls per notch, or scroll one screen at a time.");
            var current = DesktopSettings.ScrollLines;
            var lines = Enumerable.Range(0, 21).Select(value => (uint)value).Append(uint.MaxValue).Append(current).Distinct().ToArray();
            var lineChoice = Choose("Vertical scrolling", lines.Select(value => value == uint.MaxValue ? "One screen" : $"{value} lines").ToArray(),
                Array.IndexOf(lines, current));
            lineChoice.SelectionChanged += (_, _) =>
            {
                if (lineChoice.SelectedIndex >= 0)
                    ExecuteWindows(() => DesktopSettings.SetScrollLines(lines[lineChoice.SelectedIndex]));
            };
            Put(scrolling, lineChoice, 1);
        }
        catch (Win32Exception)
        {
            AddWindowsButton(mouse, "Mouse settings", "Open", () => DesktopSettings.Open("ms-settings:mousetouchpad"));
        }
    }

    private void AddWindowsButton(Panel card, string label, string buttonText, Action action)
    {
        var row = Row(card, label);
        var button = ActionButton(buttonText, () => ExecuteWindows(action));
        button.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetName(button, $"{buttonText} {label}");
        Put(row, button, 1);
    }

    private void WindowsSlider(Panel card, string label, uint current, int min, int max, int step, string unit, Action<uint> set)
    {
        var row = Row(card, label);
        SizeSliderColumn(row);
        var values = new Grid();
        values.ColumnDefinitions.Add(new ColumnDefinition());
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        var number = Text($"{current}{unit}", 13, "Muted");
        number.HorizontalAlignment = HorizontalAlignment.Right;
        var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = step, SmallChange = step,
            LargeChange = step * 4, Value = current };
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, _) =>
        {
            number.Text = $"{Math.Round(slider.Value)}{unit}";
            if (!slider.IsMouseCaptureWithin)
                Commit();
        };
        slider.LostMouseCapture += (_, _) => Commit();
        Put(values, slider, 0);
        Put(values, number, 1);
        Put(row, values, 1);

        void Commit()
        {
            var next = (uint)Math.Round(slider.Value);
            if (next != current)
                ExecuteWindows(() => { set(next); current = next; });
        }
    }

    private void RenderWindowLayouts()
    {
        var layout = Card("Window layouts");
        var body = new StackPanel { Margin = new Thickness(16, 10, 16, 14) };
        layout.Children.Add(body);
        var presets = WindowLayouts.Presets.Concat(WindowLayouts.LegacyPresets).ToDictionary();
        var shape = WindowLayouts.Presets.ContainsKey(preferences.Layout) ? preferences.Layout : "Two columns";
        var displays = Forms.Screen.AllScreens;
        var msiDisplays = displays.Select(DesktopSettings.IsMsiTarget).ToArray();
        var window = new WindowInteropHelper(this).Handle;
        int selectedDisplay = Array.IndexOf(displays, Forms.Screen.FromHandle(window));
        var target = Choose("Target display", displays.Select((display, index) => msiDisplays[index] ? "MSI PRO MAX 341QPXW14G" :
            $"Display {index + 1} · {display.Bounds.Width} × {display.Bounds.Height}").ToArray(),
            displays.Length > 0 ? Math.Max(0, selectedDisplay) : -1);
        Put(Row(body, "Target display"), target, 1);

        var savedRow = Row(body, "Saved layouts");
        var savedPicker = Choose("Saved layout", [], -1);
        var savedActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        savedActions.Children.Add(savedPicker);
        Put(savedRow, savedActions, 1);
        var tiles = new UniformGrid { Columns = 6, Margin = new Thickness(-3, 8, -3, 8) };
        tiles.SizeChanged += (_, e) => tiles.Columns = e.NewSize.Width >= 620 ? 6 : e.NewSize.Width >= 382 ? 4 : 3;
        body.Children.Add(tiles);
        var buttons = new Dictionary<string, Button>();
        var assignments = new IntPtr[presets.Values.Max(zones => zones.Length)];
        IReadOnlyList<OpenWindow> windows = [];
        int selectedZone = 0;
        var zoneButtons = new List<Button>();
        bool updatingPicker = false;

        var frame = new Border { Padding = new Thickness(12, 8, 12, 4), Background = Brush("Background"),
            BorderBrush = Brush("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) };
        body.Children.Add(frame);
        var assignmentLabel = Text("", 13, weight: FontWeights.SemiBold);
        var assignmentRow = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        assignmentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        assignmentRow.ColumnDefinitions.Add(new ColumnDefinition());
        assignmentLabel.Margin = new Thickness(0, 0, 12, 0);
        assignmentLabel.VerticalAlignment = VerticalAlignment.Center;
        Put(assignmentRow, assignmentLabel, 0);
        var picker = Choose("Window for selected zone", [], -1);
        picker.HorizontalAlignment = HorizontalAlignment.Stretch;
        picker.MinWidth = 0;
        Put(assignmentRow, picker, 1);
        body.Children.Add(assignmentRow);

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 9, 0, 0) };
        body.Children.Add(footer);
        var placementFeedback = Text("", 13, "Muted");
        placementFeedback.Margin = new Thickness(0, 8, 0, 0);
        placementFeedback.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(placementFeedback, AutomationLiveSetting.Polite);
        body.Children.Add(placementFeedback);
        var clear = ActionButton("Clear assignments");
        var apply = ActionButton("Apply layout");
        var library = ReadLayoutLibrary();
        var saveLayout = ActionButton("Save layout…");
        var loadLayout = ActionButton("Load");
        var deleteLayout = ActionButton("Delete…");
        var fill = ActionButton("Fill empty zones");
        fill.ToolTip = "Suggest open windows on this display first, putting the frontmost ones in larger zones.";
        var refresh = ActionButton("Refresh windows", UpdateWindows);
        apply.Click += async (_, _) => await ApplyLayout();
        clear.Click += (_, _) => { Array.Clear(assignments); UpdateAssignments(); };
        fill.Click += (_, _) => FillEmptyZones();
        saveLayout.Click += (_, _) => SaveLayout();
        loadLayout.Click += (_, _) => LoadLayout();
        deleteLayout.Click += (_, _) => DeleteLayout();
        foreach (var action in new[] { loadLayout, deleteLayout })
        {
            action.Margin = new Thickness(4, 0, 0, 0);
            savedActions.Children.Add(action);
        }
        savedPicker.SelectionChanged += (_, _) => loadLayout.IsEnabled = deleteLayout.IsEnabled = savedPicker.SelectedIndex >= 0;
        SyncLibrary(null);
        foreach (var button in new[] { fill, refresh, clear, saveLayout, apply })
        {
            button.Margin = new Thickness(8, 3, 0, 0);
            footer.Children.Add(button);
        }

        foreach (var (name, zones) in WindowLayouts.Presets)
        {
            var diagram = new LayoutDiagram(zones) { Width = 74, Height = 34,
                IsHitTestVisible = false };
            for (int index = 0; index < zones.Length; index++)
            {
                var number = Text((index + 1).ToString(), 10, weight: FontWeights.SemiBold);
                number.HorizontalAlignment = HorizontalAlignment.Center;
                number.VerticalAlignment = VerticalAlignment.Center;
                diagram.Children.Add(new Border { Background = Brush("SelectionFill"), BorderBrush = Brush("Muted"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Margin = new Thickness(.5), Child = number });
            }
            var thumbnail = new StackPanel();
            thumbnail.Children.Add(new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = diagram });
            thumbnail.Children.Add(new TextBlock { Text = name, FontSize = 11, Margin = new Thickness(0, 4, 0, 0),
                TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
            var button = ActionButton(thumbnail, () =>
            {
                if (shape == name)
                    return;
                if (presets[name].Length < presets[shape].Length)
                    Array.Clear(assignments, presets[name].Length, assignments.Length - presets[name].Length);
                shape = name;
                selectedZone = Math.Min(selectedZone, zones.Length - 1);
                BuildPreview();
            });
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(4, 6, 4, 6);
            button.Margin = new Thickness(3);
            AutomationProperties.SetAutomationId(button, $"WindowLayout-{name}");
            AutomationProperties.SetName(button, $"{name} layout");
            button.ToolTip = $"{name} · {zones.Length} {(zones.Length == 1 ? "zone" : "zones")}";
            buttons.Add(name, button);
            tiles.Children.Add(button);
        }

        target.SelectionChanged += (_, _) => BuildPreview();
        picker.SelectionChanged += (_, _) =>
        {
            if (!updatingPicker && picker.SelectedItem is WindowChoice item)
            {
                assignments[selectedZone] = item.Handle;
                UpdateAssignments();
            }
        };
        UpdateWindows();

        void SyncLibrary(string? select)
        {
            savedPicker.ItemsSource = library.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            savedPicker.SelectedItem = select;
            savedRow.Visibility = library.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            loadLayout.IsEnabled = deleteLayout.IsEnabled = savedPicker.SelectedIndex >= 0;
        }

        void SaveLayout()
        {
            if (target.SelectedIndex < 0) return;
            var handles = assignments.Take(presets[shape].Length).ToArray();
            var apps = handles.Select(handle => DesktopSettings.ApplicationPath(windows.FirstOrDefault(item => item.Handle == handle))).ToArray();
            if (handles.Where((handle, index) => handle != IntPtr.Zero && apps[index] == null).Any())
            {
                Report("One of the assigned apps is unavailable. Refresh windows and choose it again.", true);
                return;
            }
            var name = AskName("Save window layout", "Layout name", "", candidate => !library.ContainsKey(candidate));
            if (name is null) return;
            var updated = new Dictionary<string, SavedWindowLayout>(library, StringComparer.OrdinalIgnoreCase)
            { [name] = new(shape, displays[target.SelectedIndex].DeviceName, apps, VendorOrder: true) };
            if (!StoreLayoutLibrary(updated)) return;
            library = updated;
            SyncLibrary(name);
            Report($"Saved {name}");
        }

        void LoadLayout()
        {
            if (savedPicker.SelectedItem is not string name || !library.TryGetValue(name, out var saved)) return;
            windows = DesktopSettings.OpenWindows();
            shape = saved.Shape;
            selectedZone = 0;
            Array.Clear(assignments);
            var matches = ResolveSavedWindows(saved, windows);
            matches.CopyTo(assignments, 0);
            int missing = saved.Apps.Count(path => path is not null) - matches.Count(handle => handle != IntPtr.Zero);
            var display = Array.FindIndex(displays, item => item.DeviceName == saved.Display);
            target.SelectedIndex = display;
            BuildPreview();
            var feedback = missing == 0 ? $"Loaded {name}." : $"Loaded {name}. {missing} {(missing == 1 ? "assigned window is" : "assigned windows are")} unavailable.";
            if (display < 0) feedback += " Choose a target display before applying.";
            Report(feedback);
        }

        void DeleteLayout()
        {
            if (savedPicker.SelectedItem is not string name || MessageBox.Show(this, $"Delete {name}?", "Delete layout",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var updated = new Dictionary<string, SavedWindowLayout>(library, StringComparer.OrdinalIgnoreCase);
            updated.Remove(name);
            if (!StoreLayoutLibrary(updated)) return;
            library = updated;
            SyncLibrary(null);
        }

        async Task ApplyLayout()
        {
            if (target.SelectedIndex < 0)
                return;
            var selected = assignments.Take(presets[shape].Length).ToArray();
            int requested = selected.Count(handle => handle != IntPtr.Zero);
            if (requested == 0)
                return;
            placementFeedback.Visibility = Visibility.Collapsed;
            body.IsEnabled = false;
            Report("Placing windows…");
            try
            {
                var display = displays[target.SelectedIndex];
                var results = await PlaceLayoutAsync(selected, shape, display, windows);
                var details = results.Select((reason, index) => (reason, index)).Where(result => result.reason is not null)
                    .Select(result => $"Zone {result.index + 1} · {windows.FirstOrDefault(item => item.Handle == selected[result.index]).Name ?? "Window"}\n{result.reason!.Message}")
                    .ToArray();
                placementFeedback.Text = string.Join("\n\n", details);
                placementFeedback.Visibility = details.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                int placed = requested - details.Length;
                var summary = details.Length == 0 ? "Window layout applied" : $"{placed} of {requested} windows placed";
                if (placed == 0 || SavePreferences(preferences with { Layout = shape }))
                    Report(summary, placed == 0);
            }
            catch (InvalidOperationException error)
            {
                Report(error.Message, true);
            }
            finally
            {
                body.IsEnabled = true;
            }
        }

        void FillEmptyZones()
        {
            if (target.SelectedIndex < 0) return;
            UpdateWindows();
            var display = displays[target.SelectedIndex];
            var candidates = windows.Where(item => !assignments.Contains(item.Handle))
                .OrderBy(item => DesktopSettings.IsIconic(item.Handle))
                .ThenByDescending(item => Forms.Screen.FromHandle(item.Handle).DeviceName == display.DeviceName)
                .Select(item => item.Handle);
            var zones = presets[shape];
            var empty = Enumerable.Range(0, zones.Length).Where(i => assignments[i] == IntPtr.Zero)
                .OrderByDescending(i => zones[i].Width * zones[i].Height);
            int added = 0;
            foreach (var (zone, handle) in empty.Zip(candidates).ToArray())
            {
                assignments[zone] = handle;
                added++;
            }
            UpdateAssignments();
            placementFeedback.Text = added == 0 ? "No additional windows available." : "Review the assignments, then choose Apply layout.";
            placementFeedback.Visibility = Visibility.Visible;
        }

        void UpdateWindows()
        {
            var refreshed = DesktopSettings.OpenWindows();
            for (int zone = 0; zone < assignments.Length; zone++)
            {
                var handle = assignments[zone];
                if (handle == IntPtr.Zero) continue;
                var owner = windows.FirstOrDefault(item => item.Handle == handle).Owner;
                if (!refreshed.Any(item => item.Handle == handle && item.Owner == owner))
                    assignments[zone] = IntPtr.Zero;
            }
            windows = refreshed;
            BuildPreview();
        }

        void BuildPreview()
        {
            placementFeedback.Visibility = Visibility.Collapsed;
            foreach (var (name, button) in buttons)
            {
                button.Background = Brush(name == shape ? "Raised" : "Surface");
                button.BorderBrush = Brush(name == shape ? "Muted" : "Border");
                AutomationProperties.SetItemStatus(button, name == shape ? "Selected" : "");
            }
            zoneButtons.Clear();
            if (target.SelectedIndex < 0)
            {
                fill.IsEnabled = saveLayout.IsEnabled = false;
                frame.Child = Text(displays.Length == 0 ? "Windows did not report any displays." : "Choose a target display.", 13, "Muted");
                apply.IsEnabled = clear.IsEnabled = picker.IsEnabled = false;
                return;
            }

            var display = displays[target.SelectedIndex];
            var bounds = display.Bounds;
            var zones = presets[shape];
            var diagram = new LayoutDiagram(zones)
            {
                Background = new SolidColorBrush(Color.FromArgb(197, 20, 22, 25)),
                ClipToBounds = true
            };
            for (int zone = 0; zone < zones.Length; zone++)
            {
                int slot = zone;
                var button = ActionButton("", () => { selectedZone = slot; UpdateAssignments(); });
                button.MinWidth = button.MinHeight = 0;
                button.VerticalAlignment = VerticalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Margin = new Thickness(.5);
                button.Padding = new Thickness(5, 2, 5, 2);
                button.Foreground = Brushes.White;
                AutomationProperties.SetAutomationId(button, $"WindowZone-{slot + 1}");
                zoneButtons.Add(button);
                diagram.Children.Add(button);
            }
            frame.Child = DevicePreview.Frame(diagram, bounds.Width / (double)bounds.Height, msiDisplays[target.SelectedIndex], 282);
            UpdateAssignments();
        }

        void UpdateAssignments()
        {
            placementFeedback.Visibility = Visibility.Collapsed;
            var choices = windows.Where(item => item.Handle == assignments[selectedZone] || !assignments.Contains(item.Handle))
                .Select(item => new WindowChoice(item.Handle, item.Name)).Prepend(new WindowChoice(IntPtr.Zero, "No window selected")).ToArray();
            assignmentLabel.Text = $"Zone {selectedZone + 1}";
            AutomationProperties.SetName(picker, $"Window for zone {selectedZone + 1}");
            updatingPicker = true;
            picker.ItemsSource = choices;
            picker.SelectedIndex = Array.FindIndex(choices, item => item.Handle == assignments[selectedZone]);
            updatingPicker = false;
            picker.IsEnabled = choices.Length > 1;

            for (int zone = 0; zone < zoneButtons.Count; zone++)
            {
                var button = zoneButtons[zone];
                var title = windows.FirstOrDefault(item => item.Handle == assignments[zone]).Name;
                string label = (zone + 1).ToString();
                bool selected = zone == selectedZone;
                var caption = new TextBlock { Text = title ?? label, Foreground = Brushes.White, FontSize = title is null ? 18 : 15,
                    FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
                button.Content = caption;
                button.Background = new SolidColorBrush(selected ? Color.FromArgb(213, 64, 68, 74) : Color.FromArgb(146, 33, 37, 43));
                button.BorderBrush = selected ? Brushes.White : Brushes.Gray;
                AutomationProperties.SetName(button, title is null ? $"Zone {label}" : $"Zone {label}, {title}");
                AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
                button.ToolTip = title is null ? $"Assign a window to zone {label}" : $"Zone {label} · {title}";
            }
            fill.IsEnabled = target.SelectedIndex >= 0 && assignments.Take(presets[shape].Length).Contains(IntPtr.Zero);
            clear.IsEnabled = assignments.Any(handle => handle != IntPtr.Zero);
            saveLayout.IsEnabled = apply.IsEnabled = clear.IsEnabled && target.SelectedIndex >= 0;
        }
    }

    private sealed record WindowChoice(IntPtr Handle, string Name)
    {
        public override string ToString() => Name;
    }

    private async Task<WindowPlacementIssue?[]> PlaceLayoutAsync(IntPtr[] windows, string shape, Forms.Screen display, IReadOnlyList<OpenWindow> open)
    {
        if (applyingWindowLayout)
            throw new InvalidOperationException("A window layout is already being applied.");
        applyingWindowLayout = true;
        try
        {
            var owners = windows.Select(handle => open.FirstOrDefault(item => item.Handle == handle).Owner).ToArray();
            var issues = await DesktopSettings.ArrangeAsync(windows, shape, display, owners);
            if (issues.Any(issue => issue?.NeedsElevation == true))
            {
                Report("Waiting for Windows permission to move administrator windows…");
                await ElevatedLayout.RetryAsync(windows, owners, shape, display, issues);
            }
            return issues;
        }
        finally
        {
            applyingWindowLayout = false;
        }
    }

    private void ExecuteWindows(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            Report(error.Message, true);
        }
    }
}
