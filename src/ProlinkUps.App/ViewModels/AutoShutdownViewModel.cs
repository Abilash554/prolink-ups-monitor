using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.ViewModels;

public sealed partial class AutoShutdownViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly AutoShutdownService _autoShutdown;

    [ObservableProperty] private bool _autoShutdownEnabled;
    [ObservableProperty] private bool _shutdownOnBatteryMinutesEnabled;
    [ObservableProperty] private int _onBatteryMinutes;
    [ObservableProperty] private bool _shutdownOnBatteryPercentEnabled;
    [ObservableProperty] private int _batteryPercentThreshold;
    [ObservableProperty] private bool _shutdownOnLowBatteryFlag;
    [ObservableProperty] private SystemShutdownAction _shutdownAction;
    [ObservableProperty] private bool _alsoShutdownUps;
    [ObservableProperty] private int _upsShutdownDelayMinutes;
    [ObservableProperty] private int _countdownWarningSeconds;
    [ObservableProperty] private string _preShutdownScriptPath = string.Empty;
    [ObservableProperty] private string _preShutdownScriptArgs = string.Empty;
    [ObservableProperty] private int _preShutdownScriptWaitSeconds;
    [ObservableProperty] private string _saveStatus = string.Empty;

    public IReadOnlyList<SystemShutdownAction> AvailableActions { get; } = Enum.GetValues<SystemShutdownAction>();

    public AutoShutdownViewModel(SettingsService settingsService, AutoShutdownService autoShutdown)
    {
        _settingsService = settingsService;
        _autoShutdown = autoShutdown;
        LoadFromSettings();
    }

    public void LoadFromSettings()
    {
        var s = _settingsService.Current;
        AutoShutdownEnabled = s.AutoShutdownEnabled;
        ShutdownOnBatteryMinutesEnabled = s.ShutdownOnBatteryMinutesEnabled;
        OnBatteryMinutes = s.OnBatteryMinutes;
        ShutdownOnBatteryPercentEnabled = s.ShutdownOnBatteryPercentEnabled;
        BatteryPercentThreshold = s.BatteryPercentThreshold;
        ShutdownOnLowBatteryFlag = s.ShutdownOnLowBatteryFlag;
        ShutdownAction = s.ShutdownAction;
        AlsoShutdownUps = s.AlsoShutdownUps;
        UpsShutdownDelayMinutes = s.UpsShutdownDelayMinutes;
        CountdownWarningSeconds = s.CountdownWarningSeconds;
        PreShutdownScriptPath = s.PreShutdownScriptPath;
        PreShutdownScriptArgs = s.PreShutdownScriptArgs;
        PreShutdownScriptWaitSeconds = s.PreShutdownScriptWaitSeconds;
    }

    [RelayCommand]
    private void Save()
    {
        var scriptPath = PreShutdownScriptPath.Trim();
        var s = _settingsService.Current.Clone();
        s.AutoShutdownEnabled = AutoShutdownEnabled;
        s.ShutdownOnBatteryMinutesEnabled = ShutdownOnBatteryMinutesEnabled;
        s.OnBatteryMinutes = Math.Clamp(OnBatteryMinutes, 1, 180);
        s.ShutdownOnBatteryPercentEnabled = ShutdownOnBatteryPercentEnabled;
        s.BatteryPercentThreshold = Math.Clamp(BatteryPercentThreshold, 5, 95);
        s.ShutdownOnLowBatteryFlag = ShutdownOnLowBatteryFlag;
        s.ShutdownAction = ShutdownAction;
        s.AlsoShutdownUps = AlsoShutdownUps;
        s.UpsShutdownDelayMinutes = Math.Clamp(UpsShutdownDelayMinutes, 1, 10);
        s.CountdownWarningSeconds = Math.Clamp(CountdownWarningSeconds, 5, 300);
        s.PreShutdownScriptPath = scriptPath;
        s.PreShutdownScriptArgs = PreShutdownScriptArgs.Trim();
        s.PreShutdownScriptWaitSeconds = Math.Clamp(PreShutdownScriptWaitSeconds, 1, 120);

        _settingsService.Save(s);
        LoadFromSettings();

        var warnings = new List<string>();
        if (AutoShutdownEnabled && !ShutdownOnBatteryMinutesEnabled && !ShutdownOnBatteryPercentEnabled && !ShutdownOnLowBatteryFlag)
            warnings.Add("no trigger conditions are enabled");
        if (!string.IsNullOrEmpty(scriptPath) && !System.IO.File.Exists(scriptPath))
            warnings.Add("pre-shutdown script file was not found");

        SaveStatus = warnings.Count > 0
            ? $"Saved at {DateTime.Now:HH:mm:ss} — warning: {string.Join("; ", warnings)}."
            : $"Auto-shutdown configuration saved at {DateTime.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private void TestWarningCountdown()
    {
        _autoShutdown.StartDryRunCountdown(Math.Clamp(CountdownWarningSeconds, 5, 30), ShutdownAction);
        SaveStatus = "Dry-run warning countdown triggered (will NOT shut down your PC).";
    }
}
