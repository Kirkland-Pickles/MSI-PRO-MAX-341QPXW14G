using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MonitorControl;

public partial class MainWindow : Window
{
    private readonly MonitorClient monitorClient = new();
    private readonly Queue<MonitorRequest> requests = new();
    private readonly Dictionary<string, int> drafts = new();
    private readonly Dictionary<string, string> kvmDrafts = new();
    private readonly Dictionary<string, Action<int?>> updateEditors = new();
    private readonly Dictionary<string, (Button Link, Border Marker, Expander? Group)> navigation = new();
    private readonly Dictionary<string, string> selectedTabs = new();
    private readonly HashSet<string> profileKeys = new();
    private readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(170) };
    private readonly DispatcherTimer reconnect = new() { Interval = TimeSpan.FromSeconds(4) };
    private Page page = Settings.Pages[0];
    private MonitorSnapshot? snapshot;
    private string? firmware;
    private string connectionState = "checking";
    private bool running;
    private bool syncing;
    private bool closeWhenSaved;
    private MonitorRequest? writing;
    private Dictionary<string, int>? profilePreview;
    private JsonElement? modePreview;
    private readonly Dictionary<(string Page, string Section), bool> expandedSections = new();
    private Border? layoutPreview;
    private PipLayout? renderedPipLayout;
    private readonly QuickAccess quickAccess;
    private bool exiting;
    private bool closed;
    private bool refreshRequested;
    private bool monitorSessionStarted;
    private bool resettingMonitor;
    private string kvmPort = "usb-b";
    private Action? syncKvmEditor;

    public MainWindow()
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        Width = Math.Clamp(workArea.Width - 48, MinWidth, Width);
        Height = Math.Clamp(workArea.Height - 32, MinHeight, Height);
        quickAccess = new QuickAccess(this);
        Navigation.Children.Add(NavigationLink("General"));
        Navigation.Children.Add(new Border { Height = 1, Background = Brush("Border"), Margin = new Thickness(8, 2, 8, 5) });
        AddNavigationGroup("Display", "\uE7F8", true, "Image", "OLED Care", "On-screen display");
        AddNavigationGroup("Connections", "\uE88E", true, Settings.InputsPage, "PIP/PBP");
        AddNavigationGroup("Controls & Windows", "\uE765", false, "Presence sensor", "Shortcuts", "Windows settings");
        AddNavigationGroup("Tools", "\uE90F", false, Settings.SavedSettingsPage, "Firmware");
        settle.Tick += (_, _) => Flush();
        reconnect.Tick += (_, _) =>
        {
            if (!IsOnline && (IsVisible || quickAccess.IsVisible || gKeyTimer.IsEnabled || appLinkTimer.IsEnabled))
                RefreshQuickAccess();
        };
        Loaded += (_, _) => StartMonitorSession();
        serialRemask.Tick += (_, _) => MaskSerial();
        Deactivated += (_, _) => MaskSerial();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Search.Focus();
                Search.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                RefreshConnection();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Search.Text.Length > 0)
            {
                Search.Clear();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && MonitorPage.Visibility == Visibility.Visible)
            {
                CloseMonitorPreview();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && serialRemask.IsEnabled)
            {
                MaskSerial();
                e.Handled = true;
            }
        };
        SourceInitialized += (_, _) =>
        {
            var window = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(window) is { } source)
            {
                ApplyWindowBackdrop(source);
                source.AddHook(WindowMessage);
            }
            StartShortcuts(window);
        };
        Closing += (_, e) =>
        {
            if (!exiting)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            if (!running && drafts.Count == 0)
                return;
            e.Cancel = true;
            closeWhenSaved = true;
            Flush();
        };
        Closed += (_, _) =>
        {
            closed = true;
            serialRemask.Stop();
            reconnect.Stop();
            gKeyTimer.Stop();
            appLinkTimer.Stop();
            monitorClient.Dispose();
            quickAccess.Dispose();
        };
        Render();
    }

    internal void StartInTray()
    {
        new WindowInteropHelper(this).EnsureHandle();
        StartMonitorSession();
    }

    private void StartMonitorSession()
    {
        if (monitorSessionStarted)
            return;
        monitorSessionStarted = true;
        reconnect.Start();
        Enqueue(new());
    }

    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private void ApplyWindowBackdrop(HwndSource source)
    {
        const int immersiveDarkMode = 20, systemBackdrop = 38, mica = 2;
        int dark = Appearance.Dark ? 1 : 0;
        DwmSetWindowAttribute(source.Handle, immersiveDarkMode, ref dark, sizeof(int));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || SystemParameters.HighContrast)
            return;
        int material = mica;
        if (DwmSetWindowAttribute(source.Handle, systemBackdrop, ref material, sizeof(int)) == 0)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            SetCurrentValue(BackgroundProperty, Brushes.Transparent);
            ShellBackdrop.Background = Brushes.Transparent;
        }
    }

    private IntPtr WindowMessage(IntPtr window, int message, IntPtr parameter, IntPtr data, ref bool handled)
    {
        if (message == 0x0312 && registeredShortcuts.TryGetValue(parameter.ToInt32(), out var shortcut))
        {
            handled = true;
            Dispatcher.BeginInvoke(() => RunShortcut(shortcut));
        }
        if (message == 0x0219 && parameter.ToInt64() is 0x0007 or 0x8000 or 0x8004)
            Dispatcher.BeginInvoke(RefreshQuickAccess, DispatcherPriority.Background);
        const int colorizationChanged = 0x0320;
        if (message == colorizationChanged)
            Dispatcher.BeginInvoke(() => Appearance.ApplyAccent(Application.Current.Resources), DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    internal bool IsOnline => connectionState == "connected";

    internal string ConnectionSummary => connectionState switch
    {
        "checking" => "Checking USB connection…",
        "connected" => "USB connected",
        "disconnected" => "USB disconnected",
        "multiple" => "Multiple USB connections",
        "unsupported" => "Unsupported monitor connected",
        _ => "Monitor USB is unavailable"
    };

    internal string ConnectionHelp => connectionState switch
    {
        "checking" => "Looking for the monitor’s USB control connection.",
        "disconnected" => "Connect the USB upstream cable from the monitor to this PC. A display cable alone may carry video only.",
        "multiple" => "Connect one supported monitor over USB to make changes.",
        "unsupported" => "Connect the MSI PRO MAX 341QPXW14G over USB.",
        "busy" => "Close any other monitor control app and try again.",
        "connected" => "Ready to manage monitor settings from this PC.",
        _ => "The monitor did not respond. Check its USB upstream connection or close any other monitor control app."
    };

    private void ShowConnection(string state)
    {
        if (state == "connected" && !IsOnline)
            ResetLinkedProfile();
        connectionState = state;
        Connection.Text = ConnectionSummary;
        Connection.ToolTip = ConnectionHelp;
        Connection.Foreground = Brush(IsOnline ? "Text" : "Muted");
        ConnectionGlyph.Text = IsOnline ? "\uE73E" : "\uE88E";
        ConnectionGlyph.Foreground = Brush("Muted");
    }

    private void AddNavigationGroup(string name, string icon, bool expanded, params string[] pages)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var glyph = Glyph(icon);
        glyph.Width = 26;
        header.Children.Add(glyph);
        header.Children.Add(Text(name));
        var content = new StackPanel();
        var group = new Expander { Header = header, Content = content, IsExpanded = expanded,
            Margin = new Thickness(0, 2, 0, 2), MinHeight = 36, Padding = new Thickness(12, 0, 13, 0) };
        AutomationProperties.SetName(group, name);
        foreach (var child in pages)
            content.Children.Add(NavigationLink(child, group));
        Navigation.Children.Add(group);
    }

    private Button NavigationLink(string name, Expander? group = null)
    {
        var item = Settings.Pages.Single(item => item.Name == name);
        var icon = Glyph(char.ConvertFromUtf32(Convert.ToInt32(item.Icon, 16)));
        icon.Width = 27;
        var marker = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(2),
            Margin = new Thickness(group is null ? 0 : 26, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(marker);
        content.Children.Add(icon);
        content.Children.Add(Text(item.Name));
        var link = ActionButton(content, () => Navigate(item));
        link.Style = (Style)FindResource("NavigationItem");
        AutomationProperties.SetName(link, item.Name);
        navigation.Add(item.Name, (link, marker, group));
        return link;
    }

    private void Navigate(Page destination)
    {
        CloseMonitorPreview();
        page = destination;
        if (navigation[page.Name].Group is { } group)
            group.IsExpanded = true;
        if (Search.Text.Length > 0)
            Search.Clear();
        else
            Render();
        Viewport.ScrollToTop();
        FluentMotion.Enter(ContentPanel);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshConnection();

    private void MonitorPreview_Click(object sender, RoutedEventArgs e)
    {
        if (MonitorPage.Visibility == Visibility.Visible)
        {
            CloseMonitorPreview();
            return;
        }
        MonitorPage.Content ??= DevicePreview.Explore(CloseMonitorPreview);
        MonitorPage.Visibility = Visibility.Visible;
        Viewport.Visibility = Visibility.Hidden;
        UpdateNavigation();
    }

    private void CloseMonitorPreview()
    {
        if (MonitorPage.Visibility != Visibility.Visible)
            return;
        MonitorPage.Visibility = Visibility.Collapsed;
        Viewport.Visibility = Visibility.Visible;
        UpdateNavigation();
    }

    internal void RefreshConnection()
    {
        if (closed || exiting || refreshRequested || firmwareBusy)
            return;
        refreshRequested = true;
        RefreshButton.IsEnabled = false;
        RefreshButton.ToolTip = "Refreshing monitor settings…";
        Flush();
        Enqueue(new());
    }

    private void FinishRefresh()
    {
        if (!refreshRequested)
            return;
        refreshRequested = false;
        RefreshButton.IsEnabled = true;
        RefreshButton.ToolTip = IsOnline ? "Settings refreshed · F5 to refresh again" : ConnectionHelp;
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Search.Focus();
    }

    private void SearchFocus_Click(object sender, RoutedEventArgs e) => Search.Focus();

    public void ShowSettings()
    {
        quickAccess.Hide();
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    public void ExitApplication()
    {
        if (firmwareBusy)
        {
            Report("Wait for the current firmware operation to finish.", true);
            return;
        }
        exiting = true;
        Close();
    }

    internal void RefreshQuickAccess()
    {
        if (!closed && !exiting && !running && drafts.Count == 0)
            Enqueue(new());
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (PageBody is null)
            return;
        SearchClear.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (Search.Text.Length > 0)
            CloseMonitorPreview();
        Render();
        Viewport.ScrollToTop();
    }

    private void Stage(string key, int value)
    {
        if (syncing || closeWhenSaved || !IsOnline || PresentValue(key) == value)
            return;
        if (PictureModePending || firmwareBusy || resettingMonitor)
        {
            SyncEditors();
            return;
        }
        drafts[key] = value;
        SyncLayoutPreview();
        Report("Saving to monitor…");
        settle.Stop();
        settle.Start();
    }

    private void Flush()
    {
        settle.Stop();
        if (drafts.Count == 0)
            return;
        var changes = drafts.ToArray();
        drafts.Clear();
        foreach (var (key, value) in changes)
            Enqueue(new(new() { [key] = value }));
    }

    private async void Enqueue(MonitorRequest request)
    {
        if (firmwareBusy || resettingMonitor && !request.IsRefresh)
            return;
        if (request.Changes?.Count == 1 && requests.Count > 0 &&
            requests.Last().Changes is { Count: 1 } last && last.ContainsKey(request.Changes.Keys.First()))
            last[request.Changes.Keys.First()] = request.Changes.Values.First();
        else if (!request.IsRefresh || (writing?.IsRefresh != true && !requests.Any(queued => queued.IsRefresh)))
            requests.Enqueue(request);

        if (running)
            return;
        running = true;
        while (requests.TryDequeue(out var next))
        {
            writing = next;
            bool applied = false;
            resettingMonitor = next.MonitorAction == "FactoryReset";
            Report(next.IsRefresh ? LinkedProfileSignalStatus :
                next.CaptureMode ? "Reading the active mode…" :
                next.HdrCurve is not null ? "Sending HDR curve…" :
                next.PictureMode is not null ? "Switching picture mode…" : "Saving to monitor…");
            if (next.PictureMode is not null)
                SyncEditors();
            try
            {
                var previous = snapshot;
                var previousFirmware = firmware;
                var needsReconnect = !IsOnline;
                snapshot = await monitorClient.SendAsync(next);
                applied = true;
                if (snapshot.Hdr is null && previous?.Curve is not null &&
                    snapshot.Values.GetValueOrDefault("DisplayHDR") == previous.Values.GetValueOrDefault("DisplayHDR") &&
                    snapshot.Values.GetValueOrDefault("HDRMode") == previous.Values.GetValueOrDefault("HDRMode"))
                    snapshot = snapshot with { Curve = previous.Curve };
                snapshot = snapshot with { Hdr = snapshot.Hdr ?? previous?.Hdr };
                writing = null;
                firmware = snapshot.Firmware ?? firmware;
                FirmwareInSidebar.Text = string.IsNullOrEmpty(firmware) ? "—" : firmware;
                ShowConnection("connected");
                var layoutChanged = needsReconnect || previous is null ||
                    !previous.Availability.OrderBy(pair => pair.Key).SequenceEqual(snapshot.Availability.OrderBy(pair => pair.Key)) ||
                    previous.Hdr != snapshot.Hdr || Settings.AvailabilityInputs.Any(key =>
                        previous.Values.GetValueOrDefault(key) != snapshot.Values.GetValueOrDefault(key)) ||
                    previous.Curve?.Kind != snapshot.Curve?.Kind ||
                    snapshot.Curve is not null && previous.Values.GetValueOrDefault("HDRMode") != snapshot.Values.GetValueOrDefault("HDRMode") ||
                    previous.Values.Any(pair => (pair.Value is null) != (snapshot.Values.GetValueOrDefault(pair.Key) is null));
                var pageChanged = page.Name == "Firmware" && previousFirmware != firmware ||
                    (page.Name == Settings.InputsPage || MatchesKvm(Search.Text.Trim())) &&
                    ((previous?.Routes is null) != (snapshot.Routes is null));
                if ((layoutChanged && page.Name != "Windows settings") || pageChanged)
                    Render();
                else
                    SyncEditors();
                quickAccess.Refresh(layoutChanged);
                if (next.CaptureMode && snapshot.Profile is { } captured)
                    SaveProfile(captured);
                else if (next.MonitorAction == "FactoryReset")
                {
                    Report("Reset requested. Checking the monitor…");
                    await Task.Delay(1200);
                    if (!requests.Any(request => request.IsRefresh))
                        requests.Enqueue(new());
                }
                else
                    Report(next.IsRefresh ? LinkedProfileSignalStatus : next.HdrCurve is not null ? "HDR curve sent to monitor" :
                        next.MonitorAction == "PanelProtect" ? "Panel Protect requested" :
                        next.MonitorAction is not null ? "Monitor action sent" : "Saved to monitor");
            }
            catch (Exception error) when (error is MonitorConnectionException || next.IsRefresh)
            {
                writing = null;
                var state = (error as MonitorConnectionException)?.State ?? "unresponsive";
                if (connectionState != state)
                {
                    ShowConnection(state);
                    drafts.Clear();
                    requests.Clear();
                    settle.Stop();
                    Render();
                    quickAccess.Refresh(true);
                    FinishRefresh();
                }
                Report("");
            }
            catch (Exception error)
            {
                writing = null;
                if (snapshot is not null)
                    SyncEditors();
                quickAccess.Refresh(false);
                Report(error.Message, true);
                closeWhenSaved = false;
                exiting = false;
            }
            finally
            {
                CompleteLinkedProfile(next, applied);
                resettingMonitor = false;
                syncKvmEditor?.Invoke();
                if (next.IsRefresh)
                    FinishRefresh();
            }
        }
        running = false;
        if (closeWhenSaved)
            Close();
    }

    private void SyncEditors()
    {
        SyncQuickEditors(updateEditors);
        SyncLayoutPreview();
    }

    internal void SyncQuickEditors(Dictionary<string, Action<int?>> editors)
    {
        syncing = true;
        try
        {
            foreach (var (key, update) in editors)
                update(PresentValue(key));
        }
        finally
        {
            syncing = false;
        }
    }

    private int? PresentValue(string key)
    {
        if (drafts.TryGetValue(key, out var draft))
            return draft;
        foreach (var request in requests.Reverse())
        {
            if (request.Changes?.TryGetValue(key, out var queued) == true)
                return queued;
            if (request.PictureMode?.TryGetValue(key, out var mode) == true)
                return mode;
        }
        if (writing?.Changes?.TryGetValue(key, out var sending) == true)
            return sending;
        if (writing?.PictureMode?.TryGetValue(key, out var selecting) == true)
            return selecting;
        return snapshot?.Values.GetValueOrDefault(key);
    }

    private void Report(string message, bool error = false)
    {
        Status.Text = message;
        Status.ToolTip = message;
        Status.Foreground = Brush(error ? "Error" : "Muted");
        StatusArea.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        quickAccess.Report(message, error);
    }

    private void UpdateNavigation()
    {
        foreach (var (name, (button, marker, _)) in navigation)
        {
            var active = name == page.Name && Search.Text.Trim().Length == 0 && MonitorPage.Visibility != Visibility.Visible;
            button.Tag = active ? "Selected" : null;
            button.Background = active ? Brush("NavigationSelection") : Brushes.Transparent;
            marker.Background = active ? Brush("Accent") : Brushes.Transparent;
        }
    }

    private void Render()
    {
        PageHeader.Children.Clear();
        ClearPageBody();
        var term = Search.Text.Trim();
        UpdateNavigation();
        var heading = Text(term.Length == 0 ? page.Name : "Search results", 30, weight: FontWeights.SemiBold);
        heading.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        PageHeader.Children.Add(heading);
        if (term.Length == 0 && page.Hint.Length > 0)
        {
            var hint = Text(page.Hint, 14, "Muted");
            hint.Margin = new Thickness(0, 3, 0, 7);
            PageHeader.Children.Add(hint);
        }
        if (term.Length == 0 && page.Name == "Firmware")
        {
            RenderFirmware();
            return;
        }
        if (term.Length > 0)
        {
            if (!IsOnline)
                ConnectionCard();
            SearchResults(term);
            return;
        }

        var tabNames = page.Sections.Select(section => section.Tab).OfType<string>().Distinct().ToArray();
        if (tabNames.Length == 0)
        {
            RenderPage(null);
            return;
        }

        var tabs = new TabControl { Style = (Style)FindResource("SettingsTabs"), Margin = new Thickness(0, 8, 0, 8) };
        AutomationProperties.SetName(tabs, $"{page.Name} sections");
        foreach (var name in tabNames)
            tabs.Items.Add(new TabItem { Header = name });
        tabs.SelectedIndex = Math.Max(0, Array.IndexOf(tabNames, selectedTabs.GetValueOrDefault(page.Name)));
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.OriginalSource != tabs || tabs.SelectedItem is not TabItem { Header: string name })
                return;
            selectedTabs[page.Name] = name;
            ClearPageBody();
            RenderPage(name);
            Viewport.ScrollToTop();
            FluentMotion.Enter(PageBody, 4);
        };
        PageHeader.Children.Add(tabs);
        RenderPage(tabNames[tabs.SelectedIndex]);
    }

    private void ClearPageBody()
    {
        PageBody.Children.Clear();
        updateEditors.Clear();
        layoutPreview = null;
        renderedPipLayout = null;
        syncKvmEditor = null;
    }

    private void RenderPage(string? tab)
    {
        if (!IsOnline && page.Name != "Windows settings")
            ConnectionCard();
        if (page.Name == "Image")
            RenderPictureMode();
        if (page.Name == Settings.SavedSettingsPage)
        {
            if (IsOnline)
                Profiles();
            return;
        }
        if (page.Name == "PIP/PBP")
        {
            layoutPreview = new Border { Margin = new Thickness(16, 4, 16, 12) };
            Card("Screen layout").Children.Add(layoutPreview);
            SyncLayoutPreview();
        }
        if (page.Name == "General")
            RenderAppPreferences();
        foreach (var section in page.Sections.Where(section => section.Tab == tab))
        {
            RenderSection(section.Title, section.Keys.Where(key => snapshot?.Values.ContainsKey(key) ?? true));
            if (section.Title == "HDR")
                RenderHdrCurve();
        }
        if (page.Name == "PIP/PBP")
        {
            var actions = Card("Signal routing");
            AddMonitorAction(actions, "Swap picture sources", "Swap", "PIPDisplaySwap",
                "Requires PIP or PBP with two active video signals.");
            AddMonitorAction(actions, "Switch audio source", "Switch", "PIPAudioSwap",
                "Requires PIP or PBP with two active video signals.");
        }
        if (page.Name == "Shortcuts")
            RenderShortcuts();
        if (page.Name == "Windows settings")
            RenderWindowsSettings();
        if (page.Name == Settings.InputsPage && IsOnline)
            Kvm();
        if (page.Name == "General" && IsOnline)
            ReportedValues();
    }

    private void ConnectionCard()
    {
        var card = Card("Monitor connection");
        var row = Row(card, ConnectionSummary, subtitle: ConnectionHelp);
        if (!IsOnline)
        {
            var retry = ActionButton("Check connection", RefreshConnection);
            retry.HorizontalAlignment = HorizontalAlignment.Right;
            Put(row, retry, 1);
        }
        else if (PresentValue("InputSource") is int input)
        {
            var source = Text(Settings.Value("InputSource", input), 13, "Muted");
            source.HorizontalAlignment = HorizontalAlignment.Right;
            Put(row, source, 1);
        }
    }

    private void SearchResults(string term)
    {
        var pictureModeMatches = "Picture mode HDR SDR".Contains(term, StringComparison.OrdinalIgnoreCase) ||
            Settings.PictureModes.Values.Any(modes => modes.Any(mode => mode.Contains(term, StringComparison.OrdinalIgnoreCase)));
        if (pictureModeMatches)
            RenderPictureMode();
        bool kvmMatches = MatchesKvm(term);
        if (kvmMatches && IsOnline)
            Kvm();
        bool Matches(string? label) => label?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
        var matches = Settings.Pages.SelectMany(item => item.Sections).SelectMany(section =>
            term.Length >= 3 && (Matches(section.Title) || Matches(section.Tab)) ? section.Keys :
            section.Keys.Where(key => Matches(Settings.Label(key)) || Matches(key)))
            .Distinct().Where(key => snapshot?.Availability.GetValueOrDefault(key, 1) != 2).ToArray();
        RenderSection("Settings", matches);
        if (matches.Length == 0 && !pictureModeMatches && !kvmMatches)
            PageBody.Children.Add(Text("No settings match your search.", 14, "Muted"));
    }

    private static bool MatchesKvm(string term) =>
        term.Length > 0 && "KVM USB upstream assignments".Contains(term, StringComparison.OrdinalIgnoreCase);

    private bool PictureModePending => writing?.PictureMode is not null || requests.Any(request => request.PictureMode is not null);

    private void RenderPictureMode()
    {
        var card = Card("Picture mode");
        if (!IsOnline || snapshot?.Hdr is not bool hdr)
        {
            var status = Text(IsOnline ? "Waiting for the monitor to report the input signal." : "Unavailable", 13, "Muted");
            status.Margin = new Thickness(18, 0, 18, 8);
            card.Children.Add(status);
            return;
        }

        var field = hdr ? "HDRMode" : "CreatorMode";
        var current = PresentValue(field) ?? -1;
        var label = hdr ? "HDR picture mode" : "SDR picture mode";
        var row = Row(card, label, subtitle: hdr ? "Choose how the monitor renders the HDR signal." :
            "Choose a preset for the current SDR input.");
        var modes = Settings.PictureModes[field];
        var slots = hdr ? Enumerable.Range(0, modes.Length).ToArray() : Settings.CreatorSlots;
        var picker = Choose(label, slots.Select(slot => modes[slot]).ToArray(), Array.IndexOf(slots, current));
        picker.MinWidth = 172;
        picker.IsEnabled = picker.SelectedIndex >= 0 && !PictureModePending;
        picker.SelectionChanged += (_, _) =>
        {
            int selected = picker.SelectedIndex < 0 ? -1 : slots[picker.SelectedIndex];
            if (syncing || selected < 0 || PictureModePending || PresentValue(field) == selected)
                return;
            if (firmwareBusy)
            {
                SyncEditors();
                return;
            }
            Flush();
            Enqueue(new(PictureMode: new() { [field] = selected }));
            SyncEditors();
        };
        updateEditors[field] = value =>
        {
            picker.SelectedIndex = Array.IndexOf(slots, value ?? -1);
            picker.IsEnabled = picker.SelectedIndex >= 0 && !PictureModePending;
        };
        Put(row, picker, 1);
    }

    private readonly record struct PipLayout(string Primary, string? Secondary, double? Split, int InsetPosition,
        int InsetSize, Point? CustomInset);

    private void SyncLayoutPreview()
    {
        if (layoutPreview is null)
            return;

        var primary = PresentValue("InputSource") is int input ? Settings.Value("InputSource", input) : "Primary input";
        var split = PresentValue("PBPOnOff") == 1;
        var picture = !split && PresentValue("PIPOnOff") == 1;
        var key = split ? "PBPSubInput" : "PIPSubInput";
        var secondary = split || picture ?
            PresentValue(key) is int source ? Settings.Value(key, source) : "Secondary input" : null;
        double? fraction = split ? PresentValue("PBPLayOut") == 1 ? 0.75 : 0.5 : null;
        int position = picture ? PresentValue("PIPShowOn") ?? 0 : 0;
        int size = picture ? PresentValue("PIPSubSize") ?? 1 : 0;
        var layout = new PipLayout(primary, secondary, fraction, position, size, position == 4 ? ReadPosition("PIP") : null);
        if (renderedPipLayout == layout)
            return;

        layoutPreview.Child = DevicePreview.CreateLayout(layout.Primary, layout.Secondary, layout.Split,
            layout.InsetPosition, layout.InsetSize, layout.CustomInset);
        renderedPipLayout = layout;
    }

    private void ReportedValues()
    {
        var details = new Expander { Header = "Reported values", Foreground = Brush("Muted"), Margin = new Thickness(0, 20, 0, 0) };
        details.Expanded += (_, _) =>
        {
            if (details.Content is not null)
                return;
            var body = new StackPanel();
            foreach (var key in snapshot!.Values.Keys.Where(key => !snapshot.Limits.ContainsKey(key)))
                AddSetting(body, key);
            details.Content = body;
        };
        PageBody.Children.Add(details);
    }

    private void RenderSection(string title, IEnumerable<string> keys)
    {
        var visible = keys.Where(key => snapshot?.Availability.GetValueOrDefault(key, 1) != 2).ToArray();
        if (visible.Length == 0)
            return;
        var card = Card(title, collapsible: title == "Timer", expandedByDefault: false);
        foreach (var key in visible)
            AddSetting(card, key);
        if (title == "Dual Gamut View")
            AddMonitorAction(card, "Swap gamuts", "Swap", "DualGamutViewGamutSwap",
                "Turn on Dual Gamut View and choose two different color gamuts.");
        if (title == "Picture in picture")
            AddCustomPosition(card, "PIP", "Custom inset position", 50, 100);
        if (title == "Picture by picture" && IsOnline && snapshot?.Availability.GetValueOrDefault("PBPLayOut") == 1 &&
            PresentValue("PBPOnOff") == 1 && PresentValue("PBPLayOut") == 2)
        {
            var row = Row(card, "Custom split", subtitle: "Start adjustment, move the divider on the monitor, then apply the split.");
            var controls = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var (caption, action) in new[] { ("Start", "PBPStart"), ("Left", "PBPLeft"),
                ("Right", "PBPRight"), ("Apply", "PBPCommit") })
            {
                var button = ActionButton(caption, () =>
                {
                    Flush();
                    Enqueue(new(MonitorAction: action));
                });
                button.Margin = new Thickness(6, 2, 0, 2);
                controls.Children.Add(button);
            }
            Put(row, controls, 1);
        }
        if (title == "Timer")
            AddCustomPosition(card, "Timer", "Custom timer position", 275, 77);
        if (title == "Refresh rate counter")
            AddCustomPosition(card, "RefreshRate", "Custom counter position", 278, 77);
        if (title == "Panel protection")
            AddMonitorAction(card, "Panel Protect", "Start…", "PanelProtect",
                "Runs the OLED maintenance cycle. The display is unavailable for several minutes.", confirm: true);
        if (title == "Navi Key")
        {
            var row = Row(card, "Defaults", subtitle: "Restore the monitor’s factory mappings for the four joystick directions.");
            var reset = ActionButton("Restore defaults", () => Enqueue(new(new()
                { ["NaviKeyUp"] = 2, ["NaviKeyDown"] = 1, ["NavKeyLeft"] = 9, ["NavKeyRight"] = 3 })));
            reset.HorizontalAlignment = HorizontalAlignment.Right;
            reset.IsEnabled = IsOnline && visible.Length == 4 && visible.All(key => snapshot?.Values.GetValueOrDefault(key) is not null);
            Put(row, reset, 1);
        }
    }

    private void AddMonitorAction(Panel panel, string label, string caption, string action, string details, bool confirm = false)
    {
        var row = Row(panel, label, subtitle: details);
        var button = ActionButton(caption, () =>
        {
            if (firmwareBusy || PictureModePending ||
                confirm && MessageBox.Show(this, "Start the OLED maintenance cycle now? Keep the monitor powered while it runs.",
                    label, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return;
            Flush();
            Enqueue(new(MonitorAction: action));
        });
        button.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetName(button, label);
        button.IsEnabled = IsOnline && (action == "PanelProtect" || snapshot?.Availability.GetValueOrDefault(action) == 1);
        Put(row, button, 1);
    }

    internal bool AddQuickSettings(Panel card, Dictionary<string, Action<int?>> editors)
    {
        if (!IsOnline || snapshot is null)
            return false;
        var keys = new[] { "Brightness", "Contrast", "AudioVolume" }.Where(key =>
            snapshot.Values.GetValueOrDefault(key) is not null &&
            snapshot.Availability.GetValueOrDefault(key, 1) != 2).ToArray();
        foreach (var key in keys)
            AddSetting(card, key, editors);
        return keys.Length > 0;
    }

    private void AddSetting(Panel card, string key, Dictionary<string, Action<int?>>? editors = null)
    {
        var compact = editors is not null;
        var label = compact && key == "AudioVolume" ? "Volume" : Settings.Label(key);
        var value = PresentValue(key);
        var range = snapshot?.Limits.GetValueOrDefault(key);
        var enabled = IsOnline && snapshot?.Availability.GetValueOrDefault(key, 1) == 1 && value is not null &&
            (!Settings.DependentControls.TryGetValue(key, out var parent) || snapshot.Values.GetValueOrDefault(parent) == 1);
        var help = compact ? null : Settings.Help.GetValueOrDefault(key);
        var reason = IsOnline && !enabled && snapshot is not null ? Settings.WhyUnavailable(key, snapshot) : null;
        var info = reason is null ? help : help is null ? reason : $"{reason}\n\n{help}";
        var layoutReason = !compact && key is "PIPOnOff" or "PBPOnOff" ? reason : null;
        var row = Row(card, label, compact, compact ? null : layoutReason is null ? info : help,
            subtitle: layoutReason, infoName: reason is null || layoutReason is not null ? null : $"Why {label} is unavailable");
        editors ??= updateEditors;
        if (range is null || value is null)
        {
            var reported = Text(value is int number ? Settings.Value(key, number) : "Unavailable", 13, "Muted");
            reported.HorizontalAlignment = HorizontalAlignment.Right;
            Put(row, reported, 1);
            editors[key] = next => reported.Text = next is int number ? Settings.Value(key, number) : "Unavailable";
            return;
        }
        var (min, max) = (range[0], range[1]);
        if ((max - min >= 10 && !Settings.IsNaviKey(key)) || key == "Sharpness")
        {
            var track = new Grid();
            track.ColumnDefinitions.Add(new ColumnDefinition());
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 0 : 59) });
            var slider = new Slider { Minimum = min, Maximum = max, Value = value.Value, SmallChange = 1, LargeChange = 5 };
            slider.IsEnabled = enabled;
            AutomationProperties.SetName(slider, label);
            AutomationProperties.SetAutomationId(slider, key);
            var number = Text(Settings.Value(key, value.Value, range), 14, "Accent", FontWeights.SemiBold);
            if (compact)
            {
                slider.ToolTip = reason ?? number.Text;
                ToolTipService.SetShowOnDisabled(slider, true);
            }
            number.HorizontalAlignment = HorizontalAlignment.Right;
            slider.ValueChanged += (_, e) =>
            {
                var chosen = (int)Math.Round(e.NewValue);
                number.Text = Settings.Value(key, chosen, range);
                if (compact)
                    slider.ToolTip = reason ?? number.Text;
                if (!slider.IsMouseCaptureWithin)
                    Stage(key, chosen);
            };
            slider.LostMouseCapture += (_, _) => Stage(key, (int)slider.Value);
            editors[key] = next =>
            {
                if (!slider.IsMouseCaptureWithin && next is int verified)
                    slider.Value = verified;
            };
            Put(track, slider, 0);
            if (!compact)
                Put(track, number, 1);
            Put(row, track, 1);
        }
        else
        {
            if (range is [0, 1] && Settings.IsToggle(key))
            {
                var toggle = new FluentSwitch { Style = (Style)FindResource("ToggleSwitch"), IsChecked = value.Value == 1,
                    IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(toggle, label);
                toggle.Checked += (_, _) => Stage(key, 1);
                toggle.Unchecked += (_, _) => Stage(key, 0);
                editors[key] = next => toggle.IsChecked = next == 1;
                Put(row, toggle, 1);
                return;
            }
            var options = Enumerable.Range(min, max - min + 1).Select(option => Settings.Value(key, option, range)).ToArray();
            var choice = Choose(label, options, value.Value - min);
            choice.IsEnabled = enabled;
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex >= 0)
                    Stage(key, min + choice.SelectedIndex);
            };
            editors[key] = next => choice.SelectedIndex = next is int verified ? verified - min : -1;
            Put(row, choice, 1);
        }
    }

    private void Kvm()
    {
        var card = Card("USB upstream assignments");
        if (snapshot!.Routes is null || snapshot.Availability.GetValueOrDefault("KVMTypeB", 1) != 1)
        {
            var hint = Text("USB routing is unavailable. Check that the active upstream port is connected and the monitor has a valid routing table.", 13, "Muted");
            hint.Margin = new Thickness(18, 0, 18, 14);
            card.Children.Add(hint);
            return;
        }
        var ports = Settings.Ports.Keys.ToArray();
        var selector = Row(card, "USB upstream port");
        var choose = Choose("USB upstream port", [.. Settings.Ports.Values], Array.IndexOf(ports, kvmPort));
        Put(selector, choose, 1);

        var inputs = new StackPanel { Margin = new Thickness(16, 10, 16, 12) };
        inputs.Children.Add(Text("Video inputs", weight: FontWeights.SemiBold));
        var help = Text("Select every input that should use this port. Selecting an input here moves it from its previous port.", 12, "Muted");
        help.TextWrapping = TextWrapping.Wrap;
        help.Margin = new Thickness(0, 4, 0, 8);
        inputs.Children.Add(help);
        var choices = new WrapPanel();
        inputs.Children.Add(choices);
        card.Children.Add(inputs);

        var checks = new Dictionary<string, CheckBox>();
        bool updatingChecks = false;
        foreach (var (source, label) in Settings.Inputs)
        {
            var check = new CheckBox { Content = label, MinHeight = 32, Margin = new Thickness(0, 0, 22, 0) };
            void ChangeAssignment(object sender, RoutedEventArgs args)
            {
                if (updatingChecks)
                    return;
                if (check.IsChecked == true)
                    kvmDrafts[source] = kvmPort;
                else if (kvmDrafts.GetValueOrDefault(source) == kvmPort)
                    kvmDrafts.Remove(source);
                syncKvmEditor?.Invoke();
            }
            check.Checked += ChangeAssignment;
            check.Unchecked += ChangeAssignment;
            checks.Add(source, check);
            choices.Children.Add(check);
        }

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(16, 0, 16, 14) };
        var apply = ActionButton("Apply assignments", () =>
        {
            if (MessageBox.Show(this, "Changing the active assignment may switch the monitor’s USB devices to another computer.",
                "Apply KVM assignments?", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                return;
            Flush();
            Enqueue(new(Routes: new(kvmDrafts)));
            syncKvmEditor?.Invoke();
        });
        var discard = ActionButton("Discard", () =>
        {
            kvmDrafts.Clear();
            syncKvmEditor?.Invoke();
        });
        discard.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(apply, Dock.Right);
        DockPanel.SetDock(discard, Dock.Right);
        footer.Children.Add(apply);
        footer.Children.Add(discard);
        card.Children.Add(footer);

        syncKvmEditor = () =>
        {
            if (snapshot?.Routes is not { } routes)
                return;
            foreach (var (source, port) in kvmDrafts.ToArray())
                if (routes.GetValueOrDefault(source) == port)
                    kvmDrafts.Remove(source);
            bool pending = writing?.Routes is not null || requests.Any(request => request.Routes is not null);
            updatingChecks = true;
            foreach (var (source, check) in checks)
            {
                check.IsChecked = (kvmDrafts.GetValueOrDefault(source) ?? routes.GetValueOrDefault(source)) == kvmPort;
                check.IsEnabled = !pending;
            }
            updatingChecks = false;
            apply.IsEnabled = discard.IsEnabled = !pending && kvmDrafts.Count > 0;
        };
        choose.SelectionChanged += (_, _) =>
        {
            if (choose.SelectedIndex >= 0)
                kvmPort = ports[choose.SelectedIndex];
            syncKvmEditor?.Invoke();
        };
        syncKvmEditor();
    }

    private void Profiles()
    {
        var backup = Card("Backup and restore");
        AddWindowsButton(backup, "Restore settings from a file", "Open backup…", LoadProfile);
        var modeBackup = Row(backup, "Back up the current picture mode",
            subtitle: "Save the active SDR or HDR mode and its picture settings as a file.");
        var backupButton = ActionButton("Save backup…", () =>
        {
            Flush();
            Enqueue(new(CaptureMode: true));
        });
        backupButton.HorizontalAlignment = HorizontalAlignment.Right;
        Put(modeBackup, backupButton, 1);
        if (profilePreview is { } values)
        {
            var preview = Card("Review backup changes");
            if (modePreview is { } mode)
            {
                var selector = mode.GetProperty("mode").EnumerateObject().Single();
                var description = Text($"{Settings.Value(selector.Name, selector.Value.GetInt32())} · {values.Count} settings", 13, "Muted");
                description.Margin = new Thickness(18, 0, 18, 9);
                preview.Children.Add(description);
            }
            foreach (var (key, value) in values.Where(pair => snapshot!.Values.GetValueOrDefault(pair.Key) != pair.Value))
            {
                var row = Row(preview, Settings.Label(key));
                var previous = snapshot!.Values.GetValueOrDefault(key);
                var range = snapshot.Limits.GetValueOrDefault(key);
                var from = previous is int number ? Settings.Value(key, number, range) : "Unavailable";
                var result = Text($"{from}  →  {Settings.Value(key, value, range)}", 14, "Accent");
                result.HorizontalAlignment = HorizontalAlignment.Right;
                Put(row, result, 1);
            }
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 8, 18, 8) };
            actions.Children.Add(ActionButton("Restore settings", () =>
            {
                var selectedMode = modePreview;
                profilePreview = null;
                modePreview = null;
                Flush();
                Enqueue(selectedMode is null ? new(values) : new(SavedMode: selectedMode));
                Render();
            }));
            var cancel = ActionButton("Cancel", () =>
            {
                profilePreview = null;
                modePreview = null;
                Render();
            });
            cancel.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(cancel);
            preview.Children.Add(actions);
        }
        var selectedSettings = Card("Back up selected settings", collapsible: true, expandedByDefault: false);
        var selection = Row(selectedSettings, "Choose settings below", subtitle: "Back up only the settings you select.");
        var saveSelection = ActionButton("Save selection…", SaveProfile);
        saveSelection.HorizontalAlignment = HorizontalAlignment.Right;
        Put(selection, saveSelection, 1);
        foreach (var section in Settings.Pages.SelectMany(item => item.Sections))
        {
            var keys = section.Keys.Where(key => snapshot!.Values.GetValueOrDefault(key) is not null &&
                snapshot.Availability.GetValueOrDefault(key, 1) == 1 && snapshot.Limits.ContainsKey(key)).ToArray();
            if (keys.Length == 0)
                continue;
            var card = Card(section.Title, collapsible: true, expandedByDefault: false, host: selectedSettings);
            foreach (var key in keys)
            {
                var entry = new CheckBox { Content = Settings.Label(key), IsChecked = profileKeys.Contains(key),
                    Margin = new Thickness(18, 3, 18, 6) };
                entry.Checked += (_, _) => profileKeys.Add(key);
                entry.Unchecked += (_, _) => profileKeys.Remove(key);
                card.Children.Add(entry);
            }
        }
        RenderLinkedProfiles();
    }

    private void SaveProfile()
    {
        if (running || drafts.Count > 0)
        {
            Report("Wait for the monitor to confirm changes before saving a profile.");
            return;
        }
        var values = profileKeys.Where(key => snapshot!.Values.GetValueOrDefault(key) is int value &&
                snapshot.Availability.GetValueOrDefault(key, 1) == 1 &&
                snapshot.Limits.TryGetValue(key, out var range) && value >= range[0] && value <= range[1])
            .ToDictionary(key => key, key => snapshot!.Values[key]!.Value);
        if (values.Count == 0)
        {
            Report("Select at least one setting to save.");
            return;
        }
        SaveProfile(JsonSerializer.SerializeToElement(values));
    }

    private void SaveProfile(JsonElement profile)
    {
        var dialog = new SaveFileDialog { Filter = "Settings profile (*.json)|*.json", AddExtension = true };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
            Report("Profile saved");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Report(error.Message, true);
        }
    }

    private void LoadProfile()
    {
        var dialog = new OpenFileDialog { Filter = "Settings profile (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var profile = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(dialog.FileName));
            (profilePreview, modePreview) = ParseProfile(profile);
            Render();
            Viewport.ScrollToTop();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            Report(error.Message, true);
        }
    }

    private (Dictionary<string, int> Settings, JsonElement? Mode) ParseProfile(JsonElement profile)
    {
        if (profile.ValueKind == JsonValueKind.Object &&
            profile.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String)
        {
            if (format.GetString() != "monitor-mode-v1" || !profile.TryGetProperty("mode", out var mode) ||
                mode.ValueKind != JsonValueKind.Object || mode.EnumerateObject().Count() != 1)
                throw new JsonException("The file does not specify one supported monitor mode.");
            var selector = mode.EnumerateObject().Single();
            if (!Settings.PictureModes.TryGetValue(selector.Name, out var slots) ||
                selector.Value.ValueKind != JsonValueKind.Number || !selector.Value.TryGetInt32(out int index) ||
                index < 0 || index >= slots.Length)
                throw new JsonException("The saved monitor mode is invalid.");
            if (!profile.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object ||
                settings.Deserialize<Dictionary<string, int>>() is not { Count: > 0 } saved)
                throw new JsonException("The file has no saved mode settings.");
            return (saved, profile);
        }
        var values = profile.Deserialize<Dictionary<string, int>>();
        if (values is null || values.Count == 0 || values.Any(pair =>
            snapshot is null || !snapshot.Limits.TryGetValue(pair.Key, out var limits) || pair.Value < limits[0] || pair.Value > limits[1]))
            throw new JsonException("The profile contains an unsupported setting or value.");
        return (values, null);
    }

    private StackPanel Card(string title, bool collapsible = false, bool expandedByDefault = true, Panel? host = null)
    {
        var stack = new StackPanel { Margin = new Thickness(0, collapsible ? 0 : 8, 0, collapsible ? 0 : 5) };
        var heading = Text(title, 14, weight: FontWeights.SemiBold);
        heading.Margin = new Thickness(18, 5, 18, 10);
        UIElement body = stack;
        if (collapsible)
        {
            var section = (page.Name, host is null ? title : "Backup selection: " + title);
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(Glyph(Settings.SectionIcon(title), 15));
            heading.Margin = new Thickness(10, 0, 0, 0);
            header.Children.Add(heading);
            var expander = new Expander { Header = header, Content = stack, IsExpanded = expandedSections.GetValueOrDefault(section, expandedByDefault),
                Foreground = Brush("Muted") };
            AutomationProperties.SetName(expander, title);
            expander.Collapsed += (_, args) => { if (args.Source == expander) expandedSections[section] = false; };
            expander.Expanded += (_, args) =>
            {
                if (args.Source != expander)
                    return;
                expandedSections[section] = true;
                FluentMotion.Enter(stack, 4);
            };
            body = expander;
        }
        else
            stack.Children.Add(heading);
        var shell = new Border
        {
            Background = Brush("CardFill"), BorderBrush = Brush("CardStroke"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Child = body, Margin = host is null ? new Thickness(0, 9, 0, 0) : new Thickness(16, 0, 16, 7)
        };
        (host ?? PageBody).Children.Add(shell);
        return stack;
    }

    private Grid Row(Panel card, string label, bool compact = false, string? description = null, string? subtitle = null,
        string? infoName = null)
    {
        var row = new Grid { MinHeight = compact ? 36 : 52, Margin = new Thickness(compact ? 10 : 16, 0, compact ? 10 : 16, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 27 : 1.1, compact ? GridUnitType.Pixel : GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (compact)
        {
            var inline = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Glyph(label switch
            {
                "Brightness" => "\uE706", "Contrast" => "\uE7F8", _ => "\uE767"
            }, 14);
            icon.Margin = new Thickness(0, 0, 7, 0);
            inline.Children.Add(icon);
            name.Children.Add(inline);
        }
        else if (description is null)
            name.Children.Add(Text(label));
        else
        {
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(Text(label));
            var flyout = new Popup
            {
                Placement = PlacementMode.Bottom,
                VerticalOffset = 5,
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None,
                Child = new Border
                {
                    Background = Brush("Surface"), BorderBrush = Brush("Border"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 9, 12, 9), MaxWidth = 300,
                    Child = Text(description, 13)
                }
            };
            var help = ActionButton(Glyph("\uE946", 12), () => flyout.IsOpen = !flyout.IsOpen);
            help.Padding = new Thickness(0);
            help.Margin = new Thickness(7, 0, 0, 0);
            help.Width = 20;
            help.MinHeight = 24;
            help.Background = Brushes.Transparent;
            help.BorderBrush = Brushes.Transparent;
            flyout.PlacementTarget = help;
            help.Unloaded += (_, _) => flyout.IsOpen = false;
            help.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && flyout.IsOpen)
                {
                    flyout.IsOpen = false;
                    e.Handled = true;
                }
            };
            AutomationProperties.SetName(help, infoName ?? $"About {label}");
            AutomationProperties.SetHelpText(help, description);
            title.Children.Add(help);
            title.Children.Add(flyout);
            name.Children.Add(title);
        }
        if (subtitle is not null)
        {
            var summary = Text(subtitle, 12, "Muted");
            summary.Margin = new Thickness(0, 4, 0, 0);
            name.Children.Add(summary);
            name.Margin = new Thickness(0, 10, 14, 10);
        }
        else
            name.Margin = new Thickness(0, 0, 14, 0);
        Put(row, name, 0);
        card.Children.Add(new Border { BorderBrush = Brush("Border"),
            BorderThickness = new Thickness(0, compact && card.Children.Count == 0 ? 0 : 1, 0, 0), Child = row });
        return row;
    }

    private static void Put(Grid grid, UIElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private ComboBox Choose(string label, string[] options, int selected)
    {
        var choice = new ComboBox { MinWidth = 136, ItemsSource = options, SelectedIndex = selected,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(choice, label);
        return choice;
    }

    private Button ActionButton(object content, Action click)
    {
        var button = new Button { Content = content, VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => click();
        return button;
    }

    private Brush Brush(string key) => (Brush)FindResource(key);

    internal TextBlock Glyph(string value, double size = 15)
    {
        var glyph = Text(value, size, "Muted");
        glyph.FontFamily = new FontFamily("Segoe MDL2 Assets");
        return glyph;
    }

    private TextBlock Text(string content, double size = 14, string color = "Text", FontWeight? weight = null) => new()
    {
        Text = content, FontSize = size, Foreground = Brush(color), FontWeight = weight ?? FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center
    };
}
