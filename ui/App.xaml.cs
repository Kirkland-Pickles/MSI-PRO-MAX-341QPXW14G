using System.Windows;

namespace MonitorControl;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? reopen;
    private RegisteredWaitHandle? reopenRegistration;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [ElevatedLayout.Argument, var payload])
        {
            Shutdown(await ElevatedLayout.RunAsync(payload));
            return;
        }
        bool startInTray = e.Args is ["--startup"];
        reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpenMonitorControl.ShowSettings");
        instance = new Mutex(true, @"Local\OpenMonitorControl.Desktop", out var first);
        if (!first)
        {
            if (!startInTray)
                reopen.Set();
            Shutdown();
            return;
        }
        Appearance.Apply(Resources);
        var window = new MainWindow();
        MainWindow = window;
        reopenRegistration = ThreadPool.RegisterWaitForSingleObject(reopen,
            (_, _) => Dispatcher.BeginInvoke(window.ShowSettings), null, Timeout.Infinite, false);
        if (startInTray)
            window.StartInTray();
        else
            window.Show();
        _ = window.CheckForUpdateAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        reopenRegistration?.Unregister(null);
        reopen?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }

}
