using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Periodically evaluates saved scheduled battery tests and power plans and runs them via UpsMonitorService.
/// </summary>
public sealed class ScheduleService : IDisposable
{
    private readonly HistoryDatabase _database;
    private readonly UpsMonitorService _monitor;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action? SchedulesChanged;

    public ScheduleService(HistoryDatabase database, UpsMonitorService monitor)
    {
        _database = database;
        _monitor = monitor;
    }

    public void Start()
    {
        if (_loopTask != null)
            return;

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => LoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts == null)
            return;

        _cts.Cancel();
        if (_loopTask != null)
        {
            try
            {
                await _loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cts.Dispose();
        _cts = null;
        _loopTask = null;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await CheckDueSchedulesAsync(DateTimeOffset.Now, ct).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            }
        }
    }

    public async Task CheckDueSchedulesAsync(DateTimeOffset localNow, CancellationToken ct = default)
    {
        if (!_monitor.IsConnected)
            return;

        var schedules = _database.GetSchedules();
        foreach (var item in schedules)
        {
            if (!item.IsEnabled || !IsDue(item, localNow))
                continue;

            try
            {
                switch (item.TaskType)
                {
                    case ScheduledTaskType.BatteryTest10s:
                        await _monitor.Start10SecondTestAsync(ct).ConfigureAwait(false);
                        break;
                    case ScheduledTaskType.BatteryTestUntilLow:
                        await _monitor.StartTestUntilLowAsync(ct).ConfigureAwait(false);
                        break;
                    case ScheduledTaskType.UpsShutdownReboot:
                        await _monitor.ShutdownAndRestoreUpsAsync(item.ShutdownMinutes, item.RestoreMinutes, ct).ConfigureAwait(false);
                        break;
                }

                item.LastRunUtc = localNow.ToUniversalTime();
                if (item.Recurrence == ScheduleRecurrence.Once)
                    item.IsEnabled = false;

                _database.UpsertSchedule(item);
                _monitor.RecordEvent(EventSeverity.Info, EventCategory.Control,
                    $"Scheduled Task Executed: {item.Name}",
                    $"Ran {item.TaskType} per {item.Recurrence} schedule.");
                SchedulesChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _monitor.RecordEvent(EventSeverity.Warning, EventCategory.Control,
                    $"Scheduled Task Failed: {item.Name}", ex.Message);
            }
        }
    }

    internal static bool IsDue(ScheduledTaskItem item, DateTimeOffset localNow)
    {
        var lastLocal = item.LastRunUtc?.ToLocalTime();
        if (lastLocal.HasValue && (localNow - lastLocal.Value).TotalMinutes < 2)
            return false;

        var scheduledToday = localNow.Date + item.ScheduledTime;
        var diff = (localNow.LocalDateTime - scheduledToday).TotalSeconds;
        if (diff < 0 || diff > 90)
            return false;

        return item.Recurrence switch
        {
            ScheduleRecurrence.Once => item.ScheduledDate.HasValue &&
                                       item.ScheduledDate.Value.Date == localNow.Date &&
                                       !item.LastRunUtc.HasValue,
            ScheduleRecurrence.Daily => !lastLocal.HasValue || lastLocal.Value.Date < localNow.Date,
            ScheduleRecurrence.Weekly => localNow.DayOfWeek == item.DayOfWeek &&
                                         (!lastLocal.HasValue || lastLocal.Value.Date < localNow.Date),
            _ => false
        };
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
