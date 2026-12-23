namespace ProlinkUps.Core.Models;

public enum EventSeverity
{
    Info,
    Warning,
    Critical
}

public enum EventCategory
{
    Power,
    Battery,
    System,
    Control,
    Shutdown
}

public sealed record UpsEvent
{
    public long Id { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public EventSeverity Severity { get; init; }
    public EventCategory Category { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed record EventStatsSummary(
    int TotalEvents,
    int PowerOutages,
    int AvrActivations,
    int SelfTests,
    int CommDrops);

public sealed record PowerConsumptionStats(
    double AverageWatts,
    double MaxWatts,
    DateTimeOffset? MaxWattsTimestamp,
    double MinWatts,
    double EstimatedKwh,
    int SampleCount);

public sealed record TelemetryRecord
{
    public long Id { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public double InputVoltage { get; init; }
    public double OutputVoltage { get; init; }
    public int LoadPercent { get; init; }
    public double EstimatedWatts { get; init; }
    public double InputFrequency { get; init; }
    public double BatteryVoltage { get; init; }
    public double BatteryPercent { get; init; }
    public double EstimatedRuntimeMinutes { get; init; }
    public double? TemperatureCelsius { get; init; }
    public string PowerMode { get; init; } = "Online";
}

public enum ScheduledTaskType
{
    BatteryTest10s,
    BatteryTestUntilLow,
    UpsShutdownReboot
}

public enum ScheduleRecurrence
{
    Once,
    Daily,
    Weekly
}

public sealed class ScheduledTaskItem
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public ScheduledTaskType TaskType { get; set; } = ScheduledTaskType.BatteryTest10s;
    public bool IsEnabled { get; set; } = true;
    public ScheduleRecurrence Recurrence { get; set; } = ScheduleRecurrence.Weekly;
    public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Sunday;
    public TimeSpan ScheduledTime { get; set; } = new TimeSpan(2, 0, 0);
    public DateTime? ScheduledDate { get; set; }
    public int ShutdownMinutes { get; set; } = 1;
    public int RestoreMinutes { get; set; } = 1;
    public DateTimeOffset? LastRunUtc { get; set; }

    public string ScheduleDayDisplay => Recurrence switch
    {
        ScheduleRecurrence.Once => ScheduledDate?.ToString("yyyy-MM-dd") ?? "Today",
        ScheduleRecurrence.Daily => "Every Day",
        ScheduleRecurrence.Weekly => DayOfWeek.ToString(),
        _ => string.Empty
    };

    public string LastRunLocalDisplay =>
        LastRunUtc.HasValue ? LastRunUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "Never";
}
