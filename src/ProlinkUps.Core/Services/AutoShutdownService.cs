using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Abstraction over OS power actions and pre-shutdown script execution for testability.
/// </summary>
public interface ISystemPowerExecutor
{
    Task RunPreShutdownScriptAsync(string scriptPath, string arguments, int waitSeconds, CancellationToken ct = default);
    Task ExecutePowerActionAsync(SystemShutdownAction action, CancellationToken ct = default);
}

public sealed record ShutdownCountdownState(
    bool IsActive,
    bool IsDryRun,
    int RemainingSeconds,
    string Reason,
    SystemShutdownAction Action);

/// <summary>
/// Monitors live UPS telemetry against configured auto-shutdown thresholds, manages the
/// pre-shutdown countdown window, auto-cancels if AC mains returns (including mid-script),
/// and runs pre-shutdown scripts.
/// </summary>
public sealed class AutoShutdownService : IDisposable
{
    private readonly UpsMonitorService _monitor;
    private readonly SettingsService _settingsService;
    private readonly ISystemPowerExecutor _powerExecutor;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _stateLock = new();

    private DateTimeOffset? _onBatteryStartUtc;
    private DateTimeOffset? _postponedUntilUtc;
    private CancellationTokenSource? _countdownCts;
    private CancellationTokenSource? _executionCts;
    private bool _isExecutingShutdown;
    private bool _shutdownDispatched;
    private bool _disposed;

    public bool IsCountdownActive { get; private set; }
    public bool IsDryRun { get; private set; }
    public bool IsExecutingShutdown { get { lock (_stateLock) return _isExecutingShutdown; } }
    public int RemainingSeconds { get; private set; }
    public string CountdownReason { get; private set; } = string.Empty;

    public TimeSpan OnBatteryDuration
    {
        get
        {
            lock (_stateLock)
            {
                return _onBatteryStartUtc.HasValue
                    ? _clock() - _onBatteryStartUtc.Value
                    : TimeSpan.Zero;
            }
        }
    }

    public event Action<ShutdownCountdownState>? CountdownStarted;
    public event Action<ShutdownCountdownState>? CountdownUpdated;
    public event Action<string>? CountdownCancelled;
    public event Action<SystemShutdownAction, bool>? ShutdownExecuted;

    public AutoShutdownService(
        UpsMonitorService monitor,
        SettingsService settingsService,
        ISystemPowerExecutor powerExecutor,
        Func<DateTimeOffset>? clock = null)
    {
        _monitor = monitor;
        _settingsService = settingsService;
        _powerExecutor = powerExecutor;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        _monitor.TelemetryUpdated += OnTelemetryUpdated;
    }

    private void OnTelemetryUpdated(UpsTelemetry telemetry) => EvaluateTelemetry(telemetry);

    public void EvaluateTelemetry(UpsTelemetry telemetry)
    {
        var settings = _settingsService.Current;
        var now = _clock();

        // Treat intentional self-tests while AC mains is still present (>=100V) as non-outage
        var effectiveUtilityFail = telemetry.IsUtilityFail &&
                                   !(telemetry.IsTestInProgress && telemetry.InputVoltage >= 100.0);

        ShutdownCountdownState? startedState = null;
        string? cancelledReason = null;
        bool logCancelEvent = false;
        bool logStartEvent = false;
        CancellationToken loopToken = CancellationToken.None;

        lock (_stateLock)
        {
            if (_disposed)
                return;

            if (!effectiveUtilityFail)
            {
                _onBatteryStartUtc = null;
                _postponedUntilUtc = null;
                _shutdownDispatched = false;

                if ((IsCountdownActive && !IsDryRun) || _isExecutingShutdown)
                {
                    var wasExecuting = _isExecutingShutdown;
                    CancelCountdownLocked();
                    _executionCts?.Cancel();
                    _isExecutingShutdown = false;
                    cancelledReason = wasExecuting
                        ? "AC utility power restored while preparing shutdown."
                        : "AC utility power restored.";
                    logCancelEvent = true;
                }
            }
            else
            {
                _onBatteryStartUtc ??= now;

                // Allow a real outage trigger to preempt an active dry-run countdown!
                var blockedByRealCountdown = IsCountdownActive && !IsDryRun;
                if (settings.AutoShutdownEnabled &&
                    !blockedByRealCountdown &&
                    !_isExecutingShutdown &&
                    !_shutdownDispatched &&
                    (!_postponedUntilUtc.HasValue || now >= _postponedUntilUtc.Value))
                {
                    string? triggerReason = null;

                    if (settings.ShutdownOnLowBatteryFlag && telemetry.IsBatteryLow)
                    {
                        triggerReason = $"UPS reported Low Battery ({telemetry.BatteryVoltage:F1}V).";
                    }
                    else if (settings.ShutdownOnBatteryPercentEnabled &&
                             telemetry.BatteryPercent <= settings.BatteryPercentThreshold)
                    {
                        triggerReason = $"Battery dropped to {telemetry.BatteryPercent:F0}% (threshold: {settings.BatteryPercentThreshold}%).";
                    }
                    else if (settings.ShutdownOnBatteryMinutesEnabled &&
                             (now - _onBatteryStartUtc.Value).TotalMinutes >= settings.OnBatteryMinutes)
                    {
                        triggerReason = $"On battery for {settings.OnBatteryMinutes} minute(s).";
                    }

                    if (triggerReason != null)
                    {
                        (startedState, loopToken) = BeginCountdownLocked(
                            Math.Max(5, settings.CountdownWarningSeconds),
                            triggerReason,
                            settings.ShutdownAction,
                            dryRun: false);
                        logStartEvent = true;
                    }
                }
            }
        }

        if (cancelledReason != null)
        {
            if (logCancelEvent)
            {
                _monitor.RecordEvent(EventSeverity.Info, EventCategory.Shutdown,
                    "Auto-Shutdown Cancelled", cancelledReason);
            }
            CountdownCancelled?.Invoke(cancelledReason);
        }

        if (startedState != null)
        {
            if (logStartEvent)
            {
                _monitor.RecordEvent(EventSeverity.Critical, EventCategory.Shutdown,
                    "Auto-Shutdown Countdown Started",
                    $"{startedState.Reason} Action: {startedState.Action} in {startedState.RemainingSeconds}s.");
            }
            CountdownStarted?.Invoke(startedState);
            _ = RunCountdownLoopAsync(startedState.RemainingSeconds, startedState.Reason, startedState.Action, dryRun: false, loopToken);
        }
    }

    public void StartDryRunCountdown(int? secondsOverride = null, SystemShutdownAction? actionOverride = null)
    {
        var settings = _settingsService.Current;
        ShutdownCountdownState? startedState = null;
        CancellationToken loopToken = CancellationToken.None;

        lock (_stateLock)
        {
            if (_disposed || IsCountdownActive || _isExecutingShutdown)
                return;

            (startedState, loopToken) = BeginCountdownLocked(
                secondsOverride ?? Math.Max(5, settings.CountdownWarningSeconds),
                "Dry-Run Test: Simulated power failure auto-shutdown warning.",
                actionOverride ?? settings.ShutdownAction,
                dryRun: true);
        }

        if (startedState != null)
        {
            CountdownStarted?.Invoke(startedState);
            _ = RunCountdownLoopAsync(startedState.RemainingSeconds, startedState.Reason, startedState.Action, dryRun: true, loopToken);
        }
    }

    public void PostponeCountdown(int minutes = 5)
    {
        string? cancelledReason = null;
        bool wasDryRun = false;

        lock (_stateLock)
        {
            if (!IsCountdownActive)
                return;

            wasDryRun = IsDryRun;
            if (!wasDryRun)
                _postponedUntilUtc = _clock().AddMinutes(Math.Max(1, minutes));

            CancelCountdownLocked();
            cancelledReason = wasDryRun
                ? "Dry-run countdown postponed (cancelled)."
                : $"User postponed shutdown by {Math.Max(1, minutes)} minute(s).";
        }

        if (!wasDryRun)
        {
            _monitor.RecordEvent(EventSeverity.Info, EventCategory.Shutdown,
                "Auto-Shutdown Cancelled", cancelledReason);
        }
        CountdownCancelled?.Invoke(cancelledReason);
    }

    public void CancelCountdown(string reason = "Cancelled by user.")
    {
        bool wasDryRun;

        lock (_stateLock)
        {
            if (!IsCountdownActive && !_isExecutingShutdown)
                return;

            wasDryRun = IsDryRun;
            // Suppress immediate re-trigger for 60s when cancelled manually on battery
            if (!wasDryRun)
                _postponedUntilUtc = _clock().AddMinutes(1);

            CancelCountdownLocked();
            _executionCts?.Cancel();
            _isExecutingShutdown = false;
        }

        if (!wasDryRun)
        {
            _monitor.RecordEvent(EventSeverity.Info, EventCategory.Shutdown,
                "Auto-Shutdown Cancelled", reason);
        }
        CountdownCancelled?.Invoke(reason);
    }

    private (ShutdownCountdownState State, CancellationToken Token) BeginCountdownLocked(
        int seconds,
        string reason,
        SystemShutdownAction action,
        bool dryRun)
    {
        IsCountdownActive = true;
        IsDryRun = dryRun;
        RemainingSeconds = seconds;
        CountdownReason = reason;

        _countdownCts?.Cancel();
        _countdownCts?.Dispose();
        _countdownCts = new CancellationTokenSource();

        var state = new ShutdownCountdownState(true, dryRun, seconds, reason, action);
        return (state, _countdownCts.Token);
    }

    private void CancelCountdownLocked()
    {
        _countdownCts?.Cancel();
        IsCountdownActive = false;
        RemainingSeconds = 0;
        IsDryRun = false;
        CountdownReason = string.Empty;
    }

    private async Task RunCountdownLoopAsync(
        int totalSeconds,
        string reason,
        SystemShutdownAction action,
        bool dryRun,
        CancellationToken ct)
    {
        try
        {
            for (var s = totalSeconds - 1; s >= 0; s--)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                lock (_stateLock)
                {
                    if (!IsCountdownActive || ct.IsCancellationRequested)
                        return;
                    RemainingSeconds = s;
                }
                CountdownUpdated?.Invoke(new ShutdownCountdownState(true, dryRun, s, reason, action));
            }

            await ExecuteShutdownAsync(action, dryRun, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                IsCountdownActive = false;
                _isExecutingShutdown = false;
                _shutdownDispatched = false;
            }
            _monitor.RecordEvent(EventSeverity.Critical, EventCategory.Shutdown,
                "Auto-Shutdown Execution Failed", ex.Message);
        }
    }

    public async Task ExecuteShutdownAsync(SystemShutdownAction action, bool dryRun, CancellationToken ct = default)
    {
        if (dryRun)
        {
            lock (_stateLock)
            {
                IsCountdownActive = false;
                RemainingSeconds = 0;
                IsDryRun = false;
            }
            CountdownCancelled?.Invoke("Dry-run countdown completed (no system shutdown performed).");
            ShutdownExecuted?.Invoke(action, true);
            return;
        }

        CancellationTokenSource linkedCts;
        lock (_stateLock)
        {
            if (ct.IsCancellationRequested || _disposed)
                return;

            IsCountdownActive = false;
            RemainingSeconds = 0;
            _isExecutingShutdown = true;

            _executionCts?.Cancel();
            _executionCts?.Dispose();
            _executionCts = new CancellationTokenSource();
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _executionCts.Token);
        }

        using (linkedCts)
        {
            var execToken = linkedCts.Token;
            var settings = _settingsService.Current;

            try
            {
                if (!string.IsNullOrWhiteSpace(settings.PreShutdownScriptPath))
                {
                    execToken.ThrowIfCancellationRequested();
                    _monitor.RecordEvent(EventSeverity.Info, EventCategory.Shutdown,
                        "Running Pre-Shutdown Script", settings.PreShutdownScriptPath);
                    try
                    {
                        await _powerExecutor.RunPreShutdownScriptAsync(
                            settings.PreShutdownScriptPath,
                            settings.PreShutdownScriptArgs,
                            Math.Clamp(settings.PreShutdownScriptWaitSeconds, 1, 120),
                            execToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (execToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _monitor.RecordEvent(EventSeverity.Warning, EventCategory.Shutdown,
                            "Pre-Shutdown Script Failed", ex.Message);
                    }
                }

                // Abort immediately if AC power returned or user cancelled while the script ran
                if (IsExecutionAborted(execToken))
                    return;

                if (settings.AlsoShutdownUps && _monitor.IsConnected)
                {
                    try
                    {
                        await _monitor.ShutdownUpsAsync(settings.UpsShutdownDelayMinutes, execToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (execToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _monitor.RecordEvent(EventSeverity.Warning, EventCategory.Shutdown,
                            "UPS Power-Off Command Failed", ex.Message);
                    }
                }

                if (IsExecutionAborted(execToken))
                    return;

                _monitor.RecordEvent(EventSeverity.Critical, EventCategory.Shutdown,
                    $"Executing System {action}", "Auto-shutdown threshold reached and countdown elapsed.");

                await _powerExecutor.ExecutePowerActionAsync(action, execToken).ConfigureAwait(false);

                lock (_stateLock)
                {
                    _isExecutingShutdown = false;
                    _shutdownDispatched = true;
                }

                ShutdownExecuted?.Invoke(action, false);
            }
            catch (OperationCanceledException) when (execToken.IsCancellationRequested)
            {
                lock (_stateLock)
                {
                    _isExecutingShutdown = false;
                    _shutdownDispatched = false;
                }
            }
            catch (Exception ex)
            {
                lock (_stateLock)
                {
                    _isExecutingShutdown = false;
                    _shutdownDispatched = false;
                }
                _monitor.RecordEvent(EventSeverity.Critical, EventCategory.Shutdown,
                    $"System {action} Failed", ex.Message);
                throw;
            }
        }
    }

    private bool IsExecutionAborted(CancellationToken execToken)
    {
        lock (_stateLock)
        {
            return execToken.IsCancellationRequested || !_isExecutingShutdown || _disposed;
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _monitor.TelemetryUpdated -= OnTelemetryUpdated;
            _countdownCts?.Cancel();
            _countdownCts?.Dispose();
            _countdownCts = null;
            _executionCts?.Cancel();
            _executionCts?.Dispose();
            _executionCts = null;
        }
    }
}
