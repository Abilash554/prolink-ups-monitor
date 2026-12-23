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
    private const string DemoActivateEventName = @"Global\ProlinkUpsMonitor_Demo_ActivateEvent";
    private const string ShutdownEventName = @"Global\ProlinkUpsMonitor_ShutdownEvent";
    private const string DemoShutdownEventName = @"Global\ProlinkUpsMonitor_Demo_ShutdownEvent";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _shutdownEvent;
    private CancellationTokenSource? _activateListenerCts;
    private ServiceProvider? _services;
    private ShutdownCountdownWindow? _countdownWindow;
    private string _exitReason = "User exited Prolink UPS Monitor";
    private static string _crashLogDirectory = SettingsService.GetDefaultDataDirectory();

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

        var isDemoMode = e.Args.Any(a =>
            string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--dummy", StringComparison.OrdinalIgnoreCase));

        if (isDemoMode)
            _crashLogDirectory = Path.Combine(Path.GetTempPath(), "ProlinkUpsMonitor_Demo");

        var mutexName = isDemoMode ? @"Global\ProlinkUpsMonitor_Demo_SingleInstance" : SingleInstanceMutexName;
        _singleInstanceMutex = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
        {
            // Signal the existing instance to restore its window from the system tray
            if (!isDemoMode)
            {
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
            }

            Shutdown(0);
            return;
        }

        var sc = new ServiceCollection();
        ConfigureServices(sc, isDemoMode);
        _services = sc.BuildServiceProvider();

        var settingsService = _services.GetRequiredService<SettingsService>();
        var settings = settingsService.Current;
        SettingsViewModel.ApplyTheme(settings.Theme);
        if (!isDemoMode)
            _services.GetRequiredService<IHostIntegrationService>().SetStartWithWindows(settings.StartWithWindows);

        if (isDemoMode)
            SeedDemoHistoryIfEmpty(_services.GetRequiredService<HistoryDatabase>(), settings);

        var monitor = _services.GetRequiredService<UpsMonitorService>();
        var scheduler = _services.GetRequiredService<ScheduleService>();
        var autoShutdown = _services.GetRequiredService<AutoShutdownService>();
        var recovery = _services.GetRequiredService<SessionRecoveryService>();
        var tray = _services.GetRequiredService<TrayIconService>();
        var notifier = _services.GetRequiredService<NotificationService>();
        var mainWindow = _services.GetRequiredService<MainWindow>();

        if (settingsService.LoadWarning is { } settingsWarning)
        {
            monitor.RecordEvent(Core.Models.EventSeverity.Warning, Core.Models.EventCategory.System,
                "Settings File Corrupted — Defaults Loaded", settingsWarning);
            notifier.Show("Settings Reset to Defaults", settingsWarning, isWarning: true);
        }

        // If the previous session ended unexpectedly (power cut, battery exhaustion, UPS fault, or auto-shutdown),
        // log it to the Events DB and alert the user via Windows Toast right on bootup.
        if (recovery.PreviousSessionIncident is { } incident)
        {
            monitor.RecordEvent(incident.Severity, Core.Models.EventCategory.System,
                incident.Title, $"{incident.Summary} {incident.LastKnownMetrics}");
            notifier.Show(incident.Title, incident.Summary, isWarning: true);
        }

        SessionEnding += (_, args) => recovery.MarkCleanShutdown($"Windows {args.ReasonSessionEnding}");

        // Background listener for second-instance activation requests and installer/updater graceful shutdown
        var activateName = isDemoMode ? DemoActivateEventName : ActivateEventName;
        var shutdownName = isDemoMode ? DemoShutdownEventName : ShutdownEventName;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, activateName);
        _shutdownEvent = new EventWaitHandle(false, EventResetMode.AutoReset, shutdownName);
        _activateListenerCts = new CancellationTokenSource();
        var listenerToken = _activateListenerCts.Token;
        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { _activateEvent, _shutdownEvent, listenerToken.WaitHandle };
            while (!listenerToken.IsCancellationRequested)
            {
                var signaled = WaitHandle.WaitAny(handles);
                if (signaled == 0)
                {
                    Dispatcher.BeginInvoke(mainWindow.RestoreFromTray);
                }
                else if (signaled == 1)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _exitReason = "Closed by installer/updater";
                        mainWindow.AllowClose = true;
                        mainWindow.Close();
                        Shutdown(0);
                    });
                    break;
                }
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
        tray.BatteryTestRequested += () => _ = Task.Run(async () =>
        {
            try
            {
                await monitor.Start10SecondTestAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _ = Dispatcher.BeginInvoke(() => notifier.Show("Battery Test Failed", ex.Message, isWarning: true));
            }
        });
        tray.ExitRequested += () => Dispatcher.BeginInvoke(() =>
        {
            mainWindow.AllowClose = true;
            mainWindow.Close();
            Shutdown(0);
        });

        monitor.Start();
        scheduler.Start();

        var startMinimized = !isDemoMode && (
            settings.StartMinimizedToTray ||
            e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)));

        MainWindow = mainWindow;
        if (isDemoMode)
            mainWindow.AllowClose = true;
        if (!startMinimized)
            mainWindow.Show();
    }

    private static void ConfigureServices(IServiceCollection services, bool isDemoMode)
    {
        if (isDemoMode)
        {
            var demoDir = Path.Combine(Path.GetTempPath(), "ProlinkUpsMonitor_Demo");
            Directory.CreateDirectory(demoDir);
            services.AddSingleton(_ => new SettingsService(demoDir));
            services.AddSingleton(_ => new HistoryDatabase(Path.Combine(demoDir, "ups_demo.db")));
            services.AddSingleton(_ => new SessionRecoveryService(demoDir));
            services.AddSingleton<IUpsTransport, DemoUpsTransport>();
        }
        else
        {
            services.AddSingleton<SettingsService>();
            services.AddSingleton<HistoryDatabase>();
            services.AddSingleton<SessionRecoveryService>();
            services.AddSingleton<IUpsTransport, Win32HidTransport>();
        }
        services.AddSingleton<UpsMonitorService>();
        services.AddSingleton<UpsCommandProber>();
        if (isDemoMode)
        {
            services.AddSingleton<DemoSystemPowerExecutor>();
            services.AddSingleton<ISystemPowerExecutor>(sp => sp.GetRequiredService<DemoSystemPowerExecutor>());
            services.AddSingleton<IHostIntegrationService>(sp => sp.GetRequiredService<DemoSystemPowerExecutor>());
        }
        else
        {
            services.AddSingleton<WindowsPowerService>();
            services.AddSingleton<ISystemPowerExecutor>(sp => sp.GetRequiredService<WindowsPowerService>());
            services.AddSingleton<IHostIntegrationService>(sp => sp.GetRequiredService<WindowsPowerService>());
        }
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

    private static void SeedDemoHistoryIfEmpty(HistoryDatabase db, Core.Models.UpsSettings settings)
    {
        var now = DateTimeOffset.UtcNow;
        var existing = db.QueryTelemetry(now.AddHours(-2), now, maxPoints: 5);
        if (existing.Count > 0)
            return;

        for (var i = 60; i >= 1; i--)
        {
            var ts = now.AddMinutes(-i);
            var wave = Math.Sin(i * 0.22);
            var inV = Math.Round(230.2 + wave * 2.1, 1);
            var load = (int)Math.Clamp(Math.Round(29 + Math.Sin(i * 0.17) * 9 + (i is >= 18 and <= 24 ? 14 : 0)), 14, 72);
            var raw = new Core.Models.UpsTelemetry
            {
                Timestamp = ts,
                InputVoltage = inV,
                FaultVoltage = 224.0,
                OutputVoltage = inV,
                LoadPercent = load,
                InputFrequency = 50.0,
                BatteryVoltage = 27.2,
                RawStatusBits = "00001001",
                IsLineInteractive = true,
                IsBeeperOn = true
            };
            db.InsertTelemetry(Core.Protocol.PowerEstimator.Enrich(raw, settings));
        }

        db.InsertEvent(new Core.Models.UpsEvent
        {
            Timestamp = now.AddMinutes(-48),
            Severity = Core.Models.EventSeverity.Warning,
            Category = Core.Models.EventCategory.Power,
            Title = "AVR Voltage Regulation Active",
            Message = "AVR boost stabilized brief voltage sag (Input 204.2V -> Output 231.0V)."
        });
        db.InsertEvent(new Core.Models.UpsEvent
        {
            Timestamp = now.AddMinutes(-47),
            Severity = Core.Models.EventSeverity.Info,
            Category = Core.Models.EventCategory.Power,
            Title = "AVR Voltage Regulation Normal",
            Message = "Input voltage returned to normal (229.8V)."
        });
        db.InsertEvent(new Core.Models.UpsEvent
        {
            Timestamp = now.AddMinutes(-22),
            Severity = Core.Models.EventSeverity.Info,
            Category = Core.Models.EventCategory.Battery,
            Title = "Battery Self-Test Completed",
            Message = "10-second self-test passed under 32% load. Battery at 27.2V (100%)."
        });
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
        _countdownWindow?.CloseFromService();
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
                    var probeDbPath = Path.Combine(Path.GetTempPath(), $"probe_{Guid.NewGuid():N}.db");
                    try
                    {
                        var db = new HistoryDatabase(probeDbPath);
                        using var monitor = new UpsMonitorService(transport, settingsSvc, db);
                        var prober = new UpsCommandProber(monitor);
                        var results = await prober.ProbeAllAsync();
                        foreach (var r in results)
                            sb.AppendLine($"  [{r.Command}] {r.Status}: ASCII='{r.RawAscii}' | {r.Notes}");
                    }
                    finally
                    {
                        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                        foreach (var suffix in new[] { "", "-wal", "-shm" })
                        {
                            try { File.Delete(probeDbPath + suffix); } catch { }
                        }
                    }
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
            var path = Path.Combine(_crashLogDirectory, "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] {ex}\r\n\r\n");
        }
        catch
        {
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CloseCountdownWindow();
        _activateListenerCts?.Cancel();
        _activateListenerCts?.Dispose();
        _activateEvent?.Dispose();
        _shutdownEvent?.Dispose();

        if (_services != null)
        {
            try
            {
                // Record clean shutdown and hide/remove tray icon immediately
                _services.GetRequiredService<SessionRecoveryService>().MarkCleanShutdown(_exitReason);
                _services.GetRequiredService<TrayIconService>().Dispose();
                _services.GetRequiredService<ScheduleService>().StopAsync().Wait(TimeSpan.FromSeconds(1));
                _services.GetRequiredService<UpsMonitorService>().StopAsync().Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                LogCrash(ex);
            }
            finally
            {
                try { _services.Dispose(); } catch (Exception ex) { LogCrash(ex); }
                _services = null;
            }
        }

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
