using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.ViewModels;

public sealed partial class ControlsScheduleViewModel : ObservableObject
{
    private readonly UpsMonitorService _monitor;
    private readonly HistoryDatabase _database;
    private readonly ScheduleService _scheduleService;

    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isBeeperOn;
    [ObservableProperty] private bool _isTestInProgress;
    [ObservableProperty] private bool _isShutdownActive;
    [ObservableProperty] private int _timedTestMinutes = 5;
    [ObservableProperty] private double _shutdownOffMinutes = 1.0;
    [ObservableProperty] private int _restoreDelayMinutes = 2;
    [ObservableProperty] private string _statusMessage = string.Empty;

    // Add-schedule form fields
    [ObservableProperty] private string _newScheduleName = "Weekly Battery Self-Test";
    [ObservableProperty] private ScheduledTaskType _newTaskType = ScheduledTaskType.BatteryTest10s;
    [ObservableProperty] private ScheduleRecurrence _newRecurrence = ScheduleRecurrence.Weekly;
    [ObservableProperty] private DayOfWeek _newDayOfWeek = DayOfWeek.Sunday;
    [ObservableProperty] private string _newTimeText = "03:00";
    [ObservableProperty] private DateTime _newOnceDate = DateTime.Today;
    [ObservableProperty] private int _newShutdownMinutes = 1;
    [ObservableProperty] private int _newRestoreMinutes = 2;

    public ObservableCollection<ScheduledTaskItem> Schedules { get; } = [];

    public IReadOnlyList<ScheduledTaskType> AvailableTaskTypes { get; } = Enum.GetValues<ScheduledTaskType>();
    public IReadOnlyList<ScheduleRecurrence> AvailableRecurrences { get; } = Enum.GetValues<ScheduleRecurrence>();
    public IReadOnlyList<DayOfWeek> AvailableDays { get; } = Enum.GetValues<DayOfWeek>();

    public ControlsScheduleViewModel(
        UpsMonitorService monitor,
        HistoryDatabase database,
        ScheduleService scheduleService)
    {
        _monitor = monitor;
        _database = database;
        _scheduleService = scheduleService;

        _monitor.TelemetryUpdated += t => Dispatch(() =>
        {
            IsConnected = true;
            IsBeeperOn = t.IsBeeperOn;
            IsTestInProgress = t.IsTestInProgress;
            IsShutdownActive = t.IsShutdownActive;
        });
        _monitor.ConnectionStateChanged += (conn, _) => Dispatch(() => IsConnected = conn);
        _scheduleService.SchedulesChanged += () => Dispatch(ReloadSchedules);

        IsConnected = _monitor.IsConnected;
        if (_monitor.LatestTelemetry is { } latest)
        {
            IsBeeperOn = latest.IsBeeperOn;
            IsTestInProgress = latest.IsTestInProgress;
            IsShutdownActive = latest.IsShutdownActive;
        }

        ReloadSchedules();
    }

    public void ReloadSchedules()
    {
        Schedules.Clear();
        foreach (var item in _database.GetSchedules())
            Schedules.Add(item);
    }

    [RelayCommand]
    private async Task Start10sTestAsync() => await RunSafeAsync(() => _monitor.Start10SecondTestAsync(), "Started 10-second battery test (T).");

    [RelayCommand]
    private async Task StartTestUntilLowAsync() => await RunSafeAsync(() => _monitor.StartTestUntilLowAsync(), "Started battery test until low (TL).");

    [RelayCommand]
    private async Task StartTimedTestAsync()
    {
        if (TimedTestMinutes < 1 || TimedTestMinutes > 99)
        {
            StatusMessage = "Timed test duration must be between 1 and 99 minutes.";
            return;
        }

        try
        {
            StatusMessage = await _monitor.StartTimedTestAsync(TimedTestMinutes);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CancelTestAsync() => await RunSafeAsync(() => _monitor.CancelTestAsync(), "Cancelled active battery test (CT).");

    [RelayCommand]
    private async Task ToggleBuzzerAsync() => await RunSafeAsync(() => _monitor.ToggleBuzzerAsync(), "Sent toggle buzzer command (Q).");

    public bool TryValidateShutdownDelay(out string formattedDesc, out string error)
    {
        if (!UpsMonitorService.TryFormatShutdownMinutes(ShutdownOffMinutes, out _, out formattedDesc))
        {
            error = "Off Delay must be between 0.2 and 10 minutes.";
            StatusMessage = error;
            return false;
        }
        error = string.Empty;
        return true;
    }

    public bool TryValidateRestoreDelay(out string error)
    {
        if (RestoreDelayMinutes < 1 || RestoreDelayMinutes > 9999)
        {
            error = "Restore Delay must be between 1 and 9999 minutes.";
            StatusMessage = error;
            return false;
        }
        error = string.Empty;
        return true;
    }

    public Task ExecuteShutdownUpsAsync() => RunSafeAsync(() => _monitor.ShutdownUpsAsync(ShutdownOffMinutes), $"Scheduled UPS shutdown in {ShutdownOffMinutes:F1} min.");

    public Task ExecuteShutdownAndRestoreAsync() => RunSafeAsync(() => _monitor.ShutdownAndRestoreUpsAsync(ShutdownOffMinutes, RestoreDelayMinutes), $"Scheduled UPS shutdown ({ShutdownOffMinutes:F1}m) & restore ({RestoreDelayMinutes}m).");

    [RelayCommand]
    private async Task CancelShutdownAsync() => await RunSafeAsync(() => _monitor.CancelShutdownAsync(), "Cancelled pending UPS shutdown (C).");

    [RelayCommand]
    private void AddSchedule()
    {
        var rawTime = NewTimeText.Trim();
        if (!TimeSpan.TryParseExact(rawTime, ["h\\:mm", "hh\\:mm", "h\\:mm\\:ss", "hh\\:mm\\:ss"],
                System.Globalization.CultureInfo.InvariantCulture, out var parsedTime) ||
            parsedTime < TimeSpan.Zero || parsedTime >= TimeSpan.FromDays(1))
        {
            StatusMessage = "Invalid time format. Use 24-hour HH:mm (00:00 to 23:59).";
            return;
        }

        if (NewTaskType == ScheduledTaskType.UpsShutdownReboot)
        {
            if (NewShutdownMinutes < 1 || NewShutdownMinutes > 10)
            {
                StatusMessage = "Scheduled Off Delay must be between 1 and 10 minutes.";
                return;
            }
            if (NewRestoreMinutes < 1 || NewRestoreMinutes > 9999)
            {
                StatusMessage = "Scheduled Restore Delay must be between 1 and 9999 minutes.";
                return;
            }
        }

        var item = new ScheduledTaskItem
        {
            Name = string.IsNullOrWhiteSpace(NewScheduleName) ? NewTaskType.ToString() : NewScheduleName.Trim(),
            TaskType = NewTaskType,
            IsEnabled = true,
            Recurrence = NewRecurrence,
            DayOfWeek = NewDayOfWeek,
            ScheduledTime = parsedTime,
            ScheduledDate = NewRecurrence == ScheduleRecurrence.Once ? NewOnceDate.Date : null,
            ShutdownMinutes = Math.Clamp(NewShutdownMinutes, 1, 10),
            RestoreMinutes = Math.Clamp(NewRestoreMinutes, 1, 9999)
        };

        _database.UpsertSchedule(item);
        ReloadSchedules();
        StatusMessage = $"Added schedule '{item.Name}'.";
    }

    public void ToggleScheduleEnabled(ScheduledTaskItem item)
    {
        _database.UpsertSchedule(item);
        StatusMessage = $"{(item.IsEnabled ? "Enabled" : "Paused")} schedule '{item.Name}'.";
    }

    [RelayCommand]
    private void DeleteSchedule(ScheduledTaskItem? item)
    {
        if (item == null) return;
        _database.DeleteSchedule(item.Id);
        ReloadSchedules();
        StatusMessage = $"Deleted schedule '{item.Name}'.";
    }

    private async Task RunSafeAsync(Func<Task> action, string successMsg)
    {
        try
        {
            await action();
            StatusMessage = successMsg;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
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
