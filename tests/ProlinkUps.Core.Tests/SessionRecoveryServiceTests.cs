using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class SessionRecoveryServiceTests
{
    [Fact]
    public void DetectsBatteryExhaustionPowerLossOnNextBoot()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkRecoveryTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            // Session 1: On battery + low battery, then abrupt power cut (no MarkCleanShutdown)
            var s1 = new SessionRecoveryService(tempDir);
            Assert.Null(s1.PreviousSessionIncident);
            s1.RecordTelemetryHeartbeat(new UpsTelemetry
            {
                InputVoltage = 0,
                OutputVoltage = 225,
                LoadPercent = 40,
                EstimatedWatts = 384,
                BatteryVoltage = 21.1,
                BatteryPercent = 8,
                IsUtilityFail = true,
                IsBatteryLow = true,
                RawStatusBits = "11001001"
            });

            // Session 2 (next bootup): detects why UPS turned off
            var s2 = new SessionRecoveryService(tempDir);
            Assert.NotNull(s2.PreviousSessionIncident);
            Assert.Equal(EventSeverity.Critical, s2.PreviousSessionIncident.Severity);
            Assert.Contains("Battery Exhausted", s2.PreviousSessionIncident.Title);

            // Clean exit produces no incident on Session 3
            s2.MarkCleanShutdown("User exited");
            var s3 = new SessionRecoveryService(tempDir);
            Assert.Null(s3.PreviousSessionIncident);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void DetectsAutoShutdownReasonOnNextBoot()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkRecoveryAuto_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var s1 = new SessionRecoveryService(tempDir);
            s1.RecordAutoShutdownTriggered("Battery dropped to 20%", SystemShutdownAction.Hibernate);

            var s2 = new SessionRecoveryService(tempDir);
            Assert.NotNull(s2.PreviousSessionIncident);
            Assert.Contains("Auto-Shutdown", s2.PreviousSessionIncident.Title);
            Assert.Contains("Hibernate", s2.PreviousSessionIncident.Summary);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void CarriesForwardContinuousOnAcDurationAcrossCleanRestarts()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkRecoveryAc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var initialStart = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
            var s1 = new SessionRecoveryService(tempDir, initialStart);
            s1.RecordTelemetryHeartbeat(new UpsTelemetry { IsUtilityFail = false, InputVoltage = 225 });
            s1.MarkCleanShutdown("User exited");

            var s2 = new SessionRecoveryService(tempDir, initialStart.AddHours(2));
            Assert.Null(s2.PreviousSessionIncident);
            Assert.Equal(initialStart, s2.PowerStateSinceUtc);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
