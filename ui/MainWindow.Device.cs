using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MonitorControl;

public partial class MainWindow
{
    private readonly DispatcherTimer serialRemask = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly DispatcherTimer serialToastTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private int serialSession;
    private bool readingSerial;

    private async void Serial_Click(object sender, RoutedEventArgs e)
    {
        if (readingSerial) return;
        var session = serialSession;
        bool Active() => !closed && IsActive && session == serialSession;
        readingSerial = true;
        serialRemask.Stop();
        try
        {
            var serial = SerialValue.Text;
            if (serial.Length == 0)
            {
                serial = await ReadDisplaySerialAsync();
            }
            if (!Active()) return;
            if (serial is null)
                NotifySerial("Serial number unavailable");
            else
            {
                bool copied = false;
                for (int attempt = 0; attempt < 3 && Active(); attempt++)
                {
                    try
                    {
                        Clipboard.SetText(serial);
                        copied = true;
                        break;
                    }
                    catch (ExternalException) { await Task.Delay(70); }
                }
                if (!Active()) return;
                SerialValue.Text = serial;
                SerialMask.Visibility = Visibility.Collapsed;
                SerialValue.Visibility = Visibility.Visible;
                if (SystemParameters.ClientAreaAnimation)
                    SerialValue.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.7, 1,
                        TimeSpan.FromMilliseconds(100)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
                NotifySerial(copied ? "Serial number copied" : "Clipboard busy. Click to copy again.");
            }
            serialRemask.Start();
        }
        finally
        {
            if (session == serialSession) readingSerial = false;
        }
    }

    private void NotifySerial(string message)
    {
        SerialNotice.Text = message;
        SerialToast.IsOpen = true;
        serialToastTimer.Stop();
        serialToastTimer.Start();
        if (UIElementAutomationPeer.CreatePeerForElement(SerialNotice) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void MaskSerial()
    {
        serialSession++;
        readingSerial = false;
        serialRemask.Stop();
        SerialValue.Text = "";
        SerialValue.Visibility = Visibility.Collapsed;
        SerialMask.Visibility = Visibility.Visible;
        HideSerialToast();
    }

    private void HideSerialToast()
    {
        serialToastTimer.Stop();
        SerialToast.IsOpen = false;
        SerialNotice.Text = "";
    }

    private static async Task<string?> ReadDisplaySerialAsync()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $monitor = @(Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorID |
                Where-Object { $_.Active -and $_.InstanceName -like 'DISPLAY\CND30FB\*' })
            if ($monitor.Count -eq 1) {
                -join ($monitor[0].SerialNumberID | Where-Object { $_ -ge 32 -and $_ -le 126 } |
                    ForEach-Object { [char]$_ })
            }
            """;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
            start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await error;
                var value = (await output).Trim();
                return process.ExitCode == 0 && value.Length is >= 1 and <= 32 &&
                    value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or ' ') ? value : null;
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                return null;
            }
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private void RenderAppPreferences()
    {
        var preferencesCard = Card("App preferences");
        var startup = Row(preferencesCard, "Launch on startup", subtitle: "Start in the tray when you sign in to Windows.");
        var toggle = new FluentSwitch { Style = (Style)FindResource("ToggleSwitch"), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(toggle, "Launch on startup");
        var windowsStartup = ActionButton("Startup apps", () => ExecuteWindows(() => DesktopSettings.Open("ms-settings:startupapps")));
        var startupActions = new StackPanel { Orientation = Orientation.Horizontal };
        windowsStartup.Margin = new Thickness(0, 0, 8, 0);
        windowsStartup.Visibility = Visibility.Collapsed;
        startupActions.Children.Add(windowsStartup);
        startupActions.Children.Add(toggle);
        void RefreshStartup()
        {
            bool blocked = DesktopSettings.SignInBlockedByWindows;
            toggle.IsChecked = DesktopSettings.LaunchAtSignIn && !blocked;
            windowsStartup.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        }
        try { RefreshStartup(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            toggle.IsEnabled = false;
            toggle.ToolTip = "Windows Startup preferences are unavailable.";
        }
        toggle.Click += (_, _) =>
        {
            try
            {
                DesktopSettings.LaunchAtSignIn = toggle.IsChecked == true;
                RefreshStartup();
                Report(windowsStartup.IsVisible ? "Enable Open Monitor Control in Windows Startup apps." :
                    toggle.IsChecked == true ? "Launch on startup enabled" : "Launch on startup disabled", windowsStartup.IsVisible);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                toggle.IsChecked = toggle.IsChecked != true;
                Report(error.Message, true);
            }
        };
        Put(startup, startupActions, 1);

        var maintenance = Card("Monitor maintenance");
        var resetRow = Row(maintenance, "Factory reset");
        var reset = ActionButton("Reset", () =>
        {
            if (!IsOnline || running || firmwareBusy || drafts.Count > 0)
            {
                Report("Wait for the monitor to finish the current change before resetting.", true);
                return;
            }
            if (MessageBox.Show(this, "Restore the connected MSI monitor to factory defaults? The display may reconnect.",
                "Reset to factory defaults", MessageBoxButton.OKCancel, MessageBoxImage.Warning,
                MessageBoxResult.Cancel) == MessageBoxResult.OK && IsOnline && !running && !firmwareBusy && drafts.Count == 0)
                Enqueue(new(MonitorAction: "FactoryReset"));
        });
        AutomationProperties.SetName(reset, "Reset monitor to factory defaults");
        reset.HorizontalAlignment = HorizontalAlignment.Right;
        reset.IsEnabled = IsOnline;
        Put(resetRow, reset, 1);
    }
}
