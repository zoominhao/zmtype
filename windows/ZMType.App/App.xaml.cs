using System.Windows;
using ZMType.App.Services;

namespace ZMType.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\ZMType_Windows_SingleInstance_Mutex";
    private const string ShowSettingsEventName = @"Local\ZMType_Windows_ShowSettings_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showSettingsEvent;
    private CancellationTokenSource? _ipcCts;
    private AppCoordinator? _coordinator;
    private TrayService? _trayService;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // Signal the already-running instance to open Settings, then exit quietly
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ShowSettingsEventName);
                existingEvent.Set();
            }
            catch
            {
                // Ignore
            }
            Shutdown(0);
            return;
        }

        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        StartSingleInstanceSignalListener();

        _coordinator = new AppCoordinator(Dispatcher);
        _coordinator.Start();
        _trayService = new TrayService(_coordinator, ExitApplication);

        var openAppsOnStart = e.Args.Any(a =>
            string.Equals(a, "--apps", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "/apps", StringComparison.OrdinalIgnoreCase));

        var openSettingsOnStart = openAppsOnStart || e.Args.Any(a =>
            string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "/settings", StringComparison.OrdinalIgnoreCase));

        if (openSettingsOnStart || !_coordinator.Settings.IsActiveEngineConfigured)
        {
            _coordinator.OpenSettingsWindow(selectAppsTab: openAppsOnStart);
        }
    }

    private void StartSingleInstanceSignalListener()
    {
        _ipcCts = new CancellationTokenSource();
        var ct = _ipcCts.Token;
        var waitEvent = _showSettingsEvent;
        if (waitEvent is null)
        {
            return;
        }

        Task.Run(() =>
        {
            var handles = new WaitHandle[] { waitEvent, ct.WaitHandle };
            while (!ct.IsCancellationRequested)
            {
                var idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    Dispatcher.BeginInvoke(() => _coordinator?.OpenSettingsWindow());
                }
                else
                {
                    break;
                }
            }
        }, ct);
    }

    private void ExitApplication()
    {
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _ipcCts?.Cancel();
        _ipcCts?.Dispose();
        _trayService?.Dispose();
        _coordinator?.Dispose();
        _showSettingsEvent?.Dispose();
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
        }
        base.OnExit(e);
    }
}
