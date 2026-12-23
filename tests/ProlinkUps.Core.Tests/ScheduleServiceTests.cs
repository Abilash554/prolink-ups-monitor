using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using ProlinkUps.Core.Transport;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class ScheduleServiceTests
{
    private sealed class FakeTransport : IUpsTransport
    {
        public bool Connected { get; set; } = true;
        public List<string> SentCommands { get; } = [];
        public bool IsConnected => Connected;
        public HidDeviceInfo? ConnectedDevice => null;
        public IReadOnlyList<PacketLogEntry> RecentPackets => [];
        public event Action<PacketLogEntry>? PacketLogged { add { } remove { } }
        public IReadOnlyList<HidDeviceInfo> EnumerateMatchingDevices(int vendorId, int productId) => [];
        public Task<bool> ConnectAsync(int vendorId, int productId, CancellationToken ct = default) => Task.FromResult(Connected);
        public void Disconnect() => Connected = false;
        public Task<string> SendCommandAsync(string command, bool expectResponse = true, int timeoutMs = 1500, CancellationToken ct = default)
        {
            SentCommands.Add(command);
            return Task.FromResult(expectResponse ? "(230.0 224.0 230.0 020 50.0 27.2 --.- 00001001" : string.Empty);
        }
        public void Dispose() { }
    }

    [Fact]
    public void MidnightWrapSchedule_IsDueAcrossDateBoundary()
    {
        var item = new ScheduledTaskItem
        {
            Id = 1,
            Name = "Midnight Test",
            TaskType = ScheduledTaskType.BatteryTest10s,
            IsEnabled = true,
            Recurrence = ScheduleRecurrence.Daily,
            ScheduledTime = new TimeSpan(23, 59, 30)
        };

        var localNow = new DateTimeOffset(2026, 12, 24, 0, 0, 15, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 24)));
        Assert.True(ScheduleService.IsDue(item, localNow));
    }

    [Fact]
    public async Task ExpiredOnceSchedule_IsDisabledAndLoggedAsMissed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkScheduleExpired_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var db = new HistoryDatabase(Path.Combine(tempDir, "test.db"));
        var settings = new SettingsService(tempDir);
        var transport = new FakeTransport { Connected = true };
        using var monitor = new UpsMonitorService(transport, settings, db);
        using var scheduler = new ScheduleService(db, monitor);

        try
        {
            var id = db.UpsertSchedule(new ScheduledTaskItem
            {
                Name = "One-Time Reboot",
                TaskType = ScheduledTaskType.UpsShutdownReboot,
                IsEnabled = true,
                Recurrence = ScheduleRecurrence.Once,
                ScheduledDate = new DateTime(2026, 12, 20),
                ScheduledTime = new TimeSpan(3, 0, 0),
                ShutdownMinutes = 1,
                RestoreMinutes = 2
            });

            var laterNow = new DateTimeOffset(2026, 12, 20, 5, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 20)));
            await scheduler.CheckDueSchedulesAsync(laterNow);

            // Must NOT execute stale reboot late; must disable and log warning
            Assert.Empty(transport.SentCommands);
            var saved = Assert.Single(db.GetSchedules());
            Assert.Equal(id, saved.Id);
            Assert.False(saved.IsEnabled);
            Assert.Contains(db.QueryEvents(EventSeverity.Warning), e => e.Title.Contains("Scheduled Task Missed"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task DisconnectedUpsAtDueTime_LogsSingleSkipWarningWithoutSpam()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkScheduleDisconn_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var db = new HistoryDatabase(Path.Combine(tempDir, "test.db"));
        var settings = new SettingsService(tempDir);
        var transport = new FakeTransport { Connected = false };
        using var monitor = new UpsMonitorService(transport, settings, db);
        using var scheduler = new ScheduleService(db, monitor);

        try
        {
            db.UpsertSchedule(new ScheduledTaskItem
            {
                Name = "Daily 10s Test",
                TaskType = ScheduledTaskType.BatteryTest10s,
                IsEnabled = true,
                Recurrence = ScheduleRecurrence.Daily,
                ScheduledTime = new TimeSpan(10, 0, 0)
            });

            var due = new DateTimeOffset(2026, 12, 23, 10, 0, 20, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 23)));
            await scheduler.CheckDueSchedulesAsync(due);
            await scheduler.CheckDueSchedulesAsync(due.AddSeconds(15));

            Assert.Empty(transport.SentCommands);
            var skips = db.QueryEvents(EventSeverity.Warning).Where(e => e.Title.Contains("Scheduled Task Skipped")).ToList();
            Assert.Single(skips);

            scheduler.Dispose();
            scheduler.Dispose(); // Idempotent dispose
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
