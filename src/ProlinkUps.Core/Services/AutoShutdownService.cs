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
/// pre-shutdown countdown window, auto-cancels if AC mains returns, and runs pre-shutdown scripts.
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
    private bool _shutdownDispatched;

    public bool IsCountdownActive { get; private set; }
    public bool IsDryRun { get; private set; }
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

        lock (_stateLock)
        {
            if (!telemetry.IsUtilityFail)
            {
                _onBatteryStartUtc = null;
                _postponedUntilUtc = null;
                _shutdownDispatched = false;

                if (IsCountdownActive && !IsDryRun)
                {
                    CancelCountdownInternal("AC utility power restored.");
                }
                return;
            }

            _onBatteryStartUtc ??= now;

            if (!settings.AutoShutdownEnabled || IsCountdownActive || _shutdownDispatched)
                return;

            if (_postponedUntilUtc.HasValue && now < _postponedUntilUtc.Value)
                return;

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
                StartCountdownInternal(
                    Math.Max(5, settings.CountdownWarningSeconds),
                    triggerReason,
                    settings.ShutdownAction,
                    dryRun: false);
            }
        }
    }

    public void StartDryRunCountdown(int? secondsOverride = null)
    {
        var settings = _settingsService.Current;
        lock (_stateLock)
        {
            if (IsCountdownActive)
                return;

            StartCountdownInternal(
                secondsOverride ?? Math.Max(5, settings.CountdownWarningSeconds),
                "Dry-Run Test: Simulated power failure auto-shutdown warning.",
                settings.ShutdownAction,
                dryRun: true);
        }
    }

    public void PostponeCountdown(int minutes = 5)
    {
        lock (_stateLock)
        {
            if (!IsCountdownActive)
                return;

            _postponedUntilUtc = _clock().AddMinutes(Math.Max(1, minutes));
            CancelCountdownInternal($"User postponed shutdown by {minutes} minute(s).");
        }
    }

    public void CancelCountdown(string reason = "Cancelled by user.")
    {
        lock (_stateLock)
        {
            if (!IsCountdownActive)
                return;

            // Suppress immediate re-trigger for 60s when cancelled manually on battery
            if (!IsDryRun)
                _postponedUntilUtc = _clock().AddMinutes(1);

            CancelCountdownInternal(reason);
        }
    }

    private void StartCountdownInternal(int seconds, string reason, SystemShutdownAction action, bool dryRun)
    {
        IsCountdownActive = true;
        IsDryRun = dryRun;
        RemainingSeconds = seconds;
        CountdownReason = reason;

        _countdownCts?.Cancel();
        _countdownCts?.Dispose();
        _countdownCts = new CancellationTokenSource();
        var token = _countdownCts.Token;

        var state = new ShutdownCountdownState(true, dryRun, seconds, reason, action);
        if (!dryRun)
        {
            _monitor.RecordEvent(EventSeverity.Critical, EventCategory.Shutdown,
                "Auto-Shutdown Countdown Started", $"{reason} Action: {action} in {seconds}s.");
        }

        CountdownStarted?.Invoke(state);
        _ = RunCountdownLoopAsync(seconds, reason, action, dryRun, token);
    }

    private void CancelCountdownInternal(string reason)
    {
        _countdownCts?.Cancel();
        IsCountdownActive = false;
        RemainingSeconds = 0;
        var wasDryRun = IsDryRun;
        IsDryRun = false;
        CountdownReason = string.Empty;

        if (!wasDryRun)
        {
            _monitor.RecordEvent(EventSeverity.Info, EventCategory.Shutdown,
                "Auto-Shutdown Cancelled", reason);
        }

        CountdownCancelled?.Invoke(reason);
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
    }

    public async Task ExecuteShutdownAsync(SystemShutdownAction action, bool dryRun, CancellationToken ct = default)
    {
        lock (_stateLock)
        {
            IsCountdownActive = false;
            RemainingSeconds = 0;
            if (!dryRun)
                _shutdownDispatched = true;
        }

        if (dryRun)
        {
            CountdownCancelled?.Invoke("Dry-run countdown completed (no system shutdown performed).");
            ShutdownExecuted?.Invoke(action, true);
            return;
        }

        var settings = _settingsService.Current;

        if (!string.IsNullOrWhiteSpace(settings.PreShutdownScriptPath))
        {
            try
            {
                _monitor.RecordEvent(EventSeverity.Info, EventCategory.Shutdown,
                    "Running Pre-Shutdown Script", settings.PreShutdownScriptPath);
                await _powerExecutor.RunPreShutdownScriptAsync(
                    settings.PreShutdownScriptPath,
                    settings.PreShutdownScriptArgs,
                    Math.Clamp(settings.PreShutdownScriptWaitSeconds, 1, 120),
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _monitor.RecordEvent(EventSeverity.Warning, EventCategory.Shutdown,
                    "Pre-Shutdown Script Failed", ex.Message);
            }
        }

        if (settings.AlsoShutdownUps && _monitor.IsConnected)
        {
            try
            {
                await _monitor.ShutdownUpsAsync(settings.UpsShutdownDelayMinutes, ct).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        _monitor.RecordEvent(EventSeverity.Critical, EventCategory.Shutdown,
            $"Executing System {action}", "Auto-shutdown threshold reached and countdown elapsed.");

        await _powerExecutor.ExecutePowerActionAsync(action, ct).ConfigureAwait(false);
        ShutdownExecuted?.Invoke(action, false);
    }

    public void Dispose()
    {
        _monitor.TelemetryUpdated -= OnTelemetryUpdated;
        _countdownCts?.Cancel();
        _countdownCts?.Dispose();
    }
}
