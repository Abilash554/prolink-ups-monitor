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
    private readonly IUpsTransport _transport;
    private readonly SettingsService _settingsService;
    private readonly HistoryDatabase _database;

    private CancellationTokenSource? _cts;
    private Task? _pollLoopTask;
    private DateTimeOffset _lastHistoryWriteUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPruneUtc = DateTimeOffset.MinValue;
    private string _activeStatusCommand = "QS";
    private UpsTelemetry? _previousTelemetry;
    private bool _wasConnected;

    public UpsTelemetry? LatestTelemetry { get; private set; }
    public UpsRatingInfo? RatingInfo { get; private set; }
    public UpsDeviceIdentity? DeviceIdentity { get; private set; }
    public bool IsConnected => _transport.IsConnected;
    public HidDeviceInfo? ConnectedDevice => _transport.ConnectedDevice;
    public string? LastError { get; private set; }

    public event Action<UpsTelemetry>? TelemetryUpdated;
    public event Action? HistorySampleRecorded;
    public event Action<bool, string?>? ConnectionStateChanged;
    public event Action<UpsEvent>? EventRecorded;

    public UpsMonitorService(
        IUpsTransport transport,
        SettingsService settingsService,
        HistoryDatabase database)
    {
        _transport = transport;
        _settingsService = settingsService;
        _database = database;

        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    private void OnSettingsChanged(UpsSettings settings)
    {
        var current = LatestTelemetry;
        if (current == null) return;
        var reEnriched = PowerEstimator.Enrich(current, settings);
        LatestTelemetry = reEnriched;
        TelemetryUpdated?.Invoke(reEnriched);
    }

    public void Start()
    {
        if (_pollLoopTask != null)
            return;

        _cts = new CancellationTokenSource();
        _pollLoopTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts == null)
            return;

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
        _transport.Disconnect();
        SetConnectionState(false, "Reconnecting...");
        var settings = _settingsService.Current;
        var ok = await _transport.ConnectAsync(settings.VendorId, settings.ProductId, ct).ConfigureAwait(false);
        if (ok)
        {
            SetConnectionState(true, null);
            await QueryStaticDeviceInfoAsync(ct).ConfigureAwait(false);
            await PollOnceAsync(ct).ConfigureAwait(false);
        }
        else
        {
            SetConnectionState(false, $"UPS HID device VID_{settings.VendorId:X4}&PID_{settings.ProductId:X4} not accessible.");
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
                        SetConnectionState(false, $"Waiting for UPS HID (VID_{settings.VendorId:X4}&PID_{settings.ProductId:X4})...");
                        await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                        continue;
                    }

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
        catch { }

        try
        {
            var iResp = await _transport.SendCommandAsync("I", true, 1000, ct).ConfigureAwait(false);
            if (!MegatecParser.IsEchoedUnsupported("I", iResp))
                DeviceIdentity = MegatecParser.TryParseInfoResponse(iResp);
        }
        catch { }
    }

    public async Task<UpsTelemetry?> PollOnceAsync(CancellationToken ct = default)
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
            LastError = string.IsNullOrEmpty(raw)
                ? "UPS did not respond to status query (possible ViewPower conflict or cable unplug)."
                : $"Unrecognized UPS response: {raw}";
            return null;
        }

        LastError = null;
        var settings = _settingsService.Current;
        var enriched = PowerEstimator.Enrich(parsed, settings);
        LatestTelemetry = enriched;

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

    public Task StartTimedTestAsync(int minutes, CancellationToken ct = default)
    {
        var mins = Math.Clamp(minutes, 1, 99);
        return SendControlAndRefreshAsync($"T{mins:D2}", $"Timed Battery Test ({mins} min)", ct);
    }

    public Task CancelTestAsync(CancellationToken ct = default) =>
        SendControlAndRefreshAsync("CT", "Cancel Battery Test (CT)", ct);

    public Task ShutdownUpsAsync(double minutes, CancellationToken ct = default)
    {
        var token = FormatShutdownMinutes(minutes);
        return SendControlAndRefreshAsync($"S{token}", $"Scheduled UPS Shutdown (S{token})", ct);
    }

    public Task ShutdownAndRestoreUpsAsync(double offMinutes, int restoreMinutes, CancellationToken ct = default)
    {
        var offToken = FormatShutdownMinutes(offMinutes);
        var rest = Math.Clamp(restoreMinutes, 1, 9999);
        return SendControlAndRefreshAsync($"S{offToken}R{rest:D4}", $"UPS Shutdown & Restore (S{offToken}R{rest:D4})", ct);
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

    private static string FormatShutdownMinutes(double minutes)
    {
        if (minutes < 1.0)
        {
            var tenths = Math.Clamp((int)Math.Round(minutes * 10), 2, 9);
            return $".{tenths}";
        }
        var mins = Math.Clamp((int)Math.Round(minutes), 1, 10);
        return mins.ToString("D2");
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
