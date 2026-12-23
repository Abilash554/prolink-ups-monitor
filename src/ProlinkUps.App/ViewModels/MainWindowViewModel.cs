using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.App.Services;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly UpsMonitorService _monitor;
    private readonly SettingsService _settings;
    private readonly IHostIntegrationService _powerService;
    private readonly SessionRecoveryService _recovery;
    private readonly DispatcherTimer _uptimeTimer;

    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private UpsPowerMode _powerMode = UpsPowerMode.Disconnected;
    [ObservableProperty] private string _statusBarText = "Connecting to Prolink PRO1201SFCU...";
    [ObservableProperty] private string _lastUpdatedText = "--:--:--";
    [ObservableProperty] private string _appUptimeText = "0m 00s";
    [ObservableProperty] private string _pcUptimeText = "0m 00s";
    [ObservableProperty] private string _upsPowerDurationText = "On AC: 0m 00s";
    [ObservableProperty] private bool _hasViewPowerConflict;
    [ObservableProperty] private string _viewPowerConflictMessage = string.Empty;
    [ObservableProperty] private bool _hasSettingsWarning;
    [ObservableProperty] private string _settingsWarningMessage = string.Empty;
    [ObservableProperty] private string _upsModelTitle = "Prolink PRO1201SFCU";

    public MainWindowViewModel(
        UpsMonitorService monitor,
        SettingsService settings,
        IHostIntegrationService powerService,
        SessionRecoveryService recovery)
    {
        _monitor = monitor;
        _settings = settings;
        _powerService = powerService;
        _recovery = recovery;

        _upsModelTitle = _settings.Current.ModelName;
        if (!string.IsNullOrWhiteSpace(_settings.LoadWarning))
        {
            _hasSettingsWarning = true;
            _settingsWarningMessage = _settings.LoadWarning;
        }
        _monitor.TelemetryUpdated += OnTelemetryUpdated;
        _monitor.ConnectionStateChanged += OnConnectionChanged;
        _settings.SettingsChanged += s => Dispatch(() => UpsModelTitle = s.ModelName);
        ThemeManager.ThemeChanged += _ => Dispatch(() => OnPropertyChanged(nameof(PowerMode)));

        _uptimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uptimeTimer.Tick += (_, _) => UpdateDurations();
        _uptimeTimer.Start();
        UpdateDurations();

        RefreshViewPowerConflict();
    }

    private void UpdateDurations()
    {
        var now = DateTimeOffset.UtcNow;
        AppUptimeText = FormatUptime(now - _recovery.AppStartedUtc);
        PcUptimeText = FormatUptime(TimeSpan.FromMilliseconds(Environment.TickCount64));
        var stateLabel = _recovery.IsPowerStateOnBattery ? "On Battery" : "On AC";
        UpsPowerDurationText = $"{stateLabel}: {FormatUptime(now - _recovery.PowerStateSinceUtc)}";
    }

    public static string FormatUptime(TimeSpan span)
    {
        if (span.TotalSeconds < 0) span = TimeSpan.Zero;
        if (span.TotalDays >= 1)
            return $"{(int)span.TotalDays}d {span.Hours}h {span.Minutes:D2}m";
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours}h {span.Minutes:D2}m {span.Seconds:D2}s";
        return $"{span.Minutes}m {span.Seconds:D2}s";
    }

    public void RefreshViewPowerConflict()
    {
        var status = _powerService.CheckViewPowerConflict();
        Dispatch(() =>
        {
            HasViewPowerConflict = status.IsConflicting;
            ViewPowerConflictMessage = status.Summary;
        });
    }

    [RelayCommand]
    private void DismissSettingsWarning()
    {
        _settings.DismissLoadWarning();
        HasSettingsWarning = false;
    }

    [RelayCommand]
    private async Task StopViewPowerAsync()
    {
        var stopped = await _powerService.StopViewPowerElevatedAsync();
        RefreshViewPowerConflict();
        if (!stopped && HasViewPowerConflict)
        {
            ViewPowerConflictMessage = "Could not stop ViewPower (UAC cancelled or service still running). Stop 'upsMonitor' manually in Services.";
        }
        await _monitor.ForceReconnectAsync();
    }

    private void OnConnectionChanged(bool connected, string? error)
    {
        Dispatch(() =>
        {
            IsConnected = connected;
            if (!connected)
            {
                PowerMode = UpsPowerMode.Disconnected;
                StatusBarText = error ?? "Disconnected from UPS.";
            }
        });
    }

    private void OnTelemetryUpdated(UpsTelemetry t)
    {
        Dispatch(() =>
        {
            IsConnected = true;
            PowerMode = t.PowerMode;
            LastUpdatedText = t.Timestamp.ToLocalTime().ToString("HH:mm:ss");
            StatusBarText =
                $"{t.PowerMode}  •  In: {t.InputVoltage:F1}V (~{t.EstimatedInputWatts:F0}W)  •  " +
                $"Out: {t.OutputVoltage:F1}V (~{t.EstimatedWatts:F0}W, {t.LoadPercent}%)  •  " +
                $"Batt: {t.BatteryVoltage:F1}V ({t.BatteryPercent:F0}%, ~{t.EstimatedRuntimeMinutes:F0}m)";
        });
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
