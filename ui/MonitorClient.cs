using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonitorControl;

internal sealed record MonitorRequest(Dictionary<string, int>? Changes = null, Dictionary<string, string>? Routes = null,
    bool ReadProfiles = false, JsonElement? SavedMode = null, bool GKey = false,
    Dictionary<string, int>? PictureMode = null, HdrCurveUpdate? HdrCurve = null, string? MonitorAction = null,
    PresetCapture? CapturePreset = null, string? PresetLabel = null)
{
    public bool SwitchesMode => PictureMode is not null || SavedMode is not null;

    public bool IsRefresh => Changes is null && Routes is null && !ReadProfiles && SavedMode is null && !GKey &&
        PictureMode is null && HdrCurve is null && MonitorAction is null && CapturePreset is null;
}

internal sealed record HdrCurveUpdate(string Kind, int[] Points);
internal sealed record HdrCurve(string Kind, int[] Levels, int[] Limits, int[] Points);
internal sealed record PictureProfile(JsonElement Profile, string Source);
internal sealed record PresetCapture(Guid Id, string Name, bool Replacing);

internal sealed record MonitorSnapshot(Dictionary<string, int?> Values, Dictionary<string, int[]> Limits,
    Dictionary<string, string>? Routes, Dictionary<string, int> Availability, string? Firmware, string? Error,
    PictureProfile[]? Profiles, bool? Hdr, string? Connection, bool Pressed, HdrCurve? Curve, JsonElement? Preset);

internal sealed class MonitorConnectionException(string state, string message) : IOException(message)
{
    public string State { get; } = state;
}

internal sealed class MonitorClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };
    private readonly SemaphoreSlim channel = new(1);
    private Process? process;
    private bool disposed;

    public async Task<MonitorSnapshot> SendAsync(MonitorRequest request)
    {
        await channel.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (process?.HasExited == true)
                StopWorker();
            var worker = process ?? await StartWorkerAsync();
            var result = await ExchangeAsync(worker, request);
            if (result.Error is not null)
            {
                if (result.Connection is not null)
                    throw new MonitorConnectionException(result.Connection, result.Error);
                throw new IOException(result.Error);
            }
            if (!request.GKey && (result.Values is null || result.Limits is null || result.Availability is null))
                throw new IOException("The monitor worker returned an incomplete settings response.");
            return result;
        }
        finally
        {
            channel.Release();
        }
    }

    private async Task<Process> StartWorkerAsync()
    {
        var runtime = await WorkerRuntime.GetAsync();
        ObjectDisposedException.ThrowIf(disposed, this);
        var start = runtime.StartInfo("bridge.py");
        start.RedirectStandardInput = true;
        var worker = Process.Start(start) ?? throw new IOException("Could not start the monitor connection.");
        process = worker;
        worker.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is { } line)
                Trace.TraceWarning("Monitor worker: {0}", line);
        };
        worker.BeginErrorReadLine();
        return worker;
    }

    private async Task<MonitorSnapshot> ExchangeAsync(Process worker, MonitorRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        try
        {
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, Json).AsMemory(), timeout.Token);
            await worker.StandardInput.FlushAsync(timeout.Token);
            var line = await worker.StandardOutput.ReadLineAsync(timeout.Token)
                ?? throw new IOException("The monitor worker closed before responding.");
            return JsonSerializer.Deserialize<MonitorSnapshot>(line, Json)
                ?? throw new IOException("The monitor returned an empty response.");
        }
        catch (OperationCanceledException)
        {
            StopWorker();
            throw new MonitorConnectionException("unresponsive", "The monitor stopped responding.");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException)
        {
            StopWorker();
            throw;
        }
    }

    private void StopWorker()
    {
        if (process is not { } worker)
            return;
        process = null;
        using (worker)
        {
            try
            {
                if (!worker.HasExited)
                    worker.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception error)
            {
                Trace.TraceWarning("Could not stop monitor worker: {0}", error.Message);
            }
        }
    }

    public void Dispose()
    {
        disposed = true;
        StopWorker();
    }
}
