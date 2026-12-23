using System.Text.Json;
using System.Text.Json.Serialization;
using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Services;

public sealed class SessionHeartbeatState
{
    public DateTimeOffset SessionStartedUtc { get; set; }
    public DateTimeOffset LastHeartbeatUtc { get; set; }
    public DateTimeOffset? PowerStateSinceUtc { get; set; }
    public bool CleanShutdown { get; set; }
    public string? CleanShutdownReason { get; set; }
    public string? AutoShutdownReason { get; set; }

    public bool HadTelemetry { get; set; }
    public UpsPowerMode LastPowerMode { get; set; } = UpsPowerMode.Disconnected;
    public double LastInputVoltage { get; set; }
    public double LastOutputVoltage { get; set; }
    public int LastLoadPercent { get; set; }
    public double LastEstimatedWatts { get; set; }
    public double LastBatteryVoltage { get; set; }
    public double LastBatteryPercent { get; set; }
    public bool LastWasUtilityFail { get; set; }
    public bool LastWasBatteryLow { get; set; }
    public bool LastWasUpsFault { get; set; }
    public string LastStatusBits { get; set; } = string.Empty;
}

public sealed record StartupIncidentReport(
    EventSeverity Severity,
    string Title,
    string Summary,
    string LastKnownMetrics,
    DateTimeOffset OccurredAtUtc);

/// <summary>
/// Persists a lightweight atomic heartbeat of the live UPS state every poll so that if
/// the UPS trips, battery exhausts, or PC loses power unexpectedly, the next bootup can
/// diagnose and display why the previous session ended.
/// </summary>
public sealed class SessionRecoveryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _lock = new();
    private readonly string _statePath;
    private readonly SessionHeartbeatState _currentSession;
    private DateTimeOffset _lastDiskWriteUtc = DateTimeOffset.MinValue;

    public DateTimeOffset AppStartedUtc { get; }
    public DateTimeOffset PowerStateSinceUtc { get; private set; }
    public bool IsPowerStateOnBattery { get; private set; }
    public StartupIncidentReport? PreviousSessionIncident { get; private set; }

    public SessionRecoveryService(string? customDirectory = null, DateTimeOffset? startedUtc = null)
    {
        var dir = customDirectory ?? SettingsService.GetDefaultDataDirectory();
        Directory.CreateDirectory(dir);
        _statePath = Path.Combine(dir, "session_state.json");
        AppStartedUtc = startedUtc ?? DateTimeOffset.UtcNow;

        var previous = LoadStateFile();
        PreviousSessionIncident = AnalyzePreviousSession(previous);

        // Carry forward continuous On-AC timestamp across clean app restarts when no outage occurred
        if (previous is { CleanShutdown: true, HadTelemetry: true, LastWasUtilityFail: false, PowerStateSinceUtc: not null } &&
            PreviousSessionIncident == null)
        {
            PowerStateSinceUtc = previous.PowerStateSinceUtc.Value;
        }
        else
        {
            PowerStateSinceUtc = AppStartedUtc;
        }

        _currentSession = new SessionHeartbeatState
        {
            SessionStartedUtc = AppStartedUtc,
            LastHeartbeatUtc = AppStartedUtc,
            PowerStateSinceUtc = PowerStateSinceUtc,
            CleanShutdown = false
        };
        SaveStateFile(_currentSession);
    }

    public void RecordTelemetryHeartbeat(UpsTelemetry t)
    {
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;
            var stateTransition = !_currentSession.HadTelemetry ||
                                  _currentSession.LastPowerMode != t.PowerMode ||
                                  _currentSession.LastWasUtilityFail != t.IsUtilityFail ||
                                  _currentSession.LastWasBatteryLow != t.IsBatteryLow ||
                                  _currentSession.LastWasUpsFault != t.IsUpsFault ||
                                  (t.LoadPercent >= 95 && _currentSession.LastLoadPercent < 95);

            if (!_currentSession.HadTelemetry)
            {
                IsPowerStateOnBattery = t.IsUtilityFail;
                if (t.IsUtilityFail)
                    PowerStateSinceUtc = now;
            }
            else if (_currentSession.LastWasUtilityFail != t.IsUtilityFail)
            {
                IsPowerStateOnBattery = t.IsUtilityFail;
                PowerStateSinceUtc = now;
            }

            _currentSession.LastHeartbeatUtc = now;
            _currentSession.PowerStateSinceUtc = PowerStateSinceUtc;
            _currentSession.HadTelemetry = true;
            _currentSession.LastPowerMode = t.PowerMode;
            _currentSession.LastInputVoltage = t.InputVoltage;
            _currentSession.LastOutputVoltage = t.OutputVoltage;
            _currentSession.LastLoadPercent = t.LoadPercent;
            _currentSession.LastEstimatedWatts = t.EstimatedWatts;
            _currentSession.LastBatteryVoltage = t.BatteryVoltage;
            _currentSession.LastBatteryPercent = t.BatteryPercent;
            _currentSession.LastWasUtilityFail = t.IsUtilityFail;
            _currentSession.LastWasBatteryLow = t.IsBatteryLow;
            _currentSession.LastWasUpsFault = t.IsUpsFault;
            _currentSession.LastStatusBits = t.RawStatusBits;

            // Persist immediately on any state transition or alert; throttle steady-state AC writes to 20s
            if (stateTransition || t.IsUtilityFail || t.IsBatteryLow || t.IsUpsFault ||
                (now - _lastDiskWriteUtc).TotalSeconds >= 20)
            {
                SaveStateFile(_currentSession);
                _lastDiskWriteUtc = now;
            }
        }
    }

    public void RecordAutoShutdownTriggered(string reason, SystemShutdownAction action)
    {
        lock (_lock)
        {
            _currentSession.LastHeartbeatUtc = DateTimeOffset.UtcNow;
            _currentSession.AutoShutdownReason = $"{action} triggered: {reason}";
            _currentSession.CleanShutdown = true;
            _currentSession.CleanShutdownReason = _currentSession.AutoShutdownReason;
            SaveStateFile(_currentSession);
        }
    }

    public void MarkCleanShutdown(string reason)
    {
        lock (_lock)
        {
            _currentSession.LastHeartbeatUtc = DateTimeOffset.UtcNow;
            _currentSession.CleanShutdown = true;
            _currentSession.CleanShutdownReason ??= reason;
            SaveStateFile(_currentSession);
        }
    }

    public void DismissIncident() => PreviousSessionIncident = null;

    internal static StartupIncidentReport? AnalyzePreviousSession(SessionHeartbeatState? prev)
    {
        if (prev == null)
            return null;

        var when = prev.LastHeartbeatUtc;
        var metrics = prev.HadTelemetry
            ? $"Last reading ({when.ToLocalTime():yyyy-MM-dd HH:mm:ss}): Mode={prev.LastPowerMode}, In={prev.LastInputVoltage:F1}V, Out={prev.LastOutputVoltage:F1}V, Load={prev.LastLoadPercent}% (~{prev.LastEstimatedWatts:F0}W), Batt={prev.LastBatteryVoltage:F1}V ({prev.LastBatteryPercent:F0}%)"
            : $"Last heartbeat: {when.ToLocalTime():yyyy-MM-dd HH:mm:ss} (no UPS telemetry received yet).";

        // Case 1: App itself triggered an auto-shutdown due to power loss
        if (!string.IsNullOrWhiteSpace(prev.AutoShutdownReason))
        {
            return new StartupIncidentReport(
                EventSeverity.Warning,
                "Previous Session Ended by UPS Auto-Shutdown",
                prev.AutoShutdownReason,
                metrics,
                when);
        }

        // Case 2: Clean exit (normal app close or normal Windows shutdown)
        if (prev.CleanShutdown)
            return null;

        // Case 3: Unclean exit — diagnose most likely cause from last UPS telemetry!
        if (!prev.HadTelemetry)
        {
            return new StartupIncidentReport(
                EventSeverity.Warning,
                "Previous Session Ended Unexpectedly",
                "The app closed unexpectedly before receiving UPS telemetry (possible sudden PC power loss or forced termination).",
                metrics,
                when);
        }

        if (prev.LastWasUpsFault)
        {
            return new StartupIncidentReport(
                EventSeverity.Critical,
                "Previous Shutdown Caused by UPS Hardware Fault",
                $"The UPS reported an internal fault flag (status {prev.LastStatusBits}) right before power was lost.",
                metrics,
                when);
        }

        if (prev.LastWasUtilityFail && (prev.LastWasBatteryLow || prev.LastBatteryPercent <= 25))
        {
            return new StartupIncidentReport(
                EventSeverity.Critical,
                "Previous Power Loss — UPS Battery Exhausted During Outage",
                $"AC mains was out ({prev.LastInputVoltage:F1}V) and battery fell to {prev.LastBatteryVoltage:F1}V ({prev.LastBatteryPercent:F0}%) before the PC abruptly lost power.",
                metrics,
                when);
        }

        if (prev.LastWasUtilityFail)
        {
            return new StartupIncidentReport(
                EventSeverity.Critical,
                "Previous Power Loss — Shutdown While On Battery",
                $"The PC abruptly lost power while running on UPS battery (Input {prev.LastInputVoltage:F1}V, Load {prev.LastLoadPercent}%, Battery {prev.LastBatteryVoltage:F1}V). Battery may have dropped under load or UPS cut off.",
                metrics,
                when);
        }

        if (prev.LastLoadPercent >= 95)
        {
            return new StartupIncidentReport(
                EventSeverity.Critical,
                "Previous Power Loss — Possible UPS Overload Trip",
                $"Load reached {prev.LastLoadPercent}% (~{prev.LastEstimatedWatts:F0}W) right before the unexpected shutdown.",
                metrics,
                when);
        }

        return new StartupIncidentReport(
            EventSeverity.Warning,
            "Previous Session Ended Unexpectedly (AC Was Online)",
            "UPS was on AC mains at the last poll, so the abrupt exit was likely a sudden power drop faster than the poll interval, UPS trip, Windows BSOD, or force-close.",
            metrics,
            when);
    }

    private SessionHeartbeatState? LoadStateFile()
    {
        if (!File.Exists(_statePath))
            return null;
        try
        {
            var json = File.ReadAllText(_statePath);
            return JsonSerializer.Deserialize<SessionHeartbeatState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void SaveStateFile(SessionHeartbeatState state)
    {
        try
        {
            var json = JsonSerializer.Serialize(state, JsonOptions);
            var tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch
        {
        }
    }
}
