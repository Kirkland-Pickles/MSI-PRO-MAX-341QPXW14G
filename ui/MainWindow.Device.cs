using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MonitorControl;

public partial class MainWindow
{
    private readonly DispatcherTimer serialRemask = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool readingSerial;

    private async void Serial_Click(object sender, RoutedEventArgs e)
    {
        if (readingSerial)
            return;
        readingSerial = true;
        try
        {
            var serial = await ReadDisplaySerialAsync();
            if (closed)
                return;
            if (serial is null)
            {
                if (IsActive)
                    ShowSerialFeedback("Unavailable", "Serial number unavailable");
                return;
            }

            var feedback = "Serial number copied";
            try
            {
                Clipboard.SetText(serial);
            }
            catch (ExternalException)
            {
                feedback = "Clipboard busy. Click to copy again.";
            }
            if (IsActive)
                ShowSerialFeedback(serial, feedback);
        }
        finally
        {
            readingSerial = false;
        }
    }

    private void ShowSerialFeedback(string value, string feedback)
    {
        serialRemask.Stop();
        SerialMask.Visibility = Visibility.Collapsed;
        SerialValue.Text = value;
        SerialValue.Visibility = Visibility.Visible;
        CopySerial.ToolTip = feedback;
        AutomationProperties.SetHelpText(CopySerial, feedback);
        serialRemask.Start();
    }

    private void MaskSerial()
    {
        serialRemask.Stop();
        SerialValue.Text = "";
        SerialValue.Visibility = Visibility.Collapsed;
        SerialMask.Visibility = Visibility.Visible;
        CopySerial.ToolTip = "Copy serial number";
        AutomationProperties.SetHelpText(CopySerial, "");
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
        try { toggle.IsChecked = DesktopSettings.LaunchAtSignIn; }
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
                Report(toggle.IsChecked == true ? "Launch on startup enabled" : "Launch on startup disabled");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                toggle.IsChecked = toggle.IsChecked != true;
                Report(error.Message, true);
            }
        };
        Put(startup, toggle, 1);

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
