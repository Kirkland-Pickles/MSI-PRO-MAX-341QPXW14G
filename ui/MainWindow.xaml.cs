using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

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

    private readonly Dictionary<string, Expander> sidebarGroups = new();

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
        AddNavigationGroup("Connections", "\uE88E", false, Settings.InputsPage, "PIP/PBP");
        AddNavigationGroup("Controls & Windows", "\uE765", false, "Presence sensor", "Shortcuts", "Windows settings");
        AddNavigationGroup("Tools", "\uE90F", false, Settings.SavedSettingsPage, "Firmware");
        page = Settings.Pages.FirstOrDefault(item => item.Name == preferences.LastPage) ?? Settings.Pages[0];
        settle.Tick += (_, _) => Flush();
        reconnect.Tick += (_, _) =>
        {
            if (!IsOnline && (IsVisible || quickAccess.IsVisible || gKeyTimer.IsEnabled || appLinkTimer.IsEnabled))
                RefreshQuickAccess();
        };
        Loaded += (_, _) => StartMonitorSession();
        serialRemask.Tick += (_, _) => MaskSerial();
        serialToastTimer.Tick += (_, _) => HideSerialToast();
        Deactivated += (_, _) => MaskSerial();
        PreviewKeyDown += (_, e) =>
        {
            if (recordingShortcut)
                return;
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
            var groups = sidebarGroups.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key).ToArray();
            if (preferences.LastPage != page.Name || !groups.SequenceEqual(preferences.ExpandedGroups ?? []))
                SavePreferences(preferences with { LastPage = page.Name, ExpandedGroups = groups });
            MaskSerial();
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

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleMaximized_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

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
        if (SystemParameters.HighContrast)
        {
            int none = 1;
            DwmSetWindowAttribute(source.Handle, systemBackdrop, ref none, sizeof(int));
            ShellBackdrop.SetResourceReference(Panel.BackgroundProperty, "WindowBackdrop");
        }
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
        {
            MaskSerial();
            Dispatcher.BeginInvoke(RefreshQuickAccess, DispatcherPriority.Background);
        }
        const int colorizationChanged = 0x0320;
        if (message is 0x001A or 0x031A)
            Dispatcher.BeginInvoke(() =>
            {
                if (closed) return;
                if (Appearance.Changed)
                {
                    Appearance.Apply(Application.Current.Resources);
                    if (HwndSource.FromHwnd(window) is { } source)
                        ApplyWindowBackdrop(source);
                }
                quickAccess.UpdateIcon();
            }, DispatcherPriority.Background);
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
        if (state != "connected")
        {
            snapshot = null;
            firmware = null;
            firmwareImage = null;
            FirmwareInSidebar.Text = "—";
            kvmDrafts.Clear();
            gKeyWasPressed = false;
            MaskSerial();
            ResetLinkedProfile();
        }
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
        var group = new Expander { Header = header, Content = content, IsExpanded = preferences.ExpandedGroups?.Contains(name) ?? expanded,
            Margin = new Thickness(0, 2, 0, 2), MinHeight = 36, Padding = new Thickness(12, 0, 13, 0) };
        AutomationProperties.SetName(group, name);
        foreach (var child in pages)
            content.Children.Add(NavigationLink(child, group));
        sidebarGroups.Add(name, group);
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
            quickAccess.Refresh(false);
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
        if (closed || firmwareBusy || resettingMonitor && !request.IsRefresh)
            return;
        if (request is { PresetLabel: null, Changes.Count: 1 } && requests.Count > 0 &&
            requests.Last() is { PresetLabel: null, Changes: { Count: 1 } last } && last.ContainsKey(request.Changes.Keys.First()))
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
                next.ReadProfiles ? "Reading picture profiles…" :
                next.CapturePreset is not null ? "Reading current monitor settings…" :
                next.PresetLabel is { } label ? $"Applying {label}…" :
                next.HdrCurve is not null ? "Sending HDR curve…" :
                next.PictureMode is not null ? "Switching picture mode…" : "Saving to monitor…");
            if (next.SwitchesMode)
                SyncEditors();
            try
            {
                var received = await monitorClient.SendAsync(next);
                applied = true;
                UpdateSnapshot(received, next);
                if (next.CapturePreset is { } capture)
                    SaveCapturedPreset(capture, received.Preset ?? throw new InvalidOperationException("The monitor worker returned no preset."));
                else if (next.MonitorAction == "FactoryReset")
                {
                    Report("Reset requested. Checking the monitor…");
                    await Task.Delay(1200);
                    if (!requests.Any(request => request.IsRefresh))
                        requests.Enqueue(new());
                }
                else
                    Report(next.ReadProfiles ? "" : next.IsRefresh ? LinkedProfileSignalStatus : next.HdrCurve is not null ? "HDR curve sent to monitor" :
                        next.PresetLabel is { } preset ? $"Applied {preset}" :
                        next.MonitorAction == "PanelProtect" ? "Panel Protect requested" :
                        next.MonitorAction is not null ? "Monitor action sent" : "Saved to monitor");
            }
            catch (Exception error) when (!applied && (error is MonitorConnectionException || next.IsRefresh))
            {
                Disconnect(error);
                Report("");
            }
            catch (Exception error)
            {
                if (!applied && IsOnline && (next.SwitchesMode || next.Changes is not null || next.Routes is not null))
                {
                    await RecoverMonitorState();
                }
                else
                {
                    writing = null;
                    SyncEditors();
                    quickAccess.Refresh(false);
                }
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

    private async Task RecoverMonitorState()
    {
        var refresh = new MonitorRequest();
        try
        {
            var received = await monitorClient.SendAsync(refresh);
            UpdateSnapshot(received, refresh);
        }
        catch (Exception error)
        {
            Disconnect(error);
        }
    }

    private void Disconnect(Exception error)
    {
        writing = null;
        drafts.Clear();
        requests.Clear();
        settle.Stop();
        var state = (error as MonitorConnectionException)?.State ?? "unresponsive";
        if (connectionState != state)
        {
            ShowConnection(state);
            if (page.Name != "Windows settings" && Search.Text.Trim().Length == 0)
                Render();
            quickAccess.Refresh(true);
        }
        FinishRefresh();
    }

    private void UpdateSnapshot(MonitorSnapshot received, MonitorRequest next)
    {
        var previous = snapshot;
        var previousFirmware = firmware;
        snapshot = received;
        if (previous is not null && received.Hdr is null && !next.IsRefresh &&
            next.Changes?.ContainsKey("InputSource") != true && next.Changes?.ContainsKey("DisplayHDR") != true &&
            next.MonitorAction is not ("FactoryReset" or "PIPDisplaySwap"))
        {
            var sameMode = received.Values.GetValueOrDefault("DisplayHDR") == previous.Values.GetValueOrDefault("DisplayHDR") &&
                received.Values.GetValueOrDefault("HDRMode") == previous.Values.GetValueOrDefault("HDRMode");
            snapshot = received with { Hdr = previous.Hdr, Curve = sameMode ? previous.Curve : null };
        }
        writing = null;
        firmware = snapshot.Firmware ?? firmware;
        FirmwareInSidebar.Text = string.IsNullOrEmpty(firmware) ? "—" : firmware;
        ShowConnection("connected");
        var layoutChanged = previous is null ||
            previous.Availability.Count != snapshot.Availability.Count ||
            previous.Availability.Any(pair => snapshot.Availability.GetValueOrDefault(pair.Key, -1) != pair.Value) ||
            previous.Hdr != snapshot.Hdr || Settings.AvailabilityInputs.Any(key =>
                previous.Values.GetValueOrDefault(key) != snapshot.Values.GetValueOrDefault(key)) ||
            previous.Curve?.Kind != snapshot.Curve?.Kind ||
            snapshot.Curve is not null && previous.Values.GetValueOrDefault("HDRMode") != snapshot.Values.GetValueOrDefault("HDRMode") ||
            previous.Values.Any(pair => (pair.Value is null) != (snapshot.Values.GetValueOrDefault(pair.Key) is null));
        if (next.ReadProfiles)
            SetProfileExport(snapshot.Profiles ?? throw new InvalidOperationException("The monitor worker returned no profiles."));
        var pageChanged = page.Name == Settings.SavedSettingsPage && (next.ReadProfiles || importProfiles is not null) ||
            page.Name == "Firmware" && previousFirmware != firmware ||
            page.Name == Settings.InputsPage &&
            ((previous?.Routes is null) != (snapshot.Routes is null));
        if (Search.Text.Trim().Length == 0 && ((layoutChanged && page.Name != "Windows settings") || pageChanged))
            Render();
        else
            SyncEditors();
        quickAccess.Refresh(layoutChanged);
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
        int? queued = null;
        foreach (var request in requests)
            if ((request.Changes ?? request.PictureMode)?.TryGetValue(key, out var value) == true)
                queued = value;
        if (queued.HasValue)
            return queued;
        if ((writing?.Changes ?? writing?.PictureMode)?.TryGetValue(key, out var sending) == true)
            return sending;
        return snapshot?.Values.GetValueOrDefault(key);
    }

    private void Report(string message, bool error = false)
    {
        Status.Text = message;
        Status.ToolTip = message;
        Status.Foreground = Brush(error ? "Error" : "Muted");
        Connection.Text = !error && message.Length > 0 && IsOnline ? message : ConnectionSummary;
        Connection.ToolTip = Connection.Text == ConnectionSummary ? ConnectionHelp : message;
        StatusArea.Visibility = error && message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        quickAccess.Report(message, error);
    }

    private void UpdateNavigation()
    {
        foreach (var (name, (button, marker, _)) in navigation)
        {
            var active = name == page.Name && Search.Text.Trim().Length == 0;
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
        if (term.Length == 0 && !IsOnline && page.Name is not ("Windows settings" or Settings.SavedSettingsPage or "General" or "Shortcuts"))
        {
            ConnectionCard();
            return;
        }
        if (term.Length == 0 && page.Name == "Firmware")
        {
            RenderFirmware();
            return;
        }
        if (term.Length > 0)
        {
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

    private readonly Dictionary<string, FrameworkElement> searchAnchors = new(StringComparer.OrdinalIgnoreCase);

    private void ClearPageBody()
    {
        recordingShortcut = false;
        linkedActivityView = null;
        searchAnchors.Clear();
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
        foreach (var section in page.Sections.Where(section => IsOnline && section.Tab == tab))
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
        card.Children.Add(DevicePreview.ConnectionPhoto());
        var row = Row(card, ConnectionSummary, subtitle: ConnectionHelp);
        var retry = ActionButton("Check connection", RefreshConnection);
        retry.HorizontalAlignment = HorizontalAlignment.Right;
        Put(row, retry, 1);
    }

    private void SearchResults(string term)
    {
        var results = SearchIndex.Find(term);
        foreach (var hit in results)
        {
            var link = ActionButton(hit.Title == hit.Page ? hit.Title : $"{hit.Title}   ·   {hit.Page}", () =>
            {
                if (hit.Tab is not null)
                    selectedTabs[hit.Page] = hit.Tab;
                if (hit.Section is not null)
                    expandedSections[(hit.Page, hit.Section)] = true;
                if (hit.Title == "New preset" && IsOnline)
                    presetEditorOpen = true;
                Navigate(Settings.Pages.Single(item => item.Name == hit.Page));
                if (searchAnchors.TryGetValue(hit.Anchor, out var target))
                    Dispatcher.BeginInvoke(target.BringIntoView, DispatcherPriority.Loaded);
            });
            link.Style = (Style)FindResource("NavigationItem");
            link.HorizontalContentAlignment = HorizontalAlignment.Left;
            PageBody.Children.Add(link);
        }
        if (results.Length == 0)
            PageBody.Children.Add(Text("No settings match your search.", 14, "Muted"));
    }

    private bool PictureModePending => writing?.SwitchesMode == true || requests.Any(request => request.SwitchesMode);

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

        if (PresentValue("PBPOnOff") == 1 && PresentValue("PBPLayOut") == 2)
        {
            if (layoutPreview.Tag is not true)
                layoutPreview.Child = DevicePreview.Frame(new Border { Background = Brush("Surface"), Child = new TextBlock
                { Text = "Custom split", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } }, 3440d / 1440, true, 270);
            layoutPreview.Tag = true;
            renderedPipLayout = null;
            return;
        }
        layoutPreview.Tag = null;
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
            var reset = ActionButton("Restore defaults", () =>
            {
                if (firmwareBusy || resettingMonitor || PictureModePending)
                    return;
                foreach (var key in visible)
                    drafts.Remove(key);
                Flush();
                Enqueue(new(new() { ["NaviKeyUp"] = 2, ["NaviKeyDown"] = 1, ["NavKeyLeft"] = 9, ["NavKeyRight"] = 3 }));
                SyncEditors();
            });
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
            if (!compact) SizeSliderColumn(row);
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
            slider.LostMouseCapture += (_, _) => Stage(key, (int)Math.Round(slider.Value));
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
        {
            var header = new DockPanel { Margin = new Thickness(16, 5, 16, 10) };
            var icon = Glyph(Settings.SectionIcon(title), 15);
            icon.Width = 32;
            heading.Margin = new Thickness(0);
            header.Children.Add(icon);
            header.Children.Add(heading);
            stack.Children.Add(header);
        }
        var shell = new Border
        {
            Background = Brush("CardFill"), BorderBrush = Brush("CardStroke"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Child = body, Margin = host is null ? new Thickness(0, 9, 0, 0) : new Thickness(16, 0, 16, 7)
        };
        searchAnchors[title] = shell;
        (host ?? PageBody).Children.Add(shell);
        return stack;
    }

    private Grid Row(Panel card, string label, bool compact = false, string? description = null, string? subtitle = null,
        string? infoName = null)
    {
        var row = new Grid { MinHeight = compact ? 36 : 60, Margin = new Thickness(compact ? 10 : 16, 0, compact ? 10 : 16, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 27 : 1, compact ? GridUnitType.Pixel : GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = compact ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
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
        if (!compact)
            searchAnchors[label] = row;
        card.Children.Add(new Border { BorderBrush = Brush("Border"),
            BorderThickness = new Thickness(0, compact && card.Children.Count == 0 ? 0 : 1, 0, 0), Child = row });
        return row;
    }

    private static void SizeSliderColumn(Grid row)
    {
        var controls = row.ColumnDefinitions[1];
        controls.Width = new GridLength(1, GridUnitType.Star);
        controls.MaxWidth = 240;
    }

    private static void Put(Grid grid, UIElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static ComboBox Choose(string label, string[] options, int selected)
    {
        var choice = new ComboBox { MinWidth = 136, ItemsSource = options, SelectedIndex = selected,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(choice, label);
        return choice;
    }

    private static Button ActionButton(object content, Action? click = null)
    {
        var button = new Button { Content = content, VerticalAlignment = VerticalAlignment.Center };
        if (click is not null)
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
