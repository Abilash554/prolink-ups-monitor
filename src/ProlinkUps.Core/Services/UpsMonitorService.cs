using ProlinkUps.Core.Models;
using ProlinkUps.Core.Protocol;
using ProlinkUps.Core.Transport;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Central background monitor that polls the UPS via USB HID, enriches telemetry,
/// persists history/events to SQLite, and executes safe control commands.
/// </summary>
public sealed class UpsMonitorService : IDisposable
{
    public const int MaxConsecutivePollFailures = 3;

    private readonly IUpsTransport _transport;
    private readonly SettingsService _settingsService;
    private readonly HistoryDatabase _database;
    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private readonly object _timedTestLock = new();

    private CancellationTokenSource? _cts;
    private Task? _pollLoopTask;
    private CancellationTokenSource? _timedTestCts;
    private DateTimeOffset _lastHistoryWriteUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPruneUtc = DateTimeOffset.MinValue;
    private string _activeStatusCommand = "QS";
    private int _consecutivePollFailures;
    private UpsTelemetry? _previousTelemetry;
    private bool _wasConnected;
    private bool _disposed;
    private CalibrationFingerprint _lastCalibration;

    public UpsTelemetry? LatestTelemetry { get; private set; }
    public UpsRatingInfo? RatingInfo { get; private set; }
    public UpsDeviceIdentity? DeviceIdentity { get; private set; }
    public bool IsConnected => _transport.IsConnected && _consecutivePollFailures < MaxConsecutivePollFailures;
    public HidDeviceInfo? ConnectedDevice => _transport.ConnectedDevice;
    public string? LastError { get; private set; }
    public bool IsSoftwareTimedTestActive { get { lock (_timedTestLock) return _timedTestCts != null; } }

    public event Action<UpsTelemetry>? TelemetryUpdated;
    public event Action? HistorySampleRecorded;
    public event Action<bool, string?>? ConnectionStateChanged;
    public event Action<UpsEvent>? EventRecorded;

    private readonly record struct CalibrationFingerprint(
        int RatedVA,
        int RatedWatts,
        int BatteryCount,
        double NominalBatteryVoltage,
        double BatteryCapacityAh,
        double AcFloatFullVoltage,
        double BatteryFullVoltage,
        double BatteryEmptyVoltage,
        double InverterEfficiency,
        double PeukertExponent)
    {
        public static CalibrationFingerprint From(UpsSettings s) => new(
            s.RatedVA, s.RatedWatts, s.BatteryCount, s.NominalBatteryVoltage,
            s.BatteryCapacityAh, s.AcFloatFullVoltage, s.BatteryFullVoltage,
            s.BatteryEmptyVoltage, s.InverterEfficiency, s.PeukertExponent);
    }

    public UpsMonitorService(
        IUpsTransport transport,
        SettingsService settingsService,
        HistoryDatabase database)
    {
        _transport = transport;
        _settingsService = settingsService;
        _database = database;
        _lastCalibration = CalibrationFingerprint.From(_settingsService.Current);

        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    private void OnSettingsChanged(UpsSettings settings)
    {
        var fp = CalibrationFingerprint.From(settings);
        if (fp == _lastCalibration)
            return;

        _lastCalibration = fp;
        var current = LatestTelemetry;
        if (current == null)
            return;

        var reEnriched = PowerEstimator.Enrich(current, settings);
        LatestTelemetry = reEnriched;
        TelemetryUpdated?.Invoke(reEnriched);
    }

    public void Start()
    {
        if (_disposed || _pollLoopTask != null)
            return;

        _cts = new CancellationTokenSource();
        _pollLoopTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts == null)
            return;

        CancelSoftwareTimedTestTimer();
        _cts.Cancel();
        if (_pollLoopTask != null)
        {
            try
            {
                await _pollLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cts.Dispose();
        _cts = null;
        _pollLoopTask = null;
        _transport.Disconnect();
    }

    public async Task ForceReconnectAsync(CancellationToken ct = default)
    {
        await _pollLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _transport.Disconnect();
            _activeStatusCommand = "QS";
            _consecutivePollFailures = 0;
            LatestTelemetry = null;
            SetConnectionState(false, "Reconnecting...");

            var settings = _settingsService.Current;
            var ok = await _transport.ConnectAsync(settings.VendorId, settings.ProductId, ct).ConfigureAwait(false);
            if (ok)
            {
                SetConnectionState(true, null);
                await QueryStaticDeviceInfoAsync(ct).ConfigureAwait(false);
                await PollOnceLockedAsync(ct).ConfigureAwait(false);
            }
            else
            {
                SetConnectionState(false, $"UPS HID device VID_{settings.VendorId:X4}&PID_{settings.ProductId:X4} not accessible.");
            }
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var settings = _settingsService.Current;
            try
            {
                if (!_transport.IsConnected)
                {
                    var connected = await _transport.ConnectAsync(settings.VendorId, settings.ProductId, ct).ConfigureAwait(false);
                    if (!connected)
                    {
                        LatestTelemetry = null;
                        SetConnectionState(false, $"Waiting for UPS HID (VID_{settings.VendorId:X4}&PID_{settings.ProductId:X4})...");
                        await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                        continue;
                    }

                    _activeStatusCommand = "QS";
                    _consecutivePollFailures = 0;
                    SetConnectionState(true, null);
                    RecordEvent(
                        EventSeverity.Info,
                        EventCategory.System,
                        "UPS Connected",
                        $"Connected to {_transport.ConnectedDevice?.Product ?? settings.ModelName} via USB HID.");

                    await QueryStaticDeviceInfoAsync(ct).ConfigureAwait(false);
                }

                await PollOnceAsync(ct).ConfigureAwait(false);

                var delaySec = Math.Clamp(settings.PollIntervalSeconds, 1, 60);
                await Task.Delay(TimeSpan.FromSeconds(delaySec), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LatestTelemetry = null;
                SetConnectionState(false, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task QueryStaticDeviceInfoAsync(CancellationToken ct)
    {
        try
        {
            var fResp = await _transport.SendCommandAsync("F", true, 1000, ct).ConfigureAwait(false);
            if (!MegatecParser.IsEchoedUnsupported("F", fResp))
                RatingInfo = MegatecParser.TryParseRatingResponse(fResp);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch { }

        try
        {
            var iResp = await _transport.SendCommandAsync("I", true, 1000, ct).ConfigureAwait(false);
            if (!MegatecParser.IsEchoedUnsupported("I", iResp))
                DeviceIdentity = MegatecParser.TryParseInfoResponse(iResp);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch { }
    }

    public async Task<UpsTelemetry?> PollOnceAsync(CancellationToken ct = default)
    {
        await _pollLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await PollOnceLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private async Task<UpsTelemetry?> PollOnceLockedAsync(CancellationToken ct)
    {
        if (!_transport.IsConnected)
            return null;

        var raw = await _transport.SendCommandAsync(_activeStatusCommand, true, 1500, ct).ConfigureAwait(false);
        var parsed = MegatecParser.TryParseStatusResponse(raw);

        if (parsed == null && _activeStatusCommand == "QS")
        {
            // Fallback to Q1 if QS fails
            var q1Raw = await _transport.SendCommandAsync("Q1", true, 1500, ct).ConfigureAwait(false);
            parsed = MegatecParser.TryParseStatusResponse(q1Raw);
            if (parsed != null)
                _activeStatusCommand = "Q1";
        }

        if (parsed == null)
        {
            _consecutivePollFailures++;
            LastError = string.IsNullOrEmpty(raw)
                ? "UPS did not respond to status query (possible ViewPower conflict or cable unplug)."
                : $"Unrecognized UPS response: {raw}";

            if (_consecutivePollFailures >= MaxConsecutivePollFailures)
            {
                _transport.Disconnect();
                _activeStatusCommand = "QS";
                LatestTelemetry = null;
                SetConnectionState(false, LastError);
            }
            return null;
        }

        _consecutivePollFailures = 0;
        LastError = null;
        var settings = _settingsService.Current;
        var enriched = PowerEstimator.Enrich(parsed, settings);
        LatestTelemetry = enriched;

        if (!enriched.IsTestInProgress && IsSoftwareTimedTestActive)
            CancelSoftwareTimedTestTimer();

        DetectAndLogTransitions(_previousTelemetry, enriched);
        _previousTelemetry = enriched;

        var now = DateTimeOffset.UtcNow;
        var histInterval = Math.Clamp(settings.HistoryLogIntervalSeconds, 5, 3600);
        if ((now - _lastHistoryWriteUtc).TotalSeconds >= histInterval)
        {
            _database.InsertTelemetry(enriched);
            _lastHistoryWriteUtc = now;
            HistorySampleRecorded?.Invoke();
        }

        if ((now - _lastPruneUtc).TotalHours >= 12)
        {
            _database.PruneOldData(settings.RetentionDays);
            _lastPruneUtc = now;
        }

        TelemetryUpdated?.Invoke(enriched);
        return enriched;
    }

    private void DetectAndLogTransitions(UpsTelemetry? prev, UpsTelemetry curr)
    {
        if (prev == null)
            return;

        if (!prev.IsUtilityFail && curr.IsUtilityFail)
        {
            RecordEvent(EventSeverity.Critical, EventCategory.Power, "Utility Power Lost — On Battery",
                $"Input voltage dropped to {curr.InputVoltage:F1}V. Battery at {curr.BatteryVoltage:F1}V ({curr.BatteryPercent:F0}%).");
        }
        else if (prev.IsUtilityFail && !curr.IsUtilityFail)
        {
            RecordEvent(EventSeverity.Info, EventCategory.Power, "Utility Power Restored",
                $"AC mains restored at {curr.InputVoltage:F1}V ({curr.InputFrequency:F1} Hz).");
        }

        if (!prev.IsBatteryLow && curr.IsBatteryLow)
        {
            RecordEvent(EventSeverity.Critical, EventCategory.Battery, "Low Battery Warning",
                $"UPS reported low battery flag at {curr.BatteryVoltage:F1}V.");
        }

        if (!prev.IsAvrActive && curr.IsAvrActive)
        {
            RecordEvent(EventSeverity.Warning, EventCategory.Power, "AVR Voltage Regulation Active",
                $"AVR active (Input {curr.InputVoltage:F1}V -> Output {curr.OutputVoltage:F1}V).");
        }
        else if (prev.IsAvrActive && !curr.IsAvrActive && !curr.IsUtilityFail)
        {
            RecordEvent(EventSeverity.Info, EventCategory.Power, "AVR Voltage Regulation Normal",
                $"Input voltage returned to normal ({curr.InputVoltage:F1}V).");
        }

        if (!prev.IsTestInProgress && curr.IsTestInProgress)
        {
            RecordEvent(EventSeverity.Info, EventCategory.Battery, "Battery Self-Test Started",
                $"Self-test started at load {curr.LoadPercent}% ({curr.BatteryVoltage:F1}V).");
        }
        else if (prev.IsTestInProgress && !curr.IsTestInProgress)
        {
            RecordEvent(EventSeverity.Info, EventCategory.Battery, "Battery Self-Test Completed",
                $"Self-test finished. Battery at {curr.BatteryVoltage:F1}V ({curr.BatteryPercent:F0}%).");
        }

        if (!prev.IsUpsFault && curr.IsUpsFault)
        {
            RecordEvent(EventSeverity.Critical, EventCategory.System, "UPS Hardware Fault",
                $"UPS reported fault flag (Status: {curr.RawStatusBits}).");
        }

        if (prev.IsBeeperOn != curr.IsBeeperOn)
        {
            RecordEvent(EventSeverity.Info, EventCategory.Control,
                curr.IsBeeperOn ? "Buzzer Enabled" : "Buzzer Muted",
                $"UPS beeper state changed to {(curr.IsBeeperOn ? "ON" : "OFF")}.");
        }
    }

    private void SetConnectionState(bool connected, string? error)
    {
        LastError = error;
        if (_wasConnected && !connected)
        {
            RecordEvent(EventSeverity.Warning, EventCategory.System, "UPS Disconnected",
                error ?? "USB HID communication lost.");
        }
        _wasConnected = connected;
        ConnectionStateChanged?.Invoke(connected, error);
    }

    public void RecordEvent(EventSeverity severity, EventCategory category, string title, string message)
    {
        var evt = new UpsEvent
        {
            Timestamp = DateTimeOffset.UtcNow,
            Severity = severity,
            Category = category,
            Title = title,
            Message = message
        };
        var id = _database.InsertEvent(evt);
        EventRecorded?.Invoke(evt with { Id = id });
    }

    // --- Control Commands (Megatec / PMV) ---

    public Task ToggleBuzzerAsync(CancellationToken ct = default) =>
        SendControlAndRefreshAsync("Q", "Toggle Buzzer (Q)", ct);

    public Task Start10SecondTestAsync(CancellationToken ct = default) =>
        SendControlAndRefreshAsync("T", "10-Second Battery Test (T)", ct);

    public Task StartTestUntilLowAsync(CancellationToken ct = default) =>
        SendControlAndRefreshAsync("TL", "Battery Test Until Low (TL)", ct);

    /// <summary>
    /// Starts a timed battery test for <paramref name="minutes"/> (1–99 min).
    /// Tries hardware Megatec <c>T&lt;nn&gt;</c> first and verifies the UPS entered test mode;
    /// if the firmware ignores <c>T&lt;nn&gt;</c> (common on Prolink PRO1201SFCU units),
    /// falls back to a software-timed <c>TL</c> + automatic <c>CT</c> timer.
    /// </summary>
    public Task<string> StartTimedTestAsync(int minutes, CancellationToken ct = default) =>
        StartTimedTestAsync(minutes, TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 99)), ct);

    internal async Task<string> StartTimedTestAsync(int minutes, TimeSpan softwareDuration, CancellationToken ct = default)
    {
        var mins = Math.Clamp(minutes, 1, 99);
        CancelSoftwareTimedTestTimer();

        var hwCmd = $"T{mins:D2}";
        await _transport.SendCommandAsync(hwCmd, expectResponse: false, timeoutMs: 800, ct: ct).ConfigureAwait(false);
        await Task.Delay(400, ct).ConfigureAwait(false);
        var afterHw = await PollOnceAsync(ct).ConfigureAwait(false);

        if (afterHw is { IsTestInProgress: true })
        {
            RecordEvent(EventSeverity.Info, EventCategory.Control,
                $"Timed Battery Test ({mins} min)",
                $"UPS accepted hardware command '{hwCmd}'.");
            return $"Started hardware {mins}-min battery test ({hwCmd}).";
        }

        // Hardware T<nn> was ignored/unsupported — fall back to software-timed TL + automatic CT
        await _transport.SendCommandAsync("TL", expectResponse: false, timeoutMs: 800, ct: ct).ConfigureAwait(false);
        await Task.Delay(400, ct).ConfigureAwait(false);
        var afterTl = await PollOnceAsync(ct).ConfigureAwait(false);

        if (afterTl is not { IsTestInProgress: true })
        {
            RecordEvent(EventSeverity.Warning, EventCategory.Control,
                $"Timed Battery Test Failed ({mins} min)",
                $"UPS did not enter test mode for '{hwCmd}' or fallback 'TL'.");
            throw new InvalidOperationException($"UPS did not enter battery test mode (firmware rejected '{hwCmd}' and fallback 'TL').");
        }

        CancellationToken timerToken;
        lock (_timedTestLock)
        {
            _timedTestCts = new CancellationTokenSource();
            timerToken = _timedTestCts.Token;
        }

        RecordEvent(EventSeverity.Info, EventCategory.Control,
            $"Software-Timed Battery Test ({mins} min)",
            $"Firmware did not accept '{hwCmd}'; started via 'TL' with automatic cancel ('CT') after {mins} min.");

        _ = RunSoftwareTimedTestStopAsync(softwareDuration, timerToken);
        return $"Hardware {hwCmd} unsupported — running software-timed {mins}-min test (TL + auto-CT).";
    }

    private async Task RunSoftwareTimedTestStopAsync(TimeSpan duration, CancellationToken ct)
    {
        try
        {
            await Task.Delay(duration, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || _disposed)
                return;

            if (_transport.IsConnected)
            {
                await _transport.SendCommandAsync("CT", expectResponse: false, timeoutMs: 800, ct: ct).ConfigureAwait(false);
                RecordEvent(EventSeverity.Info, EventCategory.Control,
                    "Software-Timed Test Timer Elapsed",
                    "Sent 'CT' to end software-timed battery test.");
                await Task.Delay(400, ct).ConfigureAwait(false);
                await PollOnceAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            RecordEvent(EventSeverity.Warning, EventCategory.Control,
                "Failed to End Software-Timed Test", ex.Message);
        }
        finally
        {
            CancelSoftwareTimedTestTimer();
        }
    }

    private void CancelSoftwareTimedTestTimer()
    {
        lock (_timedTestLock)
        {
            if (_timedTestCts != null)
            {
                _timedTestCts.Cancel();
                _timedTestCts.Dispose();
                _timedTestCts = null;
            }
        }
    }

    public Task CancelTestAsync(CancellationToken ct = default)
    {
        CancelSoftwareTimedTestTimer();
        return SendControlAndRefreshAsync("CT", "Cancel Battery Test (CT)", ct);
    }

    public Task ShutdownUpsAsync(double minutes, CancellationToken ct = default)
    {
        var token = FormatShutdownMinutes(minutes);
        return SendControlAndRefreshAsync($"S{token}", $"Scheduled UPS Shutdown (S{token})", ct);
    }

    public Task ShutdownAndRestoreUpsAsync(double offMinutes, int restoreMinutes, CancellationToken ct = default)
    {
        var offToken = FormatShutdownMinutes(offMinutes);
        if (restoreMinutes < 1 || restoreMinutes > 9999)
            throw new ArgumentOutOfRangeException(nameof(restoreMinutes), "Restore delay must be between 1 and 9999 minutes.");
        return SendControlAndRefreshAsync($"S{offToken}R{restoreMinutes:D4}", $"UPS Shutdown & Restore (S{offToken}R{restoreMinutes:D4})", ct);
    }

    public Task CancelShutdownAsync(CancellationToken ct = default) =>
        SendControlAndRefreshAsync("C", "Cancel UPS Shutdown (C)", ct);

    public Task<string> SendRawCommandAsync(string command, bool expectReply, CancellationToken ct = default) =>
        _transport.SendCommandAsync(command, expectReply, 1500, ct);

    private async Task SendControlAndRefreshAsync(string cmd, string description, CancellationToken ct)
    {
        await _transport.SendCommandAsync(cmd, expectResponse: false, timeoutMs: 800, ct: ct).ConfigureAwait(false);
        RecordEvent(EventSeverity.Info, EventCategory.Control, description, $"Sent command '{cmd}' to UPS.");
        await Task.Delay(400, ct).ConfigureAwait(false);
        await PollOnceAsync(ct).ConfigureAwait(false);
    }

    public static bool TryFormatShutdownMinutes(double minutes, out string token, out string description)
    {
        token = string.Empty;
        description = string.Empty;
        if (!double.IsFinite(minutes) || minutes < 0.2 || minutes > 10.0)
            return false;

        if (minutes < 1.0)
        {
            var tenths = Math.Clamp((int)Math.Round(minutes * 10), 2, 9);
            token = $".{tenths}";
            description = $"{tenths * 6} seconds (0.{tenths} min)";
            return true;
        }

        var mins = Math.Clamp((int)Math.Round(minutes), 1, 10);
        token = mins.ToString("D2");
        description = $"{mins} minute(s)";
        return true;
    }

    private static string FormatShutdownMinutes(double minutes)
    {
        if (!TryFormatShutdownMinutes(minutes, out var token, out _))
            throw new ArgumentOutOfRangeException(nameof(minutes), "UPS shutdown delay must be between 0.2 and 10 minutes.");
        return token;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _settingsService.SettingsChanged -= OnSettingsChanged;
        CancelSoftwareTimedTestTimer();
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _pollLock.Dispose();
    }
}
