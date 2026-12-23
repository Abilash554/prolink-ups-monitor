using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class HistoryDatabaseTests
{
    [Fact]
    public void InsertQueryDownsampleAndExportCsv_Works()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkDbTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "ups.db");
        var csvPath = Path.Combine(tempDir, "telemetry.csv");

        try
        {
            var db = new HistoryDatabase(dbPath);
            var start = DateTimeOffset.UtcNow.AddMinutes(-20);

            for (var i = 0; i < 10; i++)
            {
                db.InsertTelemetry(new UpsTelemetry
                {
                    Timestamp = start.AddMinutes(i),
                    InputVoltage = 220 + i * 0.5,
                    OutputVoltage = 222,
                    LoadPercent = 20 + i,
                    EstimatedWatts = 200 + i * 5,
                    InputFrequency = 50.0,
                    BatteryVoltage = 27.2,
                    BatteryPercent = 100,
                    EstimatedRuntimeMinutes = 40
                });
            }

            var all = db.QueryTelemetry(start.AddMinutes(-1), DateTimeOffset.UtcNow, maxPoints: 100);
            Assert.Equal(10, all.Count);

            var downsampled = db.QueryTelemetry(start.AddMinutes(-1), DateTimeOffset.UtcNow, maxPoints: 4);
            Assert.Equal(4, downsampled.Count);

            var powerStats = db.GetPowerStats(start.AddMinutes(-1), DateTimeOffset.UtcNow);
            Assert.Equal(10, powerStats.SampleCount);
            Assert.Equal(245.0, powerStats.MaxWatts);
            Assert.Equal(200.0, powerStats.MinWatts);
            Assert.InRange(powerStats.AverageWatts, 220.0, 225.0);
            Assert.True(powerStats.EstimatedKwh > 0);

            db.ExportTelemetryCsv(csvPath, start.AddMinutes(-1), DateTimeOffset.UtcNow);
            var lines = File.ReadAllLines(csvPath);
            Assert.Equal(11, lines.Length);

            // Schedule CRUD
            var id = db.UpsertSchedule(new ScheduledTaskItem
            {
                Name = "Weekly Self Test",
                TaskType = ScheduledTaskType.BatteryTest10s,
                IsEnabled = true,
                Recurrence = ScheduleRecurrence.Weekly,
                DayOfWeek = DayOfWeek.Sunday,
                ScheduledTime = new TimeSpan(3, 0, 0)
            });
            Assert.True(id > 0);
            Assert.Single(db.GetSchedules());

            db.DeleteSchedule(id);
            Assert.Empty(db.GetSchedules());

            // Event insert & stats (AVR cycle and self-test must count once, not 2x/3x)
            db.InsertEvent(new UpsEvent
            {
                Severity = EventSeverity.Critical,
                Category = EventCategory.Power,
                Title = "Utility Power Lost — On Battery",
                Message = "Test outage"
            });
            db.InsertEvent(new UpsEvent
            {
                Severity = EventSeverity.Warning,
                Category = EventCategory.Power,
                Title = "AVR Voltage Regulation Active",
                Message = "Boost"
            });
            db.InsertEvent(new UpsEvent
            {
                Severity = EventSeverity.Info,
                Category = EventCategory.Power,
                Title = "AVR Voltage Regulation Normal",
                Message = "Normal"
            });
            db.InsertEvent(new UpsEvent
            {
                Severity = EventSeverity.Info,
                Category = EventCategory.Control,
                Title = "10-Second Battery Test (T)",
                Message = "Sent T"
            });
            db.InsertEvent(new UpsEvent
            {
                Severity = EventSeverity.Info,
                Category = EventCategory.Battery,
                Title = "Battery Self-Test Started",
                Message = "Started"
            });
            db.InsertEvent(new UpsEvent
            {
                Severity = EventSeverity.Info,
                Category = EventCategory.Battery,
                Title = "Battery Self-Test Completed",
                Message = "Completed"
            });
            var stats = db.GetEventStats();
            Assert.Equal(6, stats.TotalEvents);
            Assert.Equal(1, stats.PowerOutages);
            Assert.Equal(1, stats.AvrActivations);
            Assert.Equal(1, stats.SelfTests);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
