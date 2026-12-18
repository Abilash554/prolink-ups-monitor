using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ProlinkUps.App.Services;
using ProlinkUps.App.ViewModels;
using ProlinkUps.App.Views;
using ProlinkUps.Core.Services;
using ProlinkUps.Core.Transport;

namespace ProlinkUps.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Global\ProlinkUpsMonitor_SingleInstance";
    private const string ActivateEventName = @"Global\ProlinkUpsMonitor_ActivateEvent";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private CancellationTokenSource? _activateListenerCts;
    private ServiceProvider? _services;
    private ShutdownCountdownWindow? _countdownWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();

        if (e.Args.Any(a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = await RunHeadlessProbeAsync();
            Shutdown(exitCode);
            return;
        }

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // Signal the existing instance to restore its window from the system tray
            try
            {
                if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var existingEvent))
                {
                    using (existingEvent)
                    {
                        existingEvent.Set();
                    }
                }
            }
            catch
            {
            }

            Shutdown(0);
            return;
        }

        var sc = new ServiceCollection();
        ConfigureServices(sc);
        _services = sc.BuildServiceProvider();

        var settings = _services.GetRequiredService<SettingsService>().Current;
        SettingsViewModel.ApplyTheme(settings.Theme);
        _services.GetRequiredService<WindowsPowerService>().SetStartWithWindows(settings.StartWithWindows);

        var monitor = _services.GetRequiredService<UpsMonitorService>();
        var scheduler = _services.GetRequiredService<ScheduleService>();
        var autoShutdown = _services.GetRequiredService<AutoShutdownService>();
        var recovery = _services.GetRequiredService<SessionRecoveryService>();
        var tray = _services.GetRequiredService<TrayIconService>();
        var notifier = _services.GetRequiredService<NotificationService>();
        var mainWindow = _services.GetRequiredService<MainWindow>();

        // If the previous session ended unexpectedly (power cut, battery exhaustion, UPS fault, or auto-shutdown),
        // log it to the Events DB and alert the user via Windows Toast right on bootup.
        if (recovery.PreviousSessionIncident is { } incident)
        {
            monitor.RecordEvent(incident.Severity, Core.Models.EventCategory.System,
                incident.Title, $"{incident.Summary} {incident.LastKnownMetrics}");
            notifier.Show(incident.Title, incident.Summary, isWarning: true);
        }

        SessionEnding += (_, args) => recovery.MarkCleanShutdown($"Windows {args.ReasonSessionEnding}");

        // Background listener for second-instance activation requests (e.g., clicking Desktop shortcut)
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateListenerCts = new CancellationTokenSource();
        var listenerToken = _activateListenerCts.Token;
        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { _activateEvent, listenerToken.WaitHandle };
            while (!listenerToken.IsCancellationRequested)
            {
                if (WaitHandle.WaitAny(handles) == 0)
                    Dispatcher.BeginInvoke(mainWindow.RestoreFromTray);
            }
        }, listenerToken);

        monitor.TelemetryUpdated += t =>
        {
            recovery.RecordTelemetryHeartbeat(t);
            Dispatcher.BeginInvoke(() => tray.UpdateTelemetry(t, true));
        };
        monitor.ConnectionStateChanged += (conn, _) => Dispatcher.BeginInvoke(() => tray.UpdateTelemetry(monitor.LatestTelemetry, conn));
        monitor.EventRecorded += evt => Dispatcher.BeginInvoke(() => notifier.NotifyEvent(evt));

        autoShutdown.CountdownStarted += state => Dispatcher.BeginInvoke(() => ShowOrUpdateCountdown(autoShutdown, state));
        autoShutdown.CountdownUpdated += state => Dispatcher.BeginInvoke(() => ShowOrUpdateCountdown(autoShutdown, state));
        autoShutdown.CountdownCancelled += _ => Dispatcher.BeginInvoke(CloseCountdownWindow);
        autoShutdown.ShutdownExecuted += (action, dryRun) =>
        {
            if (!dryRun)
                recovery.RecordAutoShutdownTriggered(autoShutdown.CountdownReason, action);
        };

        tray.OpenRequested += () => Dispatcher.BeginInvoke(mainWindow.RestoreFromTray);
        tray.BatteryTestRequested += () => _ = monitor.Start10SecondTestAsync();
        tray.ExitRequested += () => Dispatcher.BeginInvoke(() =>
        {
            mainWindow.AllowClose = true;
            mainWindow.Close();
            Shutdown(0);
        });

        monitor.Start();
        scheduler.Start();

        var startMinimized = settings.StartMinimizedToTray ||
                             e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        MainWindow = mainWindow;
        if (!startMinimized)
            mainWindow.Show();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<SettingsService>();
        services.AddSingleton<HistoryDatabase>();
        services.AddSingleton<SessionRecoveryService>();
        services.AddSingleton<IUpsTransport, Win32HidTransport>();
        services.AddSingleton<UpsMonitorService>();
        services.AddSingleton<UpsCommandProber>();
        services.AddSingleton<WindowsPowerService>();
        services.AddSingleton<ISystemPowerExecutor>(sp => sp.GetRequiredService<WindowsPowerService>());
        services.AddSingleton<AutoShutdownService>();
        services.AddSingleton<ScheduleService>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<NotificationService>();

        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ChartsHistoryViewModel>();
        services.AddSingleton<ControlsScheduleViewModel>();
        services.AddSingleton<AutoShutdownViewModel>();
        services.AddSingleton<EventsViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<SettingsViewModel>();

        services.AddSingleton<MainWindow>();
        services.AddSingleton<DashboardPage>();
        services.AddSingleton<ChartsHistoryPage>();
        services.AddSingleton<ControlsSchedulePage>();
        services.AddSingleton<AutoShutdownPage>();
        services.AddSingleton<EventsPage>();
        services.AddSingleton<DiagnosticsPage>();
        services.AddSingleton<SettingsPage>();
    }

    private void ShowOrUpdateCountdown(AutoShutdownService autoShutdown, ShutdownCountdownState state)
    {
        if (_countdownWindow == null)
        {
            _countdownWindow = new ShutdownCountdownWindow(autoShutdown, state);
            _countdownWindow.Closed += (_, _) => _countdownWindow = null;
            _countdownWindow.Show();
        }
        else
        {
            _countdownWindow.UpdateState(state);
        }
    }

    private void CloseCountdownWindow()
    {
        _countdownWindow?.Close();
        _countdownWindow = null;
    }

    private static async Task<int> RunHeadlessProbeAsync()
    {
        var sb = new StringBuilder();
        try
        {
            var settingsSvc = new SettingsService();
            var powerSvc = new WindowsPowerService();
            using var transport = new Win32HidTransport();
            var s = settingsSvc.Current;

            var devices = transport.EnumerateMatchingDevices(s.VendorId, s.ProductId);
            sb.AppendLine($"Matched HID devices: {devices.Count}");
            foreach (var d in devices)
            {
                sb.AppendLine($"  VID=0x{d.VendorId:X4} PID=0x{d.ProductId:X4} MFG={d.Manufacturer} PROD={d.Product} UsagePage=0x{d.UsagePage:X4} In={d.InputReportLength} Out={d.OutputReportLength}");
                sb.AppendLine($"  Path={d.DevicePath}");
            }

            var conflict = powerSvc.CheckViewPowerConflict();
            sb.AppendLine($"ViewPower conflict: {conflict.IsConflicting} ({conflict.Summary})");

            if (!conflict.IsConflicting && devices.Count > 0)
            {
                if (await transport.ConnectAsync(s.VendorId, s.ProductId))
                {
                    var db = new HistoryDatabase(Path.Combine(Path.GetTempPath(), $"probe_{Guid.NewGuid():N}.db"));
                    using var monitor = new UpsMonitorService(transport, settingsSvc, db);
                    var prober = new UpsCommandProber(monitor);
                    var results = await prober.ProbeAllAsync();
                    foreach (var r in results)
                        sb.AppendLine($"  [{r.Command}] {r.Status}: ASCII='{r.RawAscii}' | {r.Notes}");
                }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"Probe exception: {ex}");
        }

        var outPath = Path.Combine(SettingsService.GetDefaultDataDirectory(), "probe_output.txt");
        File.WriteAllText(outPath, sb.ToString());
        return 0;
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash(args.Exception);
            args.SetObserved();
        };
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var path = Path.Combine(SettingsService.GetDefaultDataDirectory(), "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] {ex}\r\n\r\n");
        }
        catch
        {
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activateListenerCts?.Cancel();
        _activateListenerCts?.Dispose();
        _activateEvent?.Dispose();

        if (_services != null)
        {
            try
            {
                // Record clean shutdown and dispose TrayIcon synchronously first so Windows removes the tray icon immediately
                _services.GetRequiredService<SessionRecoveryService>().MarkCleanShutdown("User exited Prolink UPS Monitor");
                _services.GetRequiredService<TrayIconService>().Dispose();
                _services.GetRequiredService<ScheduleService>().Dispose();
                _services.GetRequiredService<UpsMonitorService>().Dispose();
                _services.Dispose();
            }
            catch
            {
            }
        }

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
