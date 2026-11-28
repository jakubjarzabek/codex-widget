using System.Globalization;
using System.Windows;

namespace CodexWidget;

public partial class App : Application
{
    private Mutex? _mutex;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _mutex = new Mutex(true, @"Local\CodexWidget.SingleInstance", out var created);
        if (!created)
        {
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, a) =>
        {
            _window?.ReportError(a.Exception.Message);
            a.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
            _window?.Dispatcher.BeginInvoke(() => _window.ReportError((a.ExceptionObject as Exception)?.Message ?? "error"));
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            a.SetObserved();
            _window?.Dispatcher.BeginInvoke(() => _window.ReportError(a.Exception.GetBaseException().Message));
        };

        DateTimeOffset? fixedNow = null;
        string? configPath = null;
        for (int i = 0; i + 1 < e.Args.Length; i++)
        {
            if (e.Args[i] == "--now" && DateTimeOffset.TryParse(e.Args[i + 1], CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var n))
                fixedNow = n;
            if (e.Args[i] == "--config") configPath = e.Args[i + 1];
        }

        _window = new MainWindow(fixedNow, configPath);
        _window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _window?.Cleanup();
        if (_mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
        }
        base.OnExit(e);
    }
}
