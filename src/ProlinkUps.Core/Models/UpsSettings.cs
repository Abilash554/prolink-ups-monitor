namespace ProlinkUps.Core.Models;

public enum AppThemeMode
{
    System,
    Dark,
    Light,
    EmeraldDark,
    MidnightSlate
}

public enum TemperatureUnit
{
    Celsius,
    Fahrenheit
}

public enum SystemShutdownAction
{
    Shutdown,
    Hibernate,
    Sleep
}

/// <summary>
/// Persisted application, UPS calibration, polling, and auto-shutdown configuration.
/// </summary>
public sealed class UpsSettings
{
    // Hardware & Calibration
    public string ModelName { get; set; } = "Prolink PRO1201SFCU";
    public int VendorId { get; set; } = 0x0665;
    public int ProductId { get; set; } = 0x5161;
    public int RatedVA { get; set; } = 1200;
    public int RatedWatts { get; set; } = 720;
    public int BatteryCount { get; set; } = 2;
    public double NominalBatteryVoltage { get; set; } = 24.0;
    public double BatteryCapacityAh { get; set; } = 8.2;
    public double AcFloatFullVoltage { get; set; } = 27.2;
    public double BatteryFullVoltage { get; set; } = 25.4;
    public double BatteryEmptyVoltage { get; set; } = 21.0;
    public double InverterEfficiency { get; set; } = 0.82;
    public double PeukertExponent { get; set; } = 1.15;

    // Polling & History
    public int PollIntervalSeconds { get; set; } = 2;
    public int HistoryLogIntervalSeconds { get; set; } = 30;
    public int RetentionDays { get; set; } = 30;

    // Auto-Shutdown
    public bool AutoShutdownEnabled { get; set; } = false;
    public bool ShutdownOnBatteryMinutesEnabled { get; set; } = true;
    public int OnBatteryMinutes { get; set; } = 10;
    public bool ShutdownOnBatteryPercentEnabled { get; set; } = true;
    public int BatteryPercentThreshold { get; set; } = 25;
    public bool ShutdownOnLowBatteryFlag { get; set; } = true;
    public SystemShutdownAction ShutdownAction { get; set; } = SystemShutdownAction.Shutdown;
    public bool AlsoShutdownUps { get; set; } = false;
    public int UpsShutdownDelayMinutes { get; set; } = 2;
    public int CountdownWarningSeconds { get; set; } = 60;
    public string PreShutdownScriptPath { get; set; } = string.Empty;
    public string PreShutdownScriptArgs { get; set; } = string.Empty;
    public int PreShutdownScriptWaitSeconds { get; set; } = 15;

    // UI & Windows Behavior
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public TemperatureUnit TemperatureUnit { get; set; } = TemperatureUnit.Celsius;
    public bool StartWithWindows { get; set; } = true;
    public bool StartMinimizedToTray { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool EnableToastNotifications { get; set; } = true;
    public bool NotifyOnAvr { get; set; } = false;

    public UpsSettings Clone() => (UpsSettings)MemberwiseClone();
}
