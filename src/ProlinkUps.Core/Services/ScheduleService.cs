using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Periodically evaluates saved scheduled battery tests and power plans and runs them via UpsMonitorService.
/// Handles midnight wrap, expired one-time schedules, and UPS-disconnected skips cleanly.
/// </summary>
public sealed class ScheduleService : IDisposable
{
    private const double DueWindowSeconds = 90.0;

    private readonly HistoryDatabase _database;
    private readonly UpsMonitorService _monitor;
    private readonly HashSet<(long Id, DateTime OccurrenceLocal)> _skippedNotices = [];
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _disposed;

    public event Action? SchedulesChanged;

    public ScheduleService(HistoryDatabase database, UpsMonitorService monitor)
    {
        _database = database;
        _monitor = monitor;
    }

    public void Start()
    {
        if (_disposed || _loopTask != null)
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
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    public async Task CheckDueSchedulesAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var localNow = now.ToLocalTime();
        var schedules = _database.GetSchedules();

        foreach (var item in schedules)
        {
            if (!item.IsEnabled)
                continue;

            // Detect expired one-time schedules (e.g., PC was asleep/off or UPS disconnected past window)
            if (IsExpiredOnce(item, localNow, out var missedOnceAt))
            {
                item.IsEnabled = false;
                _database.UpsertSchedule(item);
                _monitor.RecordEvent(EventSeverity.Warning, EventCategory.Control,
                    $"Scheduled Task Missed: {item.Name}",
                    $"One-time schedule ({missedOnceAt:yyyy-MM-dd HH:mm}) passed while PC was off/asleep or UPS was unavailable. Task disabled.");
                SchedulesChanged?.Invoke();
                continue;
            }

            if (!TryGetDueOccurrence(item, localNow, out var dueOccurrence))
                continue;

            if (!_monitor.IsConnected)
            {
                if (_skippedNotices.Add((item.Id, dueOccurrence)))
                {
                    _monitor.RecordEvent(EventSeverity.Warning, EventCategory.Control,
                        $"Scheduled Task Skipped: {item.Name}",
                        $"Due at {dueOccurrence:yyyy-MM-dd HH:mm}, but the UPS was disconnected.");
                }
                continue;
            }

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

    internal static bool IsExpiredOnce(ScheduledTaskItem item, DateTimeOffset localNow, out DateTime missedAt)
    {
        missedAt = default;
        if (item.Recurrence != ScheduleRecurrence.Once || !item.ScheduledDate.HasValue || item.LastRunUtc.HasValue)
            return false;

        var scheduled = item.ScheduledDate.Value.Date + item.ScheduledTime;
        var diffSeconds = (localNow.DateTime - scheduled).TotalSeconds;
        if (diffSeconds > DueWindowSeconds)
        {
            missedAt = scheduled;
            return true;
        }
        return false;
    }

    internal static bool IsDue(ScheduledTaskItem item, DateTimeOffset localNow) =>
        TryGetDueOccurrence(item, localNow.ToLocalTime(), out _);

    internal static bool TryGetDueOccurrence(ScheduledTaskItem item, DateTimeOffset localNow, out DateTime dueOccurrence)
    {
        dueOccurrence = default;

        if (item.ScheduledTime < TimeSpan.Zero || item.ScheduledTime >= TimeSpan.FromDays(1))
            return false;

        var nowLocal = localNow.DateTime;
        var lastLocal = item.LastRunUtc?.ToLocalTime().DateTime;
        if (lastLocal.HasValue && (nowLocal - lastLocal.Value).TotalMinutes < 2)
            return false;

        // Check both today and yesterday to support midnight wrap (e.g., 23:59:30 checked at 00:00:15)
        var candidates = new[]
        {
            nowLocal.Date + item.ScheduledTime,
            nowLocal.Date.AddDays(-1) + item.ScheduledTime
        };

        foreach (var candidate in candidates)
        {
            var diff = (nowLocal - candidate).TotalSeconds;
            if (diff < 0 || diff > DueWindowSeconds)
                continue;

            var matches = item.Recurrence switch
            {
                ScheduleRecurrence.Once => item.ScheduledDate.HasValue &&
                                           item.ScheduledDate.Value.Date == candidate.Date &&
                                           !item.LastRunUtc.HasValue,
                ScheduleRecurrence.Daily => !lastLocal.HasValue || lastLocal.Value.Date < candidate.Date,
                ScheduleRecurrence.Weekly => candidate.DayOfWeek == item.DayOfWeek &&
                                             (!lastLocal.HasValue || lastLocal.Value.Date < candidate.Date),
                _ => false
            };

            if (matches)
            {
                dueOccurrence = candidate;
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
