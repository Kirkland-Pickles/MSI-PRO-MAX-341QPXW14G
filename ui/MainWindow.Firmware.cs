using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MonitorControl;

public partial class MainWindow
{
    private sealed record FirmwareImage(
        int Revision,
        [property: JsonPropertyName("model_index")] int Model,
        [property: JsonPropertyName("matches_341qpxw14g")] bool Matches,
        [property: JsonPropertyName("version_bytes")] string Version,
        [property: JsonPropertyName("sha256")] string Hash);

    private bool firmwareBusy;
    private string? firmwareFile;
    private string? programmerDirectory;
    private FirmwareImage? firmwareImage;

    private void RenderFirmware()
    {
        var installed = Card("Installed version");
        var version = Text(string.IsNullOrEmpty(firmware) ? "Unavailable" : firmware, 28, weight: FontWeights.SemiBold);
        version.Margin = new Thickness(18, 0, 18, 12);
        installed.Children.Add(version);

        var update = Card("Manual firmware update");
        var image = Row(update, "Firmware image", subtitle: firmwareFile is null ?
            "Choose a firmware image supplied by MSI for the PRO MAX 341QPXW14G." : Path.GetFileName(firmwareFile));
        Put(image, ActionButton("Browse files…", () =>
        {
            var dialog = new OpenFileDialog { Title = "Choose monitor firmware", Filter = "Firmware image|*.bin|All files|*.*" };
            if (dialog.ShowDialog(this) == true)
            {
                firmwareFile = dialog.FileName;
                firmwareImage = null;
                Render();
            }
        }), 1);
        var programmer = Row(update, "Realtek scaler programmer", subtitle: programmerDirectory ??
            "Choose the CpIspTool folder containing the signed Realtek programmer.");
        Put(programmer, ActionButton("Browse folders…", () =>
        {
            var dialog = new OpenFolderDialog { Title = "Choose the CpIspTool folder" };
            if (dialog.ShowDialog(this) == true)
            {
                programmerDirectory = dialog.FolderName;
                Render();
            }
        }), 1);
        var check = Row(update, "Image compatibility", subtitle: firmwareImage is not { } inspected ?
            "Inspection reads the connected scaler revision and checks the image model and SHA-256." :
            $"Model {inspected.Model} · Scaler revision {inspected.Revision} · Version bytes {inspected.Version}" +
            (inspected.Matches ? "" : " · Different monitor model"));
        var inspect = ActionButton("Inspect image", () => RunFirmware(program: false));
        inspect.IsEnabled = IsOnline && firmwareFile is not null;
        Put(check, inspect, 1);
        if (firmwareImage?.Hash is { } digest)
        {
            var hash = Text($"SHA-256 {digest}", 12, "Muted");
            hash.Margin = new Thickness(16, 5, 16, 10);
            update.Children.Add(hash);
        }

        var start = Row(update, "Install firmware", subtitle:
            "Keep the monitor powered and keep its USB upstream cable connected until the programmer finishes.");
        var program = ActionButton("Install…", () => RunFirmware(program: true));
        program.IsEnabled = IsOnline && firmwareImage?.Matches == true && programmerDirectory is not null;
        Put(start, program, 1);
        update.IsEnabled = !firmwareBusy;
    }

    private async void RunFirmware(bool program)
    {
        if (!IsOnline || firmwareBusy || firmwareFile is null || closed || exiting)
            return;
        if (running || readingGKey || drafts.Count > 0)
        {
            Report("Wait for the current monitor operation to finish.", true);
            return;
        }
        var inspected = firmwareImage;
        if (program && (programmerDirectory is null || inspected?.Matches != true ||
            MessageBox.Show(this, "Install the selected firmware on the PRO MAX 341QPXW14G? Keep the monitor powered and connected until it finishes.",
                "Install monitor firmware", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK))
            return;
        if (running || readingGKey || drafts.Count > 0 || !IsOnline || closed || exiting || firmwareImage != inspected)
        {
            Report("The monitor connection changed. Check the connection before installing.", true);
            return;
        }
        if (!program)
            firmwareImage = null;
        firmwareBusy = true;
        RefreshButton.IsEnabled = false;
        Render();
        Report(program ? "Starting the firmware programmer…" : "Inspecting the firmware image…");
        string message;
        bool failed = false;
        try
        {
            var worker = await WorkerRuntime.GetAsync();
            var start = worker.StartInfo("firmware.py");
            start.ArgumentList.Add(firmwareFile);
            if (program)
            {
                start.ArgumentList.Add("--program");
                start.ArgumentList.Add(programmerDirectory!);
                start.ArgumentList.Add("--sha256");
                start.ArgumentList.Add(inspected!.Hash);
            }
            else
                start.ArgumentList.Add("--probe");
            using var process = Process.Start(start) ?? throw new IOException("Could not start the firmware worker.");
            var error = process.StandardError.ReadToEndAsync();
            if (program)
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                    if (line.EndsWith('%') && int.TryParse(line.AsSpan(0, line.Length - 1), out var percentage))
                        Report($"Installing firmware · {percentage}%");
                await process.WaitForExitAsync();
                if (process.ExitCode != 0)
                    throw new IOException((await error).Trim());
                message = "Programmer finished. Refresh to check the running firmware version after USB reconnects.";
            }
            else
            {
                var output = await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();
                if (process.ExitCode is not (0 or 2))
                    throw new IOException((await error).Trim());
                var image = JsonSerializer.Deserialize<FirmwareImage>(output, JsonSerializerOptions.Web);
                if (image is not { Hash.Length: 64 } || !image.Hash.All(char.IsAsciiHexDigit))
                    throw new IOException("The firmware worker did not return a valid image hash.");
                firmwareImage = image;
                failed = !firmwareImage.Matches;
                message = failed ? "The firmware image targets a different monitor." : "Image model matches the connected monitor.";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception or InvalidOperationException or JsonException)
        {
            failed = true;
            message = string.IsNullOrWhiteSpace(error.Message) ? "The firmware worker exited without returning a result." : error.Message;
        }
        finally
        {
            firmwareBusy = false;
            RefreshButton.IsEnabled = true;
            if (page.Name == "Firmware" && Search.Text.Trim().Length == 0)
                Render();
        }
        Report(message, failed);
    }
}
