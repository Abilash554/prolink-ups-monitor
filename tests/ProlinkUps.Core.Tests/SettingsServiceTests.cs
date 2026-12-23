using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class SettingsServiceTests
{
    [Fact]
    public void CorruptSettingsJson_IsBackedUpAndSurfacesWarningInsteadOfSilentReset()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkSettingsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsPath = Path.Combine(tempDir, "settings.json");
            File.WriteAllText(settingsPath, "{ invalid json truncated");

            var svc = new SettingsService(tempDir);

            Assert.NotNull(svc.LoadWarning);
            Assert.Contains("Default settings were loaded", svc.LoadWarning);
            Assert.NotNull(svc.CorruptBackupPath);
            Assert.True(File.Exists(svc.CorruptBackupPath));
            Assert.Equal("{ invalid json truncated", File.ReadAllText(svc.CorruptBackupPath!));
            Assert.Equal(720, svc.Current.RatedWatts);
            Assert.False(svc.Current.AutoShutdownEnabled);

            svc.DismissLoadWarning();
            Assert.Null(svc.LoadWarning);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void InvalidVoltageCalibrationOnDisk_IsSanitizedToMonotonicOrdering()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkSettingsSanitize_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "settings.json"), """
                {
                  "BatteryEmptyVoltage": 26.0,
                  "BatteryFullVoltage": 24.0,
                  "AcFloatFullVoltage": 23.0,
                  "PollIntervalSeconds": 0
                }
                """);

            var svc = new SettingsService(tempDir);
            Assert.Null(svc.LoadWarning);
            Assert.True(svc.Current.BatteryEmptyVoltage < svc.Current.BatteryFullVoltage);
            Assert.True(svc.Current.BatteryFullVoltage <= svc.Current.AcFloatFullVoltage);
            Assert.Equal(1, svc.Current.PollIntervalSeconds);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
