using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace MonitorControl;

internal sealed record WorkerRuntime(string Directory, string Executable, bool UseLauncher)
{
    private const string ResourceName = "MonitorControl.Worker.zip";
    private static readonly Lock RuntimeLock = new();
    private static Task<WorkerRuntime>? runtime;

    public static Task<WorkerRuntime> GetAsync()
    {
        lock (RuntimeLock)
        {
            if (runtime is null or { IsFaulted: true } or { IsCanceled: true })
                runtime = Task.Run(Load);
            return runtime;
        }
    }

    public ProcessStartInfo StartInfo(string script)
    {
        var start = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = Directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (UseLauncher)
            start.ArgumentList.Add("-3");
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-X");
        start.ArgumentList.Add("utf8");
        start.ArgumentList.Add(Path.Combine(Directory, script));
        return start;
    }

    private static WorkerRuntime Load()
    {
        using var bundle = typeof(WorkerRuntime).Assembly.GetManifestResourceStream(ResourceName);
        if (bundle is null)
        {
            var python = Environment.GetEnvironmentVariable("OPEN_MONITOR_PYTHON");
            return new(AppContext.BaseDirectory, python ?? "py.exe", python is null);
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(bundle)).ToLowerInvariant();
        bundle.Position = 0;
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenMonitorControl", "worker");
        var destination = Path.Combine(cache, fingerprint);
        using var archive = new ZipArchive(bundle, ZipArchiveMode.Read);
        if (System.IO.Directory.Exists(destination))
        {
            if (MatchesArchive(archive, destination))
                return Bundled(destination);
            foreach (var candidate in System.IO.Directory.EnumerateDirectories(cache, fingerprint + "-*"))
                if (MatchesArchive(archive, candidate))
                    return Bundled(candidate);
            destination += "-" + Guid.NewGuid().ToString("N");
        }
        return Extract(archive, cache, destination);
    }

    private static WorkerRuntime Bundled(string path) => new(path, Path.Combine(path, "python.exe"), false);

    private static WorkerRuntime Extract(ZipArchive archive, string cache, string destination)
    {
        var staging = Path.Combine(cache, ".staging-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(staging);
        try
        {
            archive.ExtractToDirectory(staging);
            try { System.IO.Directory.Move(staging, destination); }
            catch (IOException) when (MatchesArchive(archive, destination)) { }
            return Bundled(destination);
        }
        finally
        {
            if (System.IO.Directory.Exists(staging))
                System.IO.Directory.Delete(staging, recursive: true);
        }
    }

    private static bool MatchesArchive(ZipArchive archive, string directory)
    {
        try
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;
                var file = new FileInfo(Path.Combine(directory, entry.FullName));
                if (!file.Exists || file.Length != entry.Length)
                    return false;
                using var written = file.OpenRead();
                using var original = entry.Open();
                if (!SHA256.HashData(written).AsSpan().SequenceEqual(SHA256.HashData(original)))
                    return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
