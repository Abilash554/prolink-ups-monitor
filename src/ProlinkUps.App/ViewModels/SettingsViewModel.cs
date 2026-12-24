using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.App.Services;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly IHostIntegrationService _powerService;
    private bool _isLoading;

    [ObservableProperty] private string _modelName = string.Empty;
    [ObservableProperty] private int _ratedVA;
    [ObservableProperty] private int _ratedWatts;
    [ObservableProperty] private int _batteryCount;
    [ObservableProperty] private double _nominalBatteryVoltage;
    [ObservableProperty] private double _batteryCapacityAh;
    [ObservableProperty] private double _acFloatFullVoltage;
    [ObservableProperty] private double _batteryFullVoltage;
    [ObservableProperty] private double _batteryEmptyVoltage;
    [ObservableProperty] private double _inverterEfficiency;
    [ObservableProperty] private double _peukertExponent;

    [ObservableProperty] private int _pollIntervalSeconds;
    [ObservableProperty] private int _historyLogIntervalSeconds;
    [ObservableProperty] private int _retentionDays;

    [ObservableProperty] private AppThemeMode _theme;
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _minimizeToTrayOnClose;
    [ObservableProperty] private bool _enableToastNotifications;
    [ObservableProperty] private bool _notifyOnAvr;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public IReadOnlyList<AppThemeMode> AvailableThemes { get; } = Enum.GetValues<AppThemeMode>();

    public string AppVersionDisplay { get; } = GetAppVersionDisplay();

    public string AppVersionTooltip { get; } = $"Prolink UPS Monitor {GetAppVersionDisplay()} (.NET {Environment.Version.Major}.{Environment.Version.Minor})";

    private static string GetAppVersionDisplay()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(SettingsViewModel).Assembly;
        var infoVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var clean = infoVersion.Split('+')[0].Trim();
            if (!string.IsNullOrEmpty(clean))
                return clean.StartsWith('v') || clean.StartsWith('V') ? clean : $"v{clean}";
        }

        var ver = asm.GetName().Version;
        return ver is not null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v0.0.0";
    }

    public SettingsViewModel(SettingsService settingsService, IHostIntegrationService powerService)
    {
        _settingsService = settingsService;
        _powerService = powerService;
        LoadFromSettings();
    }

    public void LoadFromSettings()
    {
        _isLoading = true;
        try
        {
            var s = _settingsService.Current;
            ModelName = s.ModelName;
            RatedVA = s.RatedVA;
            RatedWatts = s.RatedWatts;
            BatteryCount = s.BatteryCount;
            NominalBatteryVoltage = s.NominalBatteryVoltage;
            BatteryCapacityAh = s.BatteryCapacityAh;
            AcFloatFullVoltage = s.AcFloatFullVoltage;
            BatteryFullVoltage = s.BatteryFullVoltage;
            BatteryEmptyVoltage = s.BatteryEmptyVoltage;
            InverterEfficiency = s.InverterEfficiency;
            PeukertExponent = s.PeukertExponent;

            PollIntervalSeconds = s.PollIntervalSeconds;
            HistoryLogIntervalSeconds = s.HistoryLogIntervalSeconds;
            RetentionDays = s.RetentionDays;

            Theme = s.Theme;
            StartWithWindows = s.StartWithWindows;
            StartMinimizedToTray = s.StartMinimizedToTray;
            MinimizeToTrayOnClose = s.MinimizeToTrayOnClose;
            EnableToastNotifications = s.EnableToastNotifications;
            NotifyOnAvr = s.NotifyOnAvr;
        }
        finally
        {
            _isLoading = false;
        }
    }

    partial void OnThemeChanged(AppThemeMode value)
    {
        if (_isLoading)
            return;

        ApplyTheme(value);

        var s = _settingsService.Current.Clone();
        if (s.Theme != value)
        {
            s.Theme = value;
            _settingsService.Save(s);
        }

        StatusMessage = $"Theme applied: {ThemeManager.GetThemeDisplayName(value)}.";
    }

    [RelayCommand]
    private void Save()
    {
        if (BatteryEmptyVoltage >= BatteryFullVoltage)
        {
            StatusMessage = "Error: Battery Empty (V) must be lower than On-Battery Full (V).";
            return;
        }
        if (BatteryFullVoltage > AcFloatFullVoltage)
        {
            StatusMessage = "Error: On-Battery Full (V) cannot exceed AC Float Full (V).";
            return;
        }

        var s = _settingsService.Current.Clone();
        s.ModelName = string.IsNullOrWhiteSpace(ModelName) ? "Prolink PRO1201SFCU" : ModelName.Trim();
        s.RatedVA = Math.Clamp(RatedVA, 100, 20000);
        s.RatedWatts = Math.Clamp(RatedWatts, 100, 20000);
        s.BatteryCount = Math.Clamp(BatteryCount, 1, 20);
        s.NominalBatteryVoltage = Math.Clamp(NominalBatteryVoltage, 12.0, 240.0);
        s.BatteryCapacityAh = Math.Clamp(BatteryCapacityAh, 1.0, 500.0);
        s.AcFloatFullVoltage = Math.Clamp(AcFloatFullVoltage, 12.0, 300.0);
        s.BatteryFullVoltage = Math.Clamp(BatteryFullVoltage, 11.0, 300.0);
        s.BatteryEmptyVoltage = Math.Clamp(BatteryEmptyVoltage, 9.0, 260.0);
        s.InverterEfficiency = Math.Clamp(InverterEfficiency, 0.50, 0.98);
        s.PeukertExponent = Math.Clamp(PeukertExponent, 1.00, 1.50);

        s.PollIntervalSeconds = Math.Clamp(PollIntervalSeconds, 1, 60);
        s.HistoryLogIntervalSeconds = Math.Clamp(HistoryLogIntervalSeconds, 5, 3600);
        s.RetentionDays = Math.Clamp(RetentionDays, 1, 365);

        s.Theme = Theme;
        s.StartWithWindows = StartWithWindows;
        s.StartMinimizedToTray = StartMinimizedToTray;
        s.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
        s.EnableToastNotifications = EnableToastNotifications;
        s.NotifyOnAvr = NotifyOnAvr;

        _settingsService.Save(s);
        LoadFromSettings();
        var startupOk = _powerService.SetStartWithWindows(StartWithWindows);
        ApplyTheme(Theme);

        StatusMessage = startupOk
            ? $"Settings saved at {DateTime.Now:HH:mm:ss}."
            : $"Settings saved at {DateTime.Now:HH:mm:ss} (warning: failed to update Windows Startup registry entry).";
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        _settingsService.ResetToDefaults();
        LoadFromSettings();
        var startupOk = _powerService.SetStartWithWindows(StartWithWindows);
        ApplyTheme(Theme);
        StatusMessage = startupOk
            ? "Settings reset to Prolink PRO1201SFCU defaults (1200 VA / 720 W)."
            : "Settings reset to defaults (warning: failed to update Windows Startup registry entry).";
    }

    public static void ApplyTheme(AppThemeMode mode) => ThemeManager.ApplyTheme(mode);
}
