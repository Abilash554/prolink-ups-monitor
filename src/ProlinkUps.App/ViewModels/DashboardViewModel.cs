using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.ViewModels;

public sealed record SparklinePoint(DateTime Timestamp, double InputVoltage, double OutputVoltage, int LoadPercent, double EstimatedWatts);

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly UpsMonitorService _monitor;
    private readonly SettingsService _settings;
    private readonly SessionRecoveryService _recovery;
    private readonly HistoryDatabase _database;
    private readonly DispatcherTimer _uptimeTimer;
    private readonly List<SparklinePoint> _sparklineBuffer = [];

    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private UpsPowerMode _powerMode = UpsPowerMode.Disconnected;
    [ObservableProperty] private string _powerModeLabel = "Connecting...";
    [ObservableProperty] private string _outputRegulationLabel = "Standby";
    [ObservableProperty] private string _modelName = "Prolink PRO1201SFCU";
    [ObservableProperty] private string _devicePortSubtitle = "USB HID (VID_0665 & PID_5161)";
    [ObservableProperty] private string _batteryBankLabel = "24V · 2×12V 8.2Ah";
    [ObservableProperty] private string _ratedCapacityLabel = "1200 VA / 720 W";
    [ObservableProperty] private int _ratedWatts = 720;
    [ObservableProperty] private string _appUptimeText = "0m 00s";
    [ObservableProperty] private string _pcUptimeText = "0m 00s";
    [ObservableProperty] private string _upsPowerDurationText = "On AC: 0m 00s";
    [ObservableProperty] private string _upsPowerStateShortLabel = "ON AC";
    [ObservableProperty] private string _upsPowerDurationValue = "0m 00s";
    [ObservableProperty] private double _voltageBandPercent = 50.0;
    [ObservableProperty] private string _sparklineWindowSubtitle = "Waiting for live samples...";

    // Previous-boot incident forensics banner
    [ObservableProperty] private bool _hasStartupIncident;
    [ObservableProperty] private string _incidentTitle = string.Empty;
    [ObservableProperty] private string _incidentMessage = string.Empty;

    [ObservableProperty] private double _inputVoltage;
    [ObservableProperty] private double _faultVoltage;
    [ObservableProperty] private double _outputVoltage;
    [ObservableProperty] private double _inputFrequency;
    [ObservableProperty] private int _loadPercent;
    [ObservableProperty] private double _estimatedWatts;
    [ObservableProperty] private double _estimatedInputWatts;
    [ObservableProperty] private double _estimatedVA;
    [ObservableProperty] private double _batteryVoltage;
    [ObservableProperty] private double _batteryPercent;
    [ObservableProperty] private double _estimatedRuntimeMinutes;
    [ObservableProperty] private bool _isTestInProgress;
    [ObservableProperty] private string _actionFeedback = string.Empty;

    // Formatted single-string readouts (clean unit spacing + safe "--" placeholders when disconnected)
    public string DeviceHeaderSubtitle => $"{ModelName} · {DevicePortSubtitle}";
    public bool CanStart10sTest => IsConnected && !IsTestInProgress;
    public string BackupShortDisplay => IsConnected ? $"~{EstimatedRuntimeMinutes:F0}m" : "--";
    public string LoadWattsValueDisplay => IsConnected ? $"~{EstimatedWatts:F0}" : "--";
    public string RatedWattsDisplay => $"of {RatedWatts} W rated";
    public string LoadVaBadgeDisplay => IsConnected ? $"● ~{EstimatedVA:F0} VA" : "● -- VA";
    public string BatteryVoltageValueDisplay => IsConnected ? $"{BatteryVoltage:F1}" : "--";
    public string RuntimeEstimateDisplay => IsConnected ? $"Est. ~{EstimatedRuntimeMinutes:F0} min" : "Est. -- min";
    public string FrequencyDisplay => IsConnected ? $"{InputFrequency:F1} Hz" : "-- Hz";
    public string InputVoltageDisplay => IsConnected ? $"{InputVoltage:F1} V" : "-- V";
    public string OutputVoltageDisplay => IsConnected ? $"{OutputVoltage:F1} V" : "-- V";
    public string SparklineInputBadge => IsConnected ? $"● Input {InputVoltage:F1} V" : "● Input -- V";
    public string SparklineLoadBadge => IsConnected ? $"● Load {LoadPercent}% (~{EstimatedWatts:F0} W)" : "● Load --%";

    public IReadOnlyList<SparklinePoint> SparklinePoints
    {
        get
        {
            lock (_sparklineBuffer)
            {
                return _sparklineBuffer.ToArray();
            }
        }
    }

    public event Action? SparklineUpdated;

    public DashboardViewModel(
        UpsMonitorService monitor,
        SettingsService settings,
        SessionRecoveryService recovery,
        HistoryDatabase database)
    {
        _monitor = monitor;
        _settings = settings;
        _recovery = recovery;
        _database = database;

        ApplySettingsMetadata(_settings.Current);
        LoadStartupIncident();
        SeedRecentSparklineFromDatabase();

        _monitor.TelemetryUpdated += OnTelemetryUpdated;
        _monitor.ConnectionStateChanged += OnConnectionChanged;
        Services.ThemeManager.ThemeChanged += _ => Dispatch(() =>
        {
            OnPropertyChanged(nameof(PowerMode));
            OnPropertyChanged(nameof(LoadPercent));
            OnPropertyChanged(nameof(BatteryPercent));
        });
        _settings.SettingsChanged += s => Dispatch(() =>
        {
            ApplySettingsMetadata(s);
            if (_monitor.LatestTelemetry != null)
                ApplyTelemetry(_monitor.LatestTelemetry);
            else
                NotifyFormattedReadouts();
        });

        _uptimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uptimeTimer.Tick += (_, _) => UpdateDurations();
        _uptimeTimer.Start();
        UpdateDurations();

        if (_monitor.LatestTelemetry != null)
            ApplyTelemetry(_monitor.LatestTelemetry);
    }

    private void SeedRecentSparklineFromDatabase()
    {
        try
        {
            var nowUtc = DateTimeOffset.UtcNow;
            var recent = _database.QueryTelemetry(nowUtc.AddMinutes(-5), nowUtc, maxPoints: 120);
            if (recent.Count == 0)
                return;

            lock (_sparklineBuffer)
            {
                foreach (var r in recent)
                {
                    _sparklineBuffer.Add(new SparklinePoint(
                        r.Timestamp.LocalDateTime,
                        r.InputVoltage,
                        r.OutputVoltage,
                        r.LoadPercent,
                        r.EstimatedWatts));
                }
            }
            UpdateSparklineSubtitle();
        }
        catch
        {
        }
    }

    private void UpdateDurations()
    {
        var now = DateTimeOffset.UtcNow;
        AppUptimeText = MainWindowViewModel.FormatUptime(now - _recovery.AppStartedUtc);
        PcUptimeText = MainWindowViewModel.FormatUptime(TimeSpan.FromMilliseconds(Environment.TickCount64));
        var stateLabel = _recovery.IsPowerStateOnBattery ? "On Battery" : "On AC";
        var dur = MainWindowViewModel.FormatUptime(now - _recovery.PowerStateSinceUtc);
        UpsPowerDurationText = $"{stateLabel}: {dur}";
        UpsPowerStateShortLabel = _recovery.IsPowerStateOnBattery ? "ON BATT" : "ON AC";
        UpsPowerDurationValue = dur;
    }

    private void LoadStartupIncident()
    {
        var inc = _recovery.PreviousSessionIncident;
        if (inc == null)
        {
            HasStartupIncident = false;
            return;
        }

        HasStartupIncident = true;
        IncidentTitle = inc.Title;
        IncidentMessage = $"{inc.Summary}\n{inc.LastKnownMetrics}";
    }

    [RelayCommand]
    private void DismissIncident()
    {
        _recovery.DismissIncident();
        HasStartupIncident = false;
    }

    private void ApplySettingsMetadata(UpsSettings s)
    {
        ModelName = s.ModelName;
        RatedWatts = s.RatedWatts;
        RatedCapacityLabel = $"{s.RatedVA} VA / {s.RatedWatts} W";
        var cellV = s.BatteryCount > 0 ? s.NominalBatteryVoltage / s.BatteryCount : 12.0;
        BatteryBankLabel = $"{s.NominalBatteryVoltage:F0}V · {s.BatteryCount}×{cellV:F0}V {s.BatteryCapacityAh:F1}Ah";
        OnPropertyChanged(nameof(DeviceHeaderSubtitle));
        OnPropertyChanged(nameof(RatedWattsDisplay));
    }

    [RelayCommand]
    private async Task Start10sTestAsync()
    {
        try
        {
            await _monitor.Start10SecondTestAsync();
            ActionFeedback = "Started 10-second battery self-test.";
        }
        catch (Exception ex)
        {
            ActionFeedback = ex.Message;
        }
    }

    [RelayCommand]
    private async Task CancelTestAsync()
    {
        try
        {
            await _monitor.CancelTestAsync();
            ActionFeedback = "Sent cancel self-test command.";
        }
        catch (Exception ex)
        {
            ActionFeedback = ex.Message;
        }
    }

    private void OnConnectionChanged(bool connected, string? error)
    {
        Dispatch(() =>
        {
            IsConnected = connected;
            if (!connected)
            {
                PowerMode = UpsPowerMode.Disconnected;
                PowerModeLabel = "Disconnected";
                OutputRegulationLabel = "No Connection";
                DevicePortSubtitle = error ?? "Waiting for USB HID...";

                // Clear stale live telemetry so old values are never displayed as live
                InputVoltage = 0;
                FaultVoltage = 0;
                OutputVoltage = 0;
                InputFrequency = 0;
                LoadPercent = 0;
                EstimatedWatts = 0;
                EstimatedInputWatts = 0;
                EstimatedVA = 0;
                BatteryVoltage = 0;
                BatteryPercent = 0;
                EstimatedRuntimeMinutes = 0;
                IsTestInProgress = false;
                VoltageBandPercent = 0;
            }
            else if (_monitor.ConnectedDevice is { } dev)
            {
                DevicePortSubtitle = $"{dev.Manufacturer} {dev.Product} · VID_{dev.VendorId:X4}&PID_{dev.ProductId:X4}";
            }

            NotifyFormattedReadouts();
        });
    }

    private void OnTelemetryUpdated(UpsTelemetry t)
    {
        lock (_sparklineBuffer)
        {
            var localTs = t.Timestamp.LocalDateTime;
            // Avoid inserting duplicate timestamps (e.g., calibration re-enrichment)
            if (_sparklineBuffer.Count > 0 && Math.Abs((localTs - _sparklineBuffer[^1].Timestamp).TotalMilliseconds) < 250)
            {
                _sparklineBuffer[^1] = new SparklinePoint(localTs, t.InputVoltage, t.OutputVoltage, t.LoadPercent, t.EstimatedWatts);
            }
            else
            {
                _sparklineBuffer.Add(new SparklinePoint(localTs, t.InputVoltage, t.OutputVoltage, t.LoadPercent, t.EstimatedWatts));
            }

            var cutoff = DateTime.Now.AddMinutes(-5);
            while (_sparklineBuffer.Count > 300 || (_sparklineBuffer.Count > 2 && _sparklineBuffer[0].Timestamp < cutoff))
                _sparklineBuffer.RemoveAt(0);
        }

        Dispatch(() =>
        {
            ApplyTelemetry(t);
            UpdateSparklineSubtitle();
            SparklineUpdated?.Invoke();
        });
    }

    private void UpdateSparklineSubtitle()
    {
        SparklinePoint[] snapshot;
        lock (_sparklineBuffer)
            snapshot = _sparklineBuffer.ToArray();

        if (snapshot.Length == 0)
        {
            SparklineWindowSubtitle = "Waiting for live samples...";
            return;
        }

        if (snapshot.Length == 1)
        {
            SparklineWindowSubtitle = "Collecting 5m window (1 sample)";
            return;
        }

        var span = snapshot[^1].Timestamp - snapshot[0].Timestamp;
        if (span.TotalSeconds < 270)
        {
            var spanText = span.TotalMinutes >= 1
                ? $"{(int)span.TotalMinutes}m {span.Seconds:D2}s"
                : $"{Math.Max(1, (int)Math.Round(span.TotalSeconds))}s";
            SparklineWindowSubtitle = $"Showing {spanText} of 5m window (collecting · {snapshot.Length} pts)";
        }
        else
        {
            SparklineWindowSubtitle = $"Rolling 5m window · {snapshot.Length} samples";
        }
    }

    private void ApplyTelemetry(UpsTelemetry t)
    {
        IsConnected = true;
        PowerMode = t.PowerMode;
        PowerModeLabel = t.PowerMode switch
        {
            UpsPowerMode.Online => "AC Mains Online",
            UpsPowerMode.AvrBoostBuck => "AVR Voltage Regulation",
            UpsPowerMode.OnBattery => "On Battery Power",
            UpsPowerMode.Testing => "Battery Self-Test Active",
            UpsPowerMode.Fault => "UPS Hardware Fault",
            _ => "Disconnected"
        };

        OutputRegulationLabel = t.PowerMode switch
        {
            UpsPowerMode.Online => "Normal AC Pass-Through",
            UpsPowerMode.AvrBoostBuck => t.InputVoltage < t.OutputVoltage ? "AVR Boost Active" : "AVR Buck Active",
            UpsPowerMode.OnBattery => "Inverter Supplying Load",
            UpsPowerMode.Testing => "Self-Test Inverter Load",
            UpsPowerMode.Fault => "Output Fault Condition",
            _ => "Standby"
        };

        if (_monitor.ConnectedDevice is { } dev)
            DevicePortSubtitle = $"{dev.Manufacturer} {dev.Product} · VID_{dev.VendorId:X4}&PID_{dev.ProductId:X4}";

        InputVoltage = t.InputVoltage;
        FaultVoltage = t.FaultVoltage;
        OutputVoltage = t.OutputVoltage;
        InputFrequency = t.InputFrequency;
        LoadPercent = t.LoadPercent;
        EstimatedWatts = t.EstimatedWatts;
        EstimatedInputWatts = t.EstimatedInputWatts;
        EstimatedVA = t.EstimatedVA;
        BatteryVoltage = t.BatteryVoltage;
        BatteryPercent = t.BatteryPercent;
        EstimatedRuntimeMinutes = t.EstimatedRuntimeMinutes;
        IsTestInProgress = t.IsTestInProgress;
        VoltageBandPercent = Math.Clamp((t.OutputVoltage - 190.0) / 70.0 * 100.0, 4.0, 96.0);

        NotifyFormattedReadouts();
    }

    private void NotifyFormattedReadouts()
    {
        OnPropertyChanged(nameof(DeviceHeaderSubtitle));
        OnPropertyChanged(nameof(CanStart10sTest));
        OnPropertyChanged(nameof(BackupShortDisplay));
        OnPropertyChanged(nameof(LoadWattsValueDisplay));
        OnPropertyChanged(nameof(RatedWattsDisplay));
        OnPropertyChanged(nameof(LoadVaBadgeDisplay));
        OnPropertyChanged(nameof(BatteryVoltageValueDisplay));
        OnPropertyChanged(nameof(RuntimeEstimateDisplay));
        OnPropertyChanged(nameof(FrequencyDisplay));
        OnPropertyChanged(nameof(InputVoltageDisplay));
        OnPropertyChanged(nameof(OutputVoltageDisplay));
        OnPropertyChanged(nameof(SparklineInputBadge));
        OnPropertyChanged(nameof(SparklineLoadBadge));
    }

    private static void Dispatch(Action action)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess())
            action();
        else
            d.BeginInvoke(action);
    }
}
